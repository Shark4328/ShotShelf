using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ScreenLine
{
    internal sealed class ClipboardPicture
    {
        public byte[] Bytes;
        public string Extension;
    }

    internal sealed class CapturePipeline : IDisposable
    {
        readonly Gallery gallery;
        readonly Dispatcher dispatcher;
        readonly string folder;
        readonly CaptureReceipts receipts = new CaptureReceipts();
        readonly Dictionary<string, int> pending = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> processing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        readonly DateTime launched = DateTime.UtcNow;
        FileSystemWatcher watcher;
        uint clipboardSequence;
        DateTime clipboardDue = DateTime.MaxValue;
        bool clipboardBusy, disposed;
        int ticks;
        // origin 只用于文件夹导入的飞入起点；内置截图与剪贴板收集传 null，保证到达动画一致。
        public event Action<CaptureItem, Point?> Arrived;
        public event Action<CaptureItem> Stored;
        public event Action<string> Failed;

        public CapturePipeline(Gallery gallery, Dispatcher dispatcher, string folder)
        {
            this.gallery = gallery;
            this.dispatcher = dispatcher;
            this.folder = folder;
            clipboardSequence = WindowsNative.GetClipboardSequenceNumber();
            timer.Tick += Tick;
        }

        public bool CollectClipboard
        {
            get { return gallery.Store.State.CollectClipboard; }
            set
            {
                gallery.Store.State.CollectClipboard = value;
                gallery.Store.Save();
                clipboardSequence = WindowsNative.GetClipboardSequenceNumber();
                clipboardDue = DateTime.MaxValue;
                gallery.Notify();
            }
        }

        public bool AutoHang
        {
            get { return gallery.Store.State.AutoHang; }
            set
            {
                gallery.Store.State.AutoHang = value;
                gallery.Store.Save();
                gallery.Notify();
            }
        }

        public void IgnoreCurrentClipboard()
        {
            clipboardSequence = WindowsNative.GetClipboardSequenceNumber();
            clipboardDue = DateTime.MaxValue;
        }

        public async Task Start()
        {
            AttachWatcher();
            timer.Start();
            var saved = gallery.Store.State.Images.ToArray();
            var collected = saved.Concat(gallery.Store.State.Collection);
            if (Directory.Exists(gallery.Store.Inbox))
                collected = collected.Concat(Directory.EnumerateFiles(gallery.Store.Inbox).Where(FileRules.IsImage));
            // 恢复图片篮子时不触发自动挂图，也不重新计入截图去重记录。
            foreach (string path in collected.Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
            {
                if (disposed) return;
                if (!File.Exists(path)) continue;
                try
                {
                    ImageContent image = await Task.Run(() => ImageContent.Read(path, false));
                    if (disposed) return;
                    if (saved.Contains(path, StringComparer.OrdinalIgnoreCase)) gallery.Add(path, image);
                    else gallery.Collect(path, image);
                }
                catch (IOException) { }
                catch (NotSupportedException) { }
                catch (UnauthorizedAccessException) { }
                catch (Exception error)
                {
                    if (!IsBadImage(error)) throw;
                    // 单个损坏图片不再中断整批恢复，记录后继续处理后续文件。
                    gallery.Store.Log(error);
                }
            }
        }

        // 统一判定「单张图片本身损坏或无法解码」：这类错误只应跳过该文件，
        // 不应中断整批恢复，也不应冒泡成启动失败或运行期未处理异常。
        // 只允许作用在「读图解码」这一层；Save / gallery / Arrived 的异常必须走正常失败路径，
        // 否则保存失败会被当成坏图静默吞掉。
        internal static bool IsBadImage(Exception error)
        {
            // FileFormatException 继承 IOException，必须显式列出，否则会被外层的 IOException 分支抢走。
            return error is InvalidDataException
                || error is System.IO.FileFormatException
                || error is ArgumentException
                || error is OverflowException
                || error is System.Runtime.InteropServices.COMException
                || error is NotSupportedException;
        }

        // 只包住解码调用：坏图在这里被识别并跳过，其余阶段的异常照常按失败处理。
        async Task<ImageContent> ReadImage(string path)
        {
            try { return await Task.Run(() => ImageContent.Read(path)); }
            catch (Exception error)
            {
                if (!IsBadImage(error)) throw;
                gallery.Store.Log(error);
                if (Failed != null) Failed("这张图片暂时无法读取，已跳过。");
                return null;
            }
        }

        void AttachWatcher()
        {
            if (watcher != null || !Directory.Exists(folder)) return;
            watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite };
            watcher.Created += delegate(object sender, FileSystemEventArgs args) { Queue(args.FullPath); };
            watcher.Changed += delegate(object sender, FileSystemEventArgs args) { Queue(args.FullPath); };
            watcher.Renamed += delegate(object sender, RenamedEventArgs args) { Queue(args.FullPath); };
            watcher.EnableRaisingEvents = true;
            foreach (string path in Directory.EnumerateFiles(folder))
            {
                if (File.GetCreationTimeUtc(path) < launched) seen.Add(path);
                else Queue(path);
            }
        }

        void Queue(string path)
        {
            if (!FileRules.IsImage(path) || disposed) return;
            dispatcher.BeginInvoke(new Action(delegate { if (!disposed && !seen.Contains(path)) pending[path] = 0; }));
        }

        public void ClipboardChanged()
        {
            if (CollectClipboard && WindowsNative.GetClipboardSequenceNumber() != clipboardSequence)
                clipboardDue = DateTime.UtcNow.AddMilliseconds(160);
        }

        void Tick(object sender, EventArgs args)
        {
            AttachWatcher();
            foreach (var candidate in pending.ToArray())
                if (!processing.Contains(candidate.Key)) ProcessFile(candidate.Key);
            if (!clipboardBusy && DateTime.UtcNow >= clipboardDue)
            {
                clipboardDue = DateTime.MaxValue;
                ReadClipboard();
            }
            if (++ticks % 10 == 0)
            {
                gallery.Prune();
                foreach (var item in gallery.Collected.ToArray())
                    if (!processing.Contains(item.Path) && File.GetLastWriteTimeUtc(item.Path) != item.Written) Refresh(item);
            }
        }

        async void ProcessFile(string path)
        {
            processing.Add(path);
            bool complete = false;
            Exception failure = null;
            try { complete = await Import(path, CaptureSource.Folder, true); }
            catch (Exception error) { failure = error; }
            finally { processing.Remove(path); }
            if (disposed) return;
            if (complete) { seen.Add(path); pending.Remove(path); return; }
            if (!pending.ContainsKey(path))
            {
                // 待处理表里已经没有这个文件（期间被重新排队或已另行处理）：只记一次日志，不再无限重试。
                if (failure != null)
                {
                    try { gallery.Store.Log(failure); }
                    catch (Exception) { }
                }
                return;
            }
            if (++pending[path] < 20) return;
            // 达到重试上限：彻底放弃。旧实现里 Import 抛异常时 complete 永不赋值，
            // pending 既不计数也不移除，Tick 会每 200ms 无限重试并把 error.log 撑爆。
            pending.Remove(path);
            // 只有异常路径才写 seen：Import 返回 false 的正常失败可能只是文件被别的进程长时间独占，
            // 锁释放后还要允许 watcher 事件重新排队（旧实现达上限时也只移除 pending、不写 seen）。
            if (failure != null) seen.Add(path);
            // 放弃时无条件记一条日志：正常失败路径原本零日志零提示，用户完全看不到这张图为什么没进来。
            // 只在放弃这一刻写一次，不会退化成每 200ms 写日志。
            try
            {
                gallery.Store.Log(failure ?? new InvalidOperationException("导入已放弃（重试 20 次仍失败）：" + path));
            }
            catch (Exception) { }
        }

        public async Task<bool> Import(string path, CaptureSource? source, bool announce)
        {
            if (source.HasValue ? gallery.ContainsCollected(path) : gallery.Contains(path)) return true;
            string copy = null;
            try
            {
                ImageContent image = await ReadImage(path);
                // 坏图已在读图阶段识别并记录，按「已处理」收尾，避免 Tick 反复重试同一个坏文件。
                if (image == null) return true;
                if (disposed) return false;
                if (source.HasValue && !receipts.Accept(image.Fingerprint, source.Value, DateTime.UtcNow)) return true;
                if (!source.HasValue && !FileRules.IsInside(path, gallery.Store.Inbox))
                {
                    copy = await Task.Run(() => CopyToInbox(path));
                    if (disposed) return false;
                    path = copy;
                }
                if (source.HasValue && !AutoHang) gallery.Collect(path, image);
                else
                {
                    gallery.Add(path, image);
                    if (announce && Arrived != null)
                    {
                        var cursor = WindowsNative.Cursor();
                        Arrived(gallery.Items[gallery.Items.Count - 1], source.HasValue ? new Point?(new Point(cursor.X, cursor.Y)) : null);
                    }
                }
                return true;
            }
            // 保存、写入篮子、到达动画等阶段的异常一律按「本次失败」返回，
            // 不再被 IsBadImage 误判成坏图而静默吞掉。
            catch (IOException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally
            {
                if (copy != null && !gallery.ContainsCollected(copy) && File.Exists(copy)) File.Delete(copy);
            }
        }

        public string CopyToInbox(string path)
        {
            Directory.CreateDirectory(gallery.Store.Inbox);
            string name = Path.GetFileNameWithoutExtension(path) + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + Path.GetExtension(path);
            string copy = Path.Combine(gallery.Store.Inbox, name);
            try { File.Copy(path, copy); }
            catch { if (File.Exists(copy)) File.Delete(copy); throw; }
            return copy;
        }

        public void Hang(CaptureItem item)
        {
            if (disposed || gallery.Contains(item.Path)) return;
            if (!File.Exists(item.Path)) { gallery.Prune(); return; }
            gallery.Add(item.Path, item.Image);
            if (Arrived != null) Arrived(item, null);
        }

        public async Task<string> AcceptCapture(BitmapSource picture)
        {
            byte[] png = await Task.Run(() => ImageContent.EncodeClipboard(picture));
            ImageContent image = await Task.Run(() => ImageContent.Decode(png));
            string path = Path.Combine(gallery.Store.Inbox, "截图_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".png");
            Directory.CreateDirectory(gallery.Store.Inbox);
            await Task.Run(() => File.WriteAllBytes(path, png));
            if (disposed) return path;
            receipts.Accept(image.Fingerprint, CaptureSource.Clipboard, DateTime.UtcNow);
            CaptureItem item;
            if (AutoHang)
            {
                gallery.Add(path, image);
                item = gallery.Items.Last();
                if (Arrived != null) Arrived(item, null);
            }
            else item = gallery.Collect(path, image);
            if (Stored != null) Stored(item);
            var data = new DataObject(); data.SetImage(picture); data.SetData("PNG", new MemoryStream(png)); data.SetData(ClipboardRules.OwnFormat, "1");
            data.SetFileDropList(new System.Collections.Specialized.StringCollection { path });
            await WindowsClipboard.Write(data); IgnoreCurrentClipboard();
            return path;
        }

        async void Refresh(CaptureItem item)
        {
            processing.Add(item.Path);
            try
            {
                ImageContent image = null;
                try { image = await Task.Run(() => ImageContent.Read(item.Path)); }
                catch (Exception error)
                {
                    if (!IsBadImage(error)) throw;
                    // 坏图或无法解码：旧实现只吞异常、不更新 Written，Tick 每 2 秒又来一次，
                    // 反复读盘并把日志撑爆；这里记一次日志并终止对该文件的重试。
                    try { gallery.Store.Log(error); }
                    catch (Exception) { }
                    StopRefreshing(item);
                    return;
                }
                if (!disposed && gallery.Collected.Contains(item))
                {
                    item.Image = image;
                    item.Written = File.GetLastWriteTimeUtc(item.Path);
                    gallery.Notify();
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (NotSupportedException) { }
            catch (Exception error)
            {
                // 非预期异常同样要终止重试，避免无限刷新与日志膨胀。
                try { gallery.Store.Log(error); }
                catch (Exception) { }
                StopRefreshing(item);
            }
            finally { processing.Remove(item.Path); }
        }

        // 把 Written 对齐到当前文件时间，让 Tick 不再把同一张图当成「已更新」反复刷新。
        // 这里只负责让 Tick 不再命中，文件本身是否可读由 Prune/后续刷新处理，
        // 所以任何异常都吞掉——否则会从 async void Refresh 逃逸到全局处理器。
        static void StopRefreshing(CaptureItem item)
        {
            try { item.Written = File.GetLastWriteTimeUtc(item.Path); }
            catch (Exception) { }
        }

        async void ReadClipboard()
        {
            clipboardBusy = true;
            uint sequence = WindowsNative.GetClipboardSequenceNumber();
            try
            {
                if (!CollectClipboard || sequence == clipboardSequence) return;
                clipboardSequence = sequence;
                ClipboardPicture picture = await ReadClipboardImage(sequence);
                if (picture == null || disposed || !CollectClipboard || WindowsNative.GetClipboardSequenceNumber() != sequence) return;
                ImageContent content = await Task.Run(() => ImageContent.Decode(picture.Bytes));
                if (disposed || !CollectClipboard || WindowsNative.GetClipboardSequenceNumber() != sequence) return;
                if (!receipts.Accept(content.Fingerprint, CaptureSource.Clipboard, DateTime.UtcNow)) return;
                Directory.CreateDirectory(gallery.Store.Inbox);
                string path = Path.Combine(gallery.Store.Inbox, "截图_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8) + picture.Extension);
                await Task.Run(() => File.WriteAllBytes(path, picture.Bytes));
                if (disposed || !CollectClipboard || WindowsNative.GetClipboardSequenceNumber() != sequence) { File.Delete(path); return; }
                if (!AutoHang) gallery.Collect(path, content);
                else
                {
                    gallery.Add(path, content);
                    // 与 Ctrl+Alt+S 相同：只做货架展开、绳子回弹和卡片淡入，不创建卡片飞行。
                    if (Arrived != null) Arrived(gallery.Items[gallery.Items.Count - 1], null);
                }
            }
            catch (Exception error)
            {
                gallery.Store.Log(error);
                if (Failed != null) Failed("这张图片暂时无法读取，请重试。");
            }
            finally { clipboardBusy = false; }
        }

        internal static Task<ClipboardPicture> ReadClipboardImage(uint sequence)
        {
            return WindowsClipboard.ReadOnSta(delegate
            {
                IDataObject data = null;
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    if (WindowsNative.GetClipboardSequenceNumber() != sequence) return null;
                    try { data = Clipboard.GetDataObject(); break; }
                    catch (ExternalException) { System.Threading.Thread.Sleep(50); }
                }
                if (data == null || WindowsNative.GetClipboardSequenceNumber() != sequence) return null;
                string source = WindowsNative.ClipboardOwnerName();
                if (WindowsNative.GetClipboardSequenceNumber() != sequence) return null;
                return ReadImage(data, source).GetAwaiter().GetResult();
            });
        }

        internal static async Task<ClipboardPicture> ReadImage(IDataObject data, string source)
        {
            string imageFile;
            if (!ClipboardRules.IsImage(data, source, out imageFile)) return null;
            if (imageFile != null)
            {
                byte[] original = await Task.Run(delegate
                {
                    using (var stream = new FileStream(imageFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (stream.Length == 0 || stream.Length > 64L * 1024 * 1024) throw new InvalidDataException("图片文件大小无效");
                        return WindowsClipboard.ReadImageBytes(stream);
                    }
                });
                return new ClipboardPicture { Bytes = original, Extension = Path.GetExtension(imageFile) };
            }
            string extension;
            byte[] bytes = WindowsClipboard.ReadEncodedImage(data, out extension);
            if (bytes == null)
            {
                BitmapSource image = data.GetData(DataFormats.Bitmap) as BitmapSource;
                if (image == null) return null;
                image.Freeze(); bytes = await Task.Run(() => ImageContent.EncodeClipboard(image)); extension = ".png";
            }
            return bytes.Length > 64L * 1024 * 1024 ? null : new ClipboardPicture { Bytes = bytes, Extension = extension };
        }

        public void Dispose()
        {
            disposed = true;
            timer.Stop();
            if (watcher != null) watcher.Dispose();
        }
    }
}
