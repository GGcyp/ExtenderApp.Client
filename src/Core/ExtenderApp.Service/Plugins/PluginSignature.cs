using System.Security.Cryptography;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExtenderApp.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 核对桌面发行包的内置发布者、独立签名和全量文件摘要。
/// </summary>
internal static class PluginSignature
{
    /// <summary>
    /// 由宿主发行构建固定的官方发布者身份，独立于各插件声明和密钥轮换。
    /// </summary>
    private static readonly string? OfficialPublisherId = typeof(PluginSignature).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .SingleOrDefault(attribute => attribute.Key == "ExtenderApp.OfficialPublisherId")?.Value;

    /// <summary>
    /// 判断已完成验签的发布者是否与宿主指定的官方身份一致。
    /// </summary>
    /// <param name="publisherId">实际验签发布者，未签名开发包为空。</param>
    /// <returns>宿主指定了官方身份且发布者完全一致时返回真。</returns>
    internal static bool IsOfficial(string? publisherId) =>
        !string.IsNullOrWhiteSpace(publisherId) && publisherId == OfficialPublisherId;

    /// <summary>
    /// 发行清单按原始字节验签，重复字段和未定义字段均视为发行错误。
    /// </summary>
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    /// <summary>
    /// 宿主编译时嵌入的单把发布密钥及其允许范围。
    /// </summary>
    /// <param name="PublisherId">轮换密钥时保持不变的发布者标识。</param>
    /// <param name="Name">发布者名称。</param>
    /// <param name="KeyId">发布者的密钥标识。</param>
    /// <param name="PublicKey">Base64 编码的 P-256 SubjectPublicKeyInfo 公钥。</param>
    /// <param name="AllowedPluginIds">可发布的稳定插件标识。</param>
    /// <param name="IsRevoked">是否已撤销该密钥。</param>
    private sealed record Publisher(string PublisherId, string Name, string KeyId, string PublicKey,
        string[] AllowedPluginIds, bool IsRevoked);

    /// <summary>
    /// 桌面发布工具写入 signature.json 的独立签名清单。
    /// </summary>
    /// <param name="PublisherId">发行方标识。</param>
    /// <param name="KeyId">验签密钥标识。</param>
    /// <param name="PluginId">插件稳定标识。</param>
    /// <param name="Version">与入口清单一致的发行版本。</param>
    /// <param name="Files">以正斜杠分隔的相对路径及其十六进制 SHA-256 摘要。</param>
    private sealed record Manifest(string PublisherId, string KeyId, string PluginId, string Version,
        Dictionary<string, string> Files);

    /// <summary>
    /// 校验当前发行包。仅调试构建允许完全不含签名文件的开发包。
    /// </summary>
    /// <param name="plugin">已核对版本及桌面入口的插件详情。</param>
    /// <param name="initialManifest">发现时读取的入口清单原始字节，启动复核时为空。</param>
    /// <param name="token">发现或加载取消信号。</param>
    /// <returns>可信发布者及本次发行清单摘要，开发包没有发布者。</returns>
    internal static (string? PublisherId, string? Digest) Verify(PluginDetails plugin, byte[]? initialManifest,
        CancellationToken token)
    {
        var root = plugin.PluginFolderPath;
        var manifestPath = Path.Combine(root, "signature.json");
        var signaturePath = Path.Combine(root, "signature.sig");
#if DEBUG
        if (!File.Exists(manifestPath) && !File.Exists(signaturePath))
            return default;
#endif
        using var input = typeof(PluginSignature).Assembly.GetManifestResourceStream("ExtenderApp.Services.TrustedPublishers.json")
            ?? throw new InvalidDataException("宿主未配置可信发布者公钥。");
        var publishers = JsonSerializer.Deserialize<Publisher[]>(input, Options)
            ?? throw new InvalidDataException("可信发布者配置为空。");
        var bytes = File.ReadAllBytes(manifestPath);
        var manifest = JsonSerializer.Deserialize<Manifest>(bytes, Options)
            ?? throw new InvalidDataException("签名清单为空。");
        var publisher = publishers.SingleOrDefault(item => item != null &&
            item.PublisherId == manifest.PublisherId && item.KeyId == manifest.KeyId);
        if (publisher == null || publisher.IsRevoked || string.IsNullOrWhiteSpace(publisher.PublisherId) ||
            string.IsNullOrWhiteSpace(publisher.KeyId) || string.IsNullOrWhiteSpace(publisher.Name))
            throw new InvalidDataException("未知发布者、无效配置或验签密钥已撤销。");

        using var key = ECDsa.Create();
        var encoded = Convert.FromBase64String(publisher.PublicKey);
        key.ImportSubjectPublicKeyInfo(encoded, out int read);
        if (read != encoded.Length || key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value ||
            !key.VerifyData(bytes, File.ReadAllBytes(signaturePath), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException("插件发行签名无效。");
        if (!publisher.AllowedPluginIds.Contains(plugin.Id, StringComparer.Ordinal) ||
            manifest.PluginId != plugin.Id || manifest.Version != plugin.Version!.ToString())
            throw new InvalidDataException("发布者授权范围或签名中的插件标识、版本不符。");
        if (!IsOfficial(publisher.PublisherId))
            throw new InvalidDataException("仅允许由宿主指定的官方发布者提供进程内插件。");

        if (!manifest.Files.ContainsKey(ProgramDirectory.PLUGININITENAME) ||
            !manifest.Files.ContainsKey(plugin.StartupDll!) ||
            !manifest.Files.ContainsKey(Path.ChangeExtension(plugin.StartupDll!, ".deps.json")))
            throw new InvalidDataException("签名清单未覆盖入口清单、程序集或依赖清单。");
        if (initialManifest != null && !Matches(initialManifest, manifest.Files[ProgramDirectory.PLUGININITENAME]))
            throw new InvalidDataException("发现时读取的入口清单与签名不符。");

        VerifyDirectory(root, root, manifest.Files, token);
        if (manifest.Files.Count != 0)
            throw new InvalidDataException($"缺少签名清单中的文件 {manifest.Files.Keys.First()}。");
        return (publisher.PublisherId, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    /// <summary>
    /// 逐层拒绝重解析点，只读实际枚举到的文件，不使用外部清单中的路径打开文件。
    /// </summary>
    /// <param name="root">插件包根目录。</param>
    /// <param name="directory">当前目录。</param>
    /// <param name="remaining">待核对的文件及摘要。</param>
    /// <param name="token">取消信号。</param>
    private static void VerifyDirectory(string root, string directory, Dictionary<string, string> remaining,
        CancellationToken token)
    {
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("插件目录包含重解析点。");
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            token.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("插件包包含链接或重解析点。");
            if ((attributes & FileAttributes.Directory) != 0)
            {
                VerifyDirectory(root, path, remaining, token);
                continue;
            }
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative is "signature.json" or "signature.sig")
                continue;
            if (!remaining.Remove(relative, out var expected))
                throw new InvalidDataException($"插件包包含未签名文件 {relative}。");
            using var file = File.OpenRead(path);
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(file)), expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"插件文件摘要不符：{relative}。");
        }
    }

    /// <summary>
    /// 核对发现时解析的清单原始内容。
    /// </summary>
    /// <param name="bytes">原始入口清单。</param>
    /// <param name="expected">发行签名中的十六进制摘要。</param>
    /// <returns>摘要一致时返回真。</returns>
    private static bool Matches(byte[] bytes, string expected) =>
        string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expected, StringComparison.OrdinalIgnoreCase);
}
