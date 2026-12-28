using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace ExtenderApp.Services;

/// <summary>
/// 通过原件句柄复核资料替换目标，并将恢复许可绑定到用户预览过的文件及内容。
/// </summary>
internal static class StorageFileIdentity
{
    /// <summary>
    /// Windows 文件句柄信息中的卷号、创建时间和文件索引。
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct FileIdentity
    {
        /// <summary>
        /// 卷序列号。
        /// </summary>
        [FieldOffset(28)]
        public uint Volume;

        /// <summary>
        /// 文件索引高位。
        /// </summary>
        [FieldOffset(44)]
        public uint High;

        /// <summary>
        /// 文件索引低位。
        /// </summary>
        [FieldOffset(48)]
        public uint Low;

        /// <summary>
        /// 创建时间的原始文件时间值。
        /// </summary>
        [FieldOffset(4)]
        public long Created;
    }

    /// <summary>
    /// 从已经打开的文件取得实际文件身份。
    /// </summary>
    /// <param name="file">指向待核实原件的文件句柄。</param>
    /// <param name="identity">实际文件信息。</param>
    /// <returns>系统是否成功取得文件信息。</returns>
    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileIdentity identity);

    /// <summary>
    /// 核验时拒绝并发写入，允许最后通过替换操作提交。
    /// </summary>
    /// <param name="path">原件绝对路径。</param>
    /// <returns>由调用方持有至校验或替换完成的只读流。</returns>
    internal static FileStream OpenOriginal(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);

    /// <summary>
    /// 核对文件身份和内容，确保计算摘要期间同名路径没有改指其他文件。
    /// </summary>
    /// <param name="file">用于读取身份和内容的实际原件。</param>
    /// <param name="token">操作取消令牌。</param>
    /// <returns>本机文件身份和完整内容摘要。</returns>
    internal static async Task<string> OriginalIdentityAsync(FileStream file, CancellationToken token)
    {
        if (!GetFileInformationByHandle(file.SafeFileHandle, out var identity))
            throw new IOException("无法确定原件身份，已停止覆盖。");
        file.Position = 0;
        var digest = await SHA256.HashDataAsync(file, token).ConfigureAwait(false);
        EnsureSameFile(file, identity);
        return $"{identity.Volume:X8}{identity.High:X8}{identity.Low:X8}{identity.Created:X16}:{Convert.ToHexString(digest)}";
    }

    /// <summary>
    /// 替换前确认当前路径仍然指向已完整校验的那一份原件。
    /// </summary>
    /// <param name="file">保持打开的原件。</param>
    internal static void EnsureSameFile(FileStream file)
    {
        if (!GetFileInformationByHandle(file.SafeFileHandle, out var identity))
            throw new IOException("无法确定原件身份，已停止覆盖。");
        EnsureSameFile(file, identity);
    }

    /// <summary>
    /// 以同名路径重新打开文件并比较实际身份。
    /// </summary>
    /// <param name="file">已校验的原件。</param>
    /// <param name="identity">原件卷号及文件索引。</param>
    private static void EnsureSameFile(FileStream file, FileIdentity identity)
    {
        using var current = File.OpenHandle(file.Name, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (!GetFileInformationByHandle(current, out var actual) || identity.Volume != actual.Volume ||
            identity.High != actual.High || identity.Low != actual.Low || identity.Created != actual.Created)
            throw new IOException("核对期间原件已变化，请重新预览。");
    }
}
