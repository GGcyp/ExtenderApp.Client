using System.IO;
using ExtenderApp.FFmpegEngines.Medias;
using ExtenderApp.Media.Models;

namespace ExtenderApp.Media;

/// <summary>
/// 将一次打开的媒体与播放器关联。重新打开已关闭的媒体会产生新的会话标识。
/// </summary>
internal sealed class MediaPlaybackSession
{
    /// <summary>
    /// 获取本次播放的唯一标识。
    /// </summary>
    internal Guid SessionId { get; } = Guid.NewGuid();

    /// <summary>
    /// 获取播放列表中的媒体条目。
    /// </summary>
    internal MediaInfo Media { get; }

    /// <summary>
    /// 获取本次会话独占的播放器，当前状态和位置均以此实例为准。
    /// </summary>
    internal IMediaPlayer Player { get; }

    /// <summary>
    /// 打开时读取的文件属性，不在关闭时重新推断文件身份。
    /// </summary>
    internal FileInfo File { get; }

    /// <summary>
    /// 会话是否仍允许记入观看历史，清除历史后不补记。
    /// </summary>
    internal bool RecordHistory { get; set; }

    /// <summary>
    /// 将已准备好输出的播放器交给播放服务管理。
    /// </summary>
    /// <param name="media">播放列表中的媒体条目。</param>
    /// <param name="player">本次打开创建的播放器。</param>
    /// <param name="file">已检查的文件属性。</param>
    internal MediaPlaybackSession(MediaInfo media, IMediaPlayer player, FileInfo file)
    {
        File = file;
        Media = media;
        Player = player;
    }
}
