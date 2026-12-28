using System.Windows.Media;
using System.Windows.Media.Imaging;
using ExtenderApp.Contracts;
using ExtenderApp.Views;

namespace ExtenderApp.FFmpegEngines.Medias.Outputs
{
    /// <summary>
    /// 视频输出接口实现类
    /// </summary>
    internal class VideoOutput : DisposableObject, IVideoOutput
    {
        public FFmpegMediaType MediaType => FFmpegMediaType.VIDEO;

        public NativeMemoryBitmap NativeMemoryBitmap { get; }

        public VideoOutput(int width, int height, int dpix, int dpiy, PixelFormat format, BitmapPalette palette)
        {
            NativeMemoryBitmap = new(width, height, dpix, dpiy, format, palette);
        }

        public void PlayerStateChange(PlayerState state)
        {
        }

        /// <summary>
        /// 将当前帧已写入的像素数据复制到显示位图。
        /// </summary>
        /// <param name="frame">解码后的视频帧。</param>
        public void WriteFrame(FFmpegFrame frame)
        {
            NativeMemoryBitmap.Write(frame.Block.CommittedSpan);
        }

        protected override void DisposeManagedResources()
        {
            NativeMemoryBitmap.Dispose();
        }
    }
}