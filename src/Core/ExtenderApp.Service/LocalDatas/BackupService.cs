using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ExtenderApp.Abstract;
using ExtenderApp.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 在用户主动选择的本地介质上创建和恢复有清单的手动备份。
/// </summary>
internal sealed partial class BackupService : IBackupService
{
    /// <summary>
    /// 管理插件声明对应的运行时引用。
    /// </summary>
    private readonly PluginService _plugins;

    /// <summary>
    /// 宿主私有资料入口。
    /// </summary>
    private readonly PluginDataStorage _storage;

    /// <summary>
    /// 创建仅在宿主设置中提供的备份服务。
    /// </summary>
    /// <param name="plugins">负责读取插件声明的宿主服务。</param>
    /// <param name="storage">宿主私有资料入口。</param>
    public BackupService(PluginService plugins, PluginDataStorage storage)
    {
        _plugins = plugins;
        _storage = storage;
    }

    /// <summary>
    /// 清单中的文件标识、大小及完整性摘要。
    /// </summary>
    /// <param name="Name">归档名。</param>
    /// <param name="Length">未压缩的字节数。</param>
    /// <param name="Digest">文件的 SHA-256 摘要。</param>
    private sealed record Item(string Name, long Length, string Digest);

    /// <summary>
    /// 手动备份清单，不记录用户原件所在的绝对路径。
    /// </summary>
    /// <param name="Version">清单结构版本。</param>
    /// <param name="Source">程序版本。</param>
    /// <param name="Created">创建时间。</param>
    /// <param name="KeepDays">用户希望保留的天数。</param>
    /// <param name="Items">实际归档的文件。</param>
    /// <param name="Omitted">未纳入的项目。</param>
    private sealed record Manifest(int Version, string Source, DateTimeOffset Created, int? KeepDays,
        List<Item> Items, List<string> Omitted);

    /// <summary>
    /// 限制单份 ZIP 清单的读取开销。
    /// </summary>
    private const int ManifestLimit = 4 * 1024 * 1024;

    #region 备份范围与创建

    /// <summary>
    /// 读取当前可用的资料范围，不保留插件类型引用。
    /// </summary>
    /// <param name="token">取消令牌。</param>
    /// <returns>可用的资料选项。</returns>
    public async Task<BackupOption[]> ListAsync(CancellationToken token)
    {
        var catalog = await _plugins.OpenBackupCatalogAsync(_storage, token).ConfigureAwait(false);
        return catalog.Sources.Values.Select(source => source.Option).ToArray();
    }

    /// <summary>
    /// 独占创建同目录临时文件，关闭 ZIP 并刷盘后发布新备份。
    /// </summary>
    /// <param name="archive">本地或可移动介质的新文件名。</param>
    /// <param name="selected">选定的资料标识。</param>
    /// <param name="originals">用户单独选择的原件路径。</param>
    /// <param name="keepDays">保留天数，空表示长期保留。</param>
    /// <param name="token">取消令牌。</param>
    /// <returns>已备份文件数与未备份项。</returns>
    public async Task<string> CreateAsync(string archive, string[] selected, string[] originals, int? keepDays,
        CancellationToken token)
    {
        archive = CheckExternalFile(archive);
        if (keepDays is <= 0 || !archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请检查备份名称和保留天数。");
        var catalog = await _plugins.OpenBackupCatalogAsync(_storage, token, selected).ConfigureAwait(false);
        var host = System.Reflection.Assembly.GetEntryAssembly() ?? typeof(BackupService).Assembly;
        var manifest = new Manifest(1, host.GetName().Version!.ToString(),
            DateTimeOffset.UtcNow, keepDays, [], catalog.Omitted);
        manifest.Omitted.Add("不含授权、密钥、凭据、缓存、日志及未单独选取的用户文件。");
        var chosen = selected.ToHashSet(StringComparer.Ordinal);
        foreach (var id in chosen)
            if (!catalog.Sources.ContainsKey(id))
                manifest.Omitted.Add($"{id} 当前不可用");

        var inputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, source) in catalog.Sources)
        {
            if (!chosen.Contains(id))
            {
                manifest.Omitted.Add($"{id} 未选择");
                continue;
            }
            try
            {
                if (source.IsRoot)
                {
                    DataStoragePath.PrepareDirectory(source.Owner, source.Path, false);
                    CheckPlainFile(source.Path);
                    inputs.Add(id, source.Path);
                    continue;
                }
                CheckDirectoryChain(source.Path, false);
                int count = inputs.Count;
                foreach (string path in Directory.EnumerateFiles(source.Path))
                {
                    string name = Path.GetFileName(path);
                    if (IsRecoveryFile(id, name))
                    {
                        CheckPlainFile(path);
                        inputs.Add($"{id}/{name}", path);
                    }
                }
                if (count == inputs.Count)
                    manifest.Omitted.Add($"{id} 没有可用文件");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                manifest.Omitted.Add($"{id} 无法读取或尚未保存（{ex.GetType().Name}）");
            }
        }
        foreach (string original in originals)
        {
            string path = CheckExternalFile(original);
            CheckPlainFile(path);
            if (!inputs.TryAdd("originals/" + Path.GetFileName(path), path))
                throw new IOException("所选原件包含同名文件，请分开备份。");
        }
        if (inputs.Count == 0)
            throw new IOException("没有可写入的文件。\n" + string.Join("\n", manifest.Omitted));

        string temporary = Path.Combine(Path.GetDirectoryName(archive)!, Path.GetRandomFileName());
        bool cleanup = false;
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous))
            {
                cleanup = true;
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
                {
                    foreach (var (name, path) in inputs)
                    {
                        token.ThrowIfCancellationRequested();
                        CheckPlainFile(path);
                        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        await using var target = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                        var digest = await TransferAsync(input, target, input.Length, token).ConfigureAwait(false);
                        manifest.Items.Add(new(name, input.Length, digest));
                    }
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest);
                    if (bytes.Length > ManifestLimit)
                        throw new IOException("文件清单过大，请分批备份。");
                    using (var info = zip.CreateEntry("manifest.json").Open())
                        info.Write(bytes);
                    using var checksum = zip.CreateEntry("manifest.sha256").Open();
                    checksum.Write(SHA256.HashData(bytes));
                }
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, archive, false);
            cleanup = false;
            return $"已备份 {inputs.Count} 个文件至 {archive}。\n" + string.Join("\n", manifest.Omitted);
        }
        finally
        {
            if (cleanup)
                File.Delete(temporary);
        }
    }

    #endregion

    #region 文件限制与分块校验

    /// <summary>
    /// 限定为用户选择的本地或移动介质文件，禁止指向程序或应用资料。
    /// </summary>
    /// <param name="path">用户选择的路径。</param>
    /// <returns>规范化的文件路径。</returns>
    private static string CheckExternalFile(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.IsPathRooted(path) || path.StartsWith(@"\\"))
            throw new IOException("请选择本地磁盘或移动介质。");
        path = Path.GetFullPath(path);
        string root = Path.GetPathRoot(path)!;
        if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            path.AsSpan(root.Length).Contains(':') || !ValidName(Path.GetFileName(path)))
            throw new IOException("仅支持本地或移动介质上的普通文件。");
        foreach (var directory in new[] { UserDataDirectory.RootPath, AppContext.BaseDirectory })
            if (path.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择应用资料目录和程序目录之外的位置。");
        CheckDirectoryChain(Path.GetDirectoryName(path)!, false);
        return path;
    }

    /// <summary>
    /// 从卷根逐层核对实际目录，拒绝联接点或符号链接。
    /// </summary>
    /// <param name="path">绝对路径。</param>
    /// <param name="create">恢复时是否按需创建目录。</param>
    private static void CheckDirectoryChain(string path, bool create)
    {
        var current = Path.GetPathRoot(path)!;
        foreach (var segment in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            UserDataDirectory.CheckDirectory(current, create);
        }
    }

    /// <summary>
    /// 检查已存在的文件类型，禁止目录和重解析点。
    /// </summary>
    /// <param name="path">待检查的路径。</param>
    private static void CheckPlainFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("目标不是普通文件。");
    }

    /// <summary>
    /// 只允许文件名，不允许路径、设备名或数据流。
    /// </summary>
    /// <param name="name">单个路径段。</param>
    /// <returns>是否为可接受的普通文件名。</returns>
    private static bool ValidName(string name) =>
        name.Length is > 0 and <= 255 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        !name.EndsWith('.') && !name.EndsWith(' ') &&
        !System.Text.RegularExpressions.Regex.IsMatch(name,
            @"^(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *(?:\.|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// 限定 BT 插件的两个恢复目录和文件命名。
    /// </summary>
    /// <param name="id">宿主认可的目录标识。</param>
    /// <param name="name">单个文件名。</param>
    /// <returns>文件是否属于对应的恢复范围。</returns>
    private static bool IsRecoveryFile(string id, string name) =>
        ValidName(name) && (id.EndsWith("/metadata", StringComparison.Ordinal)
            ? name.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "D", out var task) && task != Guid.Empty
            : name.EndsWith(".fresume", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 流式复制指定长度并计算 SHA-256，拒绝截断和超长内容。
    /// </summary>
    /// <param name="source">源流。</param>
    /// <param name="target">输出流，校验时使用空流。</param>
    /// <param name="length">预期字节数。</param>
    /// <param name="token">操作取消令牌。</param>
    /// <returns>大写十六进制摘要。</returns>
    private static async Task<string> TransferAsync(Stream source, Stream target, long length, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int count;
            while ((count = await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                if (count > length)
                    throw new InvalidDataException("文件实际长度超出清单。");
                length -= count;
                hash.AppendData(buffer, 0, count);
                await target.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            }
            if (length != 0)
                throw new InvalidDataException("文件数据不完整。");
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, true);
        }
    }

    #endregion
}
