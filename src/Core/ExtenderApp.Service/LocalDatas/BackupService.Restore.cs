using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ExtenderApp.Abstract;
using ExtenderApp.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 使用同一套清单和本机归属校验执行预览与用户确认后的恢复。
/// </summary>
internal sealed partial class BackupService
{
    #region 预览与逐项恢复

    /// <summary>
    /// 只读检查备份并列出冲突，预览不创建目录。
    /// </summary>
    /// <param name="archive">用户选择的 ZIP。</param>
    /// <param name="userFolder">用户原件恢复目录。</param>
    /// <param name="token">取消令牌。</param>
    /// <returns>可供确认的预览。</returns>
    public Task<RestorePreview> PreviewAsync(string archive, string? userFolder, CancellationToken token) =>
        InspectAsync(archive, userFolder, null, [], false, token);

    /// <summary>
    /// 用户确认后重新打开同一备份，重新核对内容和本机目标。
    /// </summary>
    /// <param name="preview">用户已查阅的预览。</param>
    /// <param name="selected">用户确认恢复的项目。</param>
    /// <param name="overwrite">是否额外确认覆盖用户原件。</param>
    /// <param name="token">取消令牌。</param>
    /// <returns>每项文件的实际处理结果。</returns>
    public async Task<string> RestoreAsync(RestorePreview preview, string[] selected, bool overwrite, CancellationToken token)
    {
        var result = await InspectAsync(preview.Archive, preview.UserFolder, preview, selected, overwrite, token)
            .ConfigureAwait(false);
        return string.Join("\n", result.Items.Select(item => $"{item.Name}：{item.Status}"));
    }

