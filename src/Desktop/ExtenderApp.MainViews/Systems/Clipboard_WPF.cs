using System.Collections.Specialized;
using System.IO;
using System.Windows;
using ExtenderApp.Abstract;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.MainViews.Systems
{
    /// <summary>
    /// ExtenderApp的剪贴板实现，封装了对System.Windows.Clipboard的调用，并通过IDispatcherService确保在UI线程上执行剪贴板操作。
    /// </summary>
    internal class Clipboard_WPF : IClipboard
    {
        /// <summary>
        /// 提供跨线程剪贴板操作所需的界面调度服务。
        /// </summary>
        private readonly IDispatcherService _dispatcherService;

        /// <summary>
        /// 初始化宿主剪贴板。
        /// </summary>
        /// <param name="dispatcherService">宿主界面调度服务。</param>
        public Clipboard_WPF(IDispatcherService dispatcherService)
        {
            _dispatcherService = dispatcherService;
        }

        /// <summary>
        /// 清空剪贴板。
        /// </summary>
        public void Clear()
        {
            if (_dispatcherService.CheckAccess())
            {
                Clipboard.Clear();
                return;
            }
            _dispatcherService.Invoke(Clipboard.Clear);
        }

        #region 剪贴板读取

        /// <summary>
        /// 检查剪贴板中是否包含音频。
        /// </summary>
        /// <returns>包含音频时返回真。</returns>
        public bool ContainsAudio()
        {
            if (_dispatcherService.CheckAccess())
                return Clipboard.ContainsAudio();
            return _dispatcherService.InvokeAsync(Clipboard.ContainsAudio).GetAwaiter().GetResult();
        }

        /// <summary>
        /// 检查剪贴板中是否有指定格式的数据。
        /// </summary>
        /// <param name="format">要检查的格式。</param>
        /// <returns>包含指定格式时返回真。</returns>
        public bool ContainsData(string format)
        {
            if (_dispatcherService.CheckAccess())
                return Clipboard.ContainsData(format);
            return _dispatcherService.InvokeAsync(() => Clipboard.ContainsData(format)).GetAwaiter().GetResult();
        }

        /// <summary>
        /// 检查剪贴板中是否包含文件列表。
        /// </summary>
        /// <returns>包含文件列表时返回真。</returns>
        public bool ContainsFileDropList()
        {
            if (_dispatcherService.CheckAccess())
                return Clipboard.ContainsFileDropList();
            return _dispatcherService.InvokeAsync(Clipboard.ContainsFileDropList).GetAwaiter().GetResult();
        }

        /// <summary>
        /// 检查剪贴板中是否包含文本。
        /// </summary>
        /// <returns>包含文本时返回真。</returns>
        public bool ContainsText()
        {
            if (_dispatcherService.CheckAccess())
                return Clipboard.ContainsText();
            return _dispatcherService.InvokeAsync(Clipboard.ContainsText).GetAwaiter().GetResult();
        }

        /// <summary>
        /// 检查剪贴板中是否包含指定格式的文本。
        /// </summary>
        /// <param name="format">要检查的文本格式。</param>
        /// <returns>包含指定格式的文本时返回真。</returns>
        public bool ContainsText(Contracts.TextDataFormat format)
        {
            if (_dispatcherService.CheckAccess())
                return Clipboard.ContainsText((TextDataFormat)format);
            return _dispatcherService.InvokeAsync(() => Clipboard.ContainsText((TextDataFormat)format)).GetAwaiter().GetResult();
        }

        /// <summary>
        /// 读取剪贴板中的文本。
        /// </summary>
        /// <returns>当前剪贴板文本。</returns>
        public string GetText()
        {
            if (_dispatcherService.CheckAccess())
                return Clipboard.GetText();
            return _dispatcherService.InvokeAsync(Clipboard.GetText).GetAwaiter().GetResult();
        }

        /// <summary>
        /// 读取剪贴板中指定格式的文本。
        /// </summary>
        /// <param name="format">要读取的文本格式。</param>
        /// <returns>指定格式的剪贴板文本。</returns>
        public string GetText(Contracts.TextDataFormat format)
        {
            if (_dispatcherService.CheckAccess())
                return Clipboard.GetText((TextDataFormat)format);
            return _dispatcherService.InvokeAsync(() => Clipboard.GetText((TextDataFormat)format)).GetAwaiter().GetResult();
        }

        #endregion

        #region 剪贴板写入

        /// <summary>
        /// 将音频字节写入剪贴板。
        /// </summary>
        /// <param name="audioBytes">音频字节。</param>
        public void SetAudio(byte[] audioBytes)
        {
            if (_dispatcherService.CheckAccess())
            {
                Clipboard.SetAudio(audioBytes);
                return;
            }
            _dispatcherService.Invoke(() => Clipboard.SetAudio(audioBytes));
        }

        /// <summary>
        /// 将音频流写入剪贴板。
        /// </summary>
        /// <param name="audioStream">音频流。</param>
        public void SetAudio(Stream audioStream)
        {
            if (_dispatcherService.CheckAccess())
            {
                Clipboard.SetAudio(audioStream);
                return;
            }
            _dispatcherService.Invoke(() => Clipboard.SetAudio(audioStream));
        }

        /// <summary>
        /// 将数据对象写入剪贴板。
        /// </summary>
        /// <param name="data">要写入的数据。</param>
        public void SetDataObject(object data)
        {
            if (_dispatcherService.CheckAccess())
            {
                Clipboard.SetDataObject(data);
                return;
            }
            _dispatcherService.Invoke(() => Clipboard.SetDataObject(data));
        }

        /// <summary>
        /// 将数据对象写入剪贴板并指定是否持久保留。
        /// </summary>
        /// <param name="data">要写入的数据。</param>
        /// <param name="copy">应用退出后是否保留数据。</param>
        public void SetDataObject(object data, bool copy)
        {
            if (_dispatcherService.CheckAccess())
            {
                Clipboard.SetDataObject(data, copy);
                return;
            }
            _dispatcherService.Invoke(() => Clipboard.SetDataObject(data, copy));
        }

        /// <summary>
        /// 将文件列表写入剪贴板。
        /// </summary>
        /// <param name="fileDropList">要写入的文件列表。</param>
        public void SetFileDropList(StringCollection fileDropList)
        {
            if (_dispatcherService.CheckAccess())
            {
                Clipboard.SetFileDropList(fileDropList);
                return;
            }
            _dispatcherService.Invoke(() => Clipboard.SetFileDropList(fileDropList));
        }

        /// <summary>
        /// 将文本写入剪贴板。
        /// </summary>
        /// <param name="text">要写入的文本。</param>
        public void SetText(string text)
        {
            if (_dispatcherService.CheckAccess())
            {
                Clipboard.SetText(text);
                return;
            }
            _dispatcherService.Invoke(() => Clipboard.SetText(text));
        }

        /// <summary>
        /// 按指定格式将文本写入剪贴板。
        /// </summary>
        /// <param name="text">要写入的文本。</param>
        /// <param name="format">文本格式。</param>
        public void SetText(string text, Contracts.TextDataFormat format)
        {
            if (_dispatcherService.CheckAccess())
            {
                Clipboard.SetText(text, (TextDataFormat)format);
                return;
            }
            _dispatcherService.Invoke(() => Clipboard.SetText(text, (TextDataFormat)format));
        }

        #endregion
    }
}