    /// <summary>
    /// 将归档内容依次匹配到可信的本机声明，单项失败不影响其他独立文件。
    /// </summary>
    /// <param name="archive">待检查的归档路径。</param>
    /// <param name="userFolder">原件目的目录。</param>
    /// <param name="confirmed">用户确认的预览，首次检查时为空。</param>
    /// <param name="selected">确认恢复的项目。</param>
    /// <param name="overwrite">原件覆盖许可。</param>
    /// <param name="token">取消令牌。</param>
    /// <returns>预览或操作结束后的逐项报告。</returns>
    private async Task<RestorePreview> InspectAsync(string archive, string? userFolder, RestorePreview? confirmed,
        string[] selected, bool overwrite, CancellationToken token)
    {
        archive = CheckExternalFile(archive);
        CheckPlainFile(archive);
        await using var input = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        var (manifest, digest) = ReadManifest(zip);
        if (confirmed != null && confirmed.Digest != digest)
            throw new InvalidDataException("归档清单已变化，请重新预览。");
        var catalog = new BackupCatalog(_storage, _plugins);
        var previous = confirmed?.Items.ToDictionary(i => i.Name, StringComparer.Ordinal);
        var chosen = selected.ToHashSet(StringComparer.Ordinal);
        var results = new List<RestoreItem>();
        foreach (var group in manifest.Items.GroupBy(item =>
            item.Name.IndexOf('/') is var index && index > 0 ? item.Name[..index] : string.Empty))
        {
            token.ThrowIfCancellationRequested();
            if (previous != null && !group.Any(item => chosen.Contains(item.Name)))
            {
                foreach (var item in group)
                    results.Add(new(item.Name, string.Empty, "未选择，保留本机内容", false));
                continue;
            }
            int start = results.Count;
            try
            {
                if (group.Key is UserDataDirectory.HostId or "originals")
                    await InspectGroupAsync(group, catalog.Sources, archive, userFolder, zip, previous, chosen, overwrite,
                        results, token).ConfigureAwait(false);
                else
                    await _plugins.WithBackupSourcesAsync(group.Key, true, (sources, current) =>
                        InspectGroupAsync(group, sources, archive, userFolder, zip, previous, chosen, overwrite,
                            results, current), token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is not OutOfMemoryException)
            {
                if (results.Count - start == group.Count())
                    throw;
                foreach (var item in group.Skip(results.Count - start))
                    results.Add(new(item.Name, string.Empty, "无法恢复：" + ex.Message, false));
            }
        }

        string retention = manifest.KeepDays.HasValue ? $"{manifest.KeepDays} 天" : "长期";
        string summary = $"来源版本 {manifest.Source}，创建于 {manifest.Created.ToLocalTime():g}，建议保留 {retention}。\n" +
            string.Join("\n", manifest.Omitted);
        return new(archive, digest, userFolder, summary, results.ToArray());
    }

    /// <summary>
    /// 在单个所有者的声明有效期间校验或提交该组文件。
    /// </summary>
    /// <param name="items">同一所有者的文件。</param>
    /// <param name="sources">当前所有者的本地资料声明。</param>
    /// <param name="archive">归档文件路径。</param>
    /// <param name="userFolder">用户原件恢复目录。</param>
    /// <param name="zip">正在读取的归档。</param>
    /// <param name="previous">用户确认时的预览结果，空表示只读预览。</param>
    /// <param name="chosen">已选择的项目。</param>
    /// <param name="overwrite">用户的覆盖确认。</param>
    /// <param name="results">本次报告中的逐项结论。</param>
    /// <param name="token">用户取消或插件停止令牌。</param>
    /// <returns>本组处理任务。</returns>
    private static async Task InspectGroupAsync(IEnumerable<Item> items, Dictionary<string, BackupSource> sources,
        string archive, string? userFolder, ZipArchive zip, Dictionary<string, RestoreItem>? previous,
        HashSet<string> chosen, bool overwrite, List<RestoreItem> results, CancellationToken token)
    {
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            string target = string.Empty;
            try
            {
                if (previous != null && !chosen.Contains(item.Name))
                {
                    results.Add(new(item.Name, target, "未选择，保留本机内容", false));
                    continue;
                }
                var entry = zip.GetEntry(item.Name);
                if (entry == null || entry.Length != item.Length)
                    throw new InvalidDataException("缺少文件或文件长度不符。");
                var source = ResolveTarget(item.Name, sources, userFolder, out target);
                if (string.Equals(archive, target, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("原件目标与当前备份包冲突。");
                bool exists = Exists(target);
                bool replace = exists && (source == null || source.IsRoot);
                var expected = previous?.GetValueOrDefault(item.Name);
                if (previous != null && (expected == null || !expected.CanRestore ||
                    expected.Target != target || expected.Overwrite != replace || (replace && !overwrite)))
                    throw new IOException("目标变化或缺少覆盖许可，请重新预览。");

                if (source?.Process != null)
                {
                    // 完整帧还含协议头及应用头，分配前先限制归档申报的解压长度。
                    if (entry.Length > new ExtenderApp.Serialization.SerializationOptions().MaxPayloadBytes + 65536L + 1024)
                        throw new InvalidDataException("资料超出序列化帧长度上限。");
                    using var memory = new MemoryStream((int)entry.Length);
                    await CopyVerifiedAsync(entry, item, memory, token).ConfigureAwait(false);
                    memory.Position = 0;
                    await source.Process(memory, previous != null, expected, token).ConfigureAwait(false);
                }
                else if (previous == null || (source != null && exists))
                    await CopyVerifiedAsync(entry, item, Stream.Null, token).ConfigureAwait(false);
                else
                    await CommitOriginalAsync(entry, item, target, replace, expected?.Original, token).ConfigureAwait(false);

                if (exists && source is { IsRoot: false })
                    results.Add(new(item.Name, target, "保留已有种子或续传文件", false));
                else if (previous != null)
                    results.Add(new(item.Name, target, "已恢复", false));
                else
                {
                    string? original = null;
                    if (replace)
                    {
                        await using var file = StorageFileIdentity.OpenOriginal(target);
                        original = await StorageFileIdentity.OriginalIdentityAsync(file, token).ConfigureAwait(false);
                    }
                    string status = !replace ? "新建" : source == null ? "覆盖已有用户原件" : "覆盖已有应用资料";
                    results.Add(new(item.Name, target, status, true, replace, original));
                }
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                results.Add(new(item.Name, target, "无法恢复：" + ex.Message, false));
            }
        }
    }

    #endregion

    #region 清单和目标校验

    /// <summary>
    /// 读取定长摘要和有界清单，拒绝重复名称或未声明的归档内容。
    /// </summary>
    /// <param name="zip">只读归档。</param>
    /// <returns>当前支持的清单及实际摘要。</returns>
    private static (Manifest, string) ReadManifest(ZipArchive zip)
    {
        var info = zip.GetEntry("manifest.json");
        var checksum = zip.GetEntry("manifest.sha256");
        if (info == null || info.Length is <= 0 or > ManifestLimit || checksum?.Length != 32)
            throw new InvalidDataException("缺少有效的备份清单或摘要。");
        var data = new byte[(int)info.Length];
        using (var stream = info.Open())
            stream.ReadExactly(data);
        Span<byte> expected = stackalloc byte[32];
        using (var stream = checksum.Open())
            stream.ReadExactly(expected);
        if (!SHA256.HashData(data).AsSpan().SequenceEqual(expected))
            throw new InvalidDataException("清单摘要不匹配。");
        var manifest = JsonSerializer.Deserialize<Manifest>(data);
        if (manifest is not { Version: 1, Items.Count: > 0, Omitted: not null } ||
            !Version.TryParse(manifest.Source, out _) || manifest.Created == default || manifest.KeepDays is <= 0)
            throw new InvalidDataException("不支持或不完整的备份清单。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "manifest.json", "manifest.sha256" };
        foreach (var item in manifest.Items)
            if (item == null || string.IsNullOrWhiteSpace(item.Name) || !names.Add(item.Name) ||
                item.Length < 0 || item.Digest?.Length != 64)
                throw new InvalidDataException("存在重复或不完整的文件记录。");
        if (zip.Entries.Count != names.Count || zip.Entries.Any(entry => !names.Remove(entry.FullName)))
            throw new InvalidDataException("ZIP 文件与清单不一致。");
        return (manifest, Convert.ToHexString(expected));
    }

    /// <summary>
    /// 只使用本机资料登记或用户选择的原件目录生成路径。
    /// </summary>
    /// <param name="name">清单内的逻辑名称。</param>
    /// <param name="sources">本机资料登记。</param>
    /// <param name="userFolder">用户选择的原件路径。</param>
    /// <param name="target">核对后的目标路径。</param>
    /// <returns>应用资料登记，用户原件返回空。</returns>
    private static BackupSource? ResolveTarget(string name, Dictionary<string, BackupSource> sources, string? userFolder, out string target)
    {
        if (sources.TryGetValue(name, out var root) && root.Process != null)
        {
            target = root.Path;
            return root;
        }
        int split = name.LastIndexOf('/');
        if (split <= 0 || !ValidName(name[(split + 1)..]))
            throw new InvalidDataException("文件名称不符合要求。");
        string id = name[..split];
        string file = name[(split + 1)..];
        if (id == "originals")
        {
            if (userFolder == null)
                throw new IOException("请先选择媒体和下载原件的恢复目录。");
            target = CheckExternalFile(Path.Combine(userFolder, file));
            return null;
        }
        if (!sources.TryGetValue(id, out var source) || source.Process != null || !IsRecoveryFile(id, file))
            throw new InvalidDataException("本机没有对应的已启用插件或资料声明。");
        target = Path.Combine(source.Path, file);
        return source;
    }

    /// <summary>
    /// 仅在明确未找到时允许恢复为新文件。
    /// </summary>
    /// <param name="path">已限定范围的路径。</param>
    /// <returns>目标文件是否存在。</returns>
    private static bool Exists(string path)
    {
        try
        {
            CheckDirectoryChain(Path.GetDirectoryName(path)!, false);
            CheckPlainFile(path);
            return true;
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// 验证解压后的实际长度和文件摘要。
    /// </summary>
    /// <param name="entry">归档条目。</param>
    /// <param name="item">对应清单。</param>
    /// <param name="target">接收数据的流。</param>
    /// <param name="token">操作取消令牌。</param>
    /// <returns>校验完成的任务。</returns>
    private static async Task CopyVerifiedAsync(ZipArchiveEntry entry, Item item, Stream target, CancellationToken token)
    {
        await using var input = entry.Open();
        if (await TransferAsync(input, target, item.Length, token).ConfigureAwait(false) != item.Digest)
            throw new InvalidDataException("内容摘要与清单不一致。");
    }

    /// <summary>
    /// 在目标目录验证原格式文件，只有用户单独确认的原件才允许替换。
    /// </summary>
    /// <param name="entry">待恢复的条目。</param>
    /// <param name="item">对应的清单记录。</param>
    /// <param name="target">已核对的目的位置。</param>
    /// <param name="replace">是否明确允许替换已有原件。</param>
    /// <param name="original">预览时核实的原件身份及内容。</param>
    /// <param name="token">提交前的取消令牌。</param>
    /// <returns>实际写入结束的任务。</returns>
    private static async Task CommitOriginalAsync(ZipArchiveEntry entry, Item item, string target, bool replace,
        string? original, CancellationToken token)
    {
        string directory = Path.GetDirectoryName(target)!;
        CheckDirectoryChain(directory, true);
        string temporary = Path.Combine(directory, Path.GetRandomFileName());
        bool cleanup = false;
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous))
            {
                cleanup = true;
                await CopyVerifiedAsync(entry, item, stream, token).ConfigureAwait(false);
                stream.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            if (replace)
            {
                CheckDirectoryChain(directory, false);
                CheckPlainFile(target);
                await using var current = StorageFileIdentity.OpenOriginal(target);
                if (original == null || await StorageFileIdentity.OriginalIdentityAsync(current, token).ConfigureAwait(false) != original)
                    throw new IOException("预览后原件已变化，请重新预览并确认覆盖。");
                token.ThrowIfCancellationRequested();
                File.Replace(temporary, target, null);
            }
            else
                File.Move(temporary, target, false);
            cleanup = false;
        }
        finally
        {
            if (cleanup)
                File.Delete(temporary);
        }
    }

    #endregion
}
