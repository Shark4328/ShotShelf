using System;
using System.Collections.Specialized;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("ShotShelf · 图架")]
[assembly: AssemblyProduct("ShotShelf")]
[assembly: AssemblyDescription("图架：把截图挂在屏幕上沿，随手复制、拖拽和保存。")]
[assembly: AssemblyVersion("1.0.9.0")]
[assembly: AssemblyFileVersion("1.0.9.0")]
[assembly: AssemblyInformationalVersion("1.0.9")]

namespace ScreenLine
{
    internal sealed class DesktopController : IDisposable
    {
        public readonly Gallery Gallery;
        public readonly CapturePipeline Captures;
        public readonly TextCollection Texts;
        public readonly ShelfWindow Shelf;
        readonly WindowsEvents events;
        readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
        LightNotice notice;
        readonly CheckBox collect;
        readonly CheckBox collectText;
        readonly CheckBox autoHang;
        internal readonly TrayPanel TrayMenu;
        internal AppearanceWindow Appearance { get; private set; }
        internal BasketWindow Basket { get; private set; }
        internal TextWindow TextWindow { get; private set; }
        internal CaptureWindow Capture { get; private set; }
        CaptureWindow capturePool;
        internal ShortcutWindow ShortcutSettings { get; private set; }
        CleanupWindow cleanupWindow;
        bool cleaning;
        readonly MenuItem captureMenu;
        internal readonly List<ImageEditorWindow> Editors = new List<ImageEditorWindow>();
        readonly AppUpdates updates = new AppUpdates();
        readonly CancellationTokenSource updateLifetime = new CancellationTokenSource();
        readonly DispatcherTimer updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        readonly DispatcherTimer cleanupTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        readonly MenuItem updateMenu;
        readonly bool automaticUpdates;
        UpdateRelease availableUpdate;
        UpdateWindow updateWindow;
        bool checkingUpdates, disposed;
        internal Func<Forms.Screen, Task<CaptureShot>> CaptureSource = CaptureShotRules.CaptureAsync;
        uint textClipboardSequence;
        int textClipboardVersion;
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public DesktopController(StateStore store, string screenshots, bool automaticUpdates = true)
        {
            this.automaticUpdates = automaticUpdates;
            // 菜单项没有异常保护，注入日志与提示后由 MenuGuard 统一兜底。
            MenuGuard.Store = store;
            MenuGuard.Notify = Notice;
            Gallery = new Gallery(store);
            Texts = new TextCollection(store);
            Captures = new CapturePipeline(Gallery, Application.Current.Dispatcher, screenshots);
            Shelf = new ShelfWindow(Gallery, Act, EnableClipboard);
            Shelf.BasketRequested += ShowBasket;
            Shelf.TextRequested += ShowTexts;
            Texts.Changed += Shelf.UpdateTexts;
            events = new WindowsEvents();
            events.RegisterCapture(store.State.CaptureModifiers, store.State.CaptureKey);
            events.CaptureRequested += ShowCapture;
            events.ToggleRequested += Shelf.Toggle;
            events.ExitRequested += Exit;
            events.ClipboardChanged += Captures.ClipboardChanged;
            textClipboardSequence = WindowsNative.GetClipboardSequenceNumber();
            events.ClipboardChanged += CollectClipboardText;
            Captures.Arrived += Shelf.ShowNewCapture;
            // 落盘反馈和自动挂图解耦：关闭自动上绳时也要有提示，并且照常触发清理。
            Captures.Stored += delegate(CaptureItem item) { if (!Captures.AutoHang) Notice("已存入图片篮子"); };
            Captures.Stored += async delegate { await RunCleanup(); };
            Captures.Failed += Notice;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ShotShelf.Icon"))
                tray.Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
            tray.Text = "ShotShelf · 图架";
            TrayMenu = new TrayPanel();
            SyncScreens();
            TrayMenu.Opened += delegate { SyncScreens(); };
            TrayMenu.ScreenMenu.Opened += delegate { SyncScreens(); };
            TrayMenu.OnAction(TrayMenu.VisibilityButton, delegate { Shelf.Toggle(); });
            if (events.ShortcutAvailable) TrayMenu.Shortcut.Text = "Ctrl+Alt+T";
            else Notice("Ctrl+Alt+T 已被占用，可点击托盘图标打开。");
            TrayMenu.OnAction(TrayMenu.BasketButton, ShowBasket);
            TrayMenu.OnAction(TrayMenu.TextButton, ShowTexts);
            autoHang = TrayMenu.AutoHang;
            TrayMenu.OnToggle(autoHang, Captures.AutoHang, delegate(bool value) { if (Captures.AutoHang != value) Captures.AutoHang = value; });
            Gallery.Changed += SyncAutoHang;
            collect = TrayMenu.Pictures;
            TrayMenu.OnToggle(collect, Captures.CollectClipboard, delegate(bool value) { Captures.CollectClipboard = value; Shelf.Update(); });
            collectText = TrayMenu.Text;
            TrayMenu.OnToggle(collectText, Texts.CollectClipboard, delegate(bool value)
            {
                textClipboardVersion++;
                textClipboardSequence = WindowsNative.GetClipboardSequenceNumber();
                Texts.CollectClipboard = value;
            });
            TrayMenu.OnAction(TrayMenu.AppearanceButton, ShowAppearance);
            var more = TrayMenu.MoreMenu;
            MenuItem topHoverToggle = null;
            topHoverToggle = more.AddAction("鼠标移至顶部时展开", "show", delegate
            {
                try { Shelf.SetRevealOnTopHover(topHoverToggle.IsChecked); }
                catch (Exception error) { topHoverToggle.IsChecked = store.State.RevealOnTopHover; store.Log(error); Notice("顶部展开设置保存失败"); }
            });
            topHoverToggle.IsCheckable = true;
            topHoverToggle.IsChecked = store.State.RevealOnTopHover;
            MenuItem previewToggle = null;
            previewToggle = more.AddAction("悬停预览", "picture", delegate
            {
                bool previous = store.State.HoverPreview;
                store.State.HoverPreview = previewToggle.IsChecked;
                try { store.Save(); Shelf.Preview.SetEnabled(store.State.HoverPreview); }
                catch (Exception error) { store.State.HoverPreview = previous; previewToggle.IsChecked = previous; store.Log(error); Notice("预览设置保存失败"); }
            });
            previewToggle.IsCheckable = true;
            previewToggle.IsChecked = store.State.HoverPreview;
            captureMenu = more.AddAction("区域截图", "capture", ShowCapture);
            UpdateCaptureLabel();
            more.AddAction("截图快捷键…", "shortcut", delegate
            {
                if (ShortcutSettings != null) { ShortcutSettings.Activate(); return; }
                ShortcutSettings = new ShortcutWindow(store.State.CaptureModifiers, store.State.CaptureKey, SetCaptureShortcut);
                ShortcutSettings.Closed += delegate { ShortcutSettings = null; }; ShortcutSettings.Show();
            });
            more.Separator();
            more.AddAction("添加图片…", "add", async delegate
            {
                // Import 现在只把「读图解码」阶段的异常归为坏图，保存等阶段的异常会继续抛出；
                // async void 里不能让异常逃到全局处理器被静默吞掉，这里就地记录并提示。
                try
                {
                    var picker = new OpenFileDialog { Title = "添加图片", Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff", Multiselect = true };
                    if (picker.ShowDialog() != true) return;
                    foreach (string file in picker.FileNames)
                        if (!await Captures.Import(file, null, true)) Notice("无法读取图片：" + Path.GetFileName(file));
                }
                catch (Exception error) { store.Log(error); Notice("添加图片未完成：" + error.Message); }
            });
            more.AddAction("打开收集文件夹", "folder", delegate
            {
                try { WindowsShell.OpenInbox(store); }
                catch (Exception error) { store.Log(error); Notice("无法打开收集文件夹：" + error.Message); }
            });
            more.AddAction("全部取下（保留文件）", "clear", delegate { Gallery.Clear(); });
            more.Separator();
            more.AddAction("存储与清理…", "trash", ShowCleanup);
            MenuItem startup = null;
            startup = more.AddAction("开机启动", "startup", delegate
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (startup.IsChecked) key.SetValue("ShotShelf", Quote(Assembly.GetEntryAssembly().Location));
                    else key.DeleteValue("ShotShelf", false);
                }
            });
            startup.IsCheckable = true;
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey)) startup.IsChecked = key != null && key.GetValue("ShotShelf") != null;
            updateMenu = more.AddAction("检查更新…", "save", async delegate { await CheckForUpdates(true); });
            updateMenu.InputGestureText = "v" + AppUpdates.CurrentVersion;
            updateTimer.Tick += async delegate { updateTimer.Interval = TimeSpan.FromHours(12); await CheckForUpdates(false); };
            cleanupTimer.Tick += async delegate { await RunCleanup(); };
            tray.BalloonTipClicked += delegate { ShowUpdate(); };
            TrayMenu.OnAction(TrayMenu.ExitButton, Exit);
            tray.MouseUp += delegate(object sender, Forms.MouseEventArgs args) { if (args.Button == Forms.MouseButtons.Right) ShowTrayMenu(); };
            tray.MouseClick += delegate(object sender, Forms.MouseEventArgs args) { if (args.Button == Forms.MouseButtons.Left) Shelf.Toggle(); };
            tray.Visible = true;
        }

        async void Exit()
        {
            foreach (var editor in Editors.ToArray()) if (!await editor.ConfirmClose()) return;
            Application.Current.Shutdown();
        }

        public async Task Start()
        {
            Shelf.Show();
            Shelf.Reveal(true, false, 4);
            WarmCapture();
            await Captures.Start();
            if (automaticUpdates) updateTimer.Start();
            cleanupTimer.Start();
            await RunCleanup();
        }

        // 启动时以透明方式创建并显示一次截图窗口，避免首次截图时新建全屏
        // 硬件窗口带来的约 130ms UI 阻塞；之后每次截图复用同一个窗口句柄。
        void WarmCapture()
        {
            if (capturePool != null || disposed) return;
            var display = WindowsNative.ScreenAtPointer();
            var blank = BitmapSource.Create(1, 1, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[] { 0, 0, 0, 255 }, 4);
            blank.Freeze();
            capturePool = new CaptureWindow(display, blank);
            capturePool.Warm();
        }

        void UpdateCaptureLabel()
        {
            captureMenu.InputGestureText = events.CaptureShortcutAvailable ? ShortcutWindow.Label(Gallery.Store.State.CaptureModifiers, Gallery.Store.State.CaptureKey) : "快捷键被占用";
        }

        internal bool SetCaptureShortcut(uint modifiers, uint key)
        {
            if (!events.RegisterCapture(modifiers, key)) return false;
            uint previousModifiers = Gallery.Store.State.CaptureModifiers, previousKey = Gallery.Store.State.CaptureKey;
            Gallery.Store.State.CaptureModifiers = modifiers; Gallery.Store.State.CaptureKey = key;
            try { Gallery.Store.Save(); }
            catch (Exception error)
            {
                Gallery.Store.State.CaptureModifiers = previousModifiers; Gallery.Store.State.CaptureKey = previousKey;
                events.RegisterCapture(previousModifiers, previousKey); Gallery.Store.Log(error); Notice("无法保存快捷键，请重试。"); return false;
            }
            UpdateCaptureLabel(); return true;
        }

        internal async void ShowCapture()
        {
            if (disposed || Shelf.Capturing) return;
            Shelf.Capturing = true;
            var display = WindowsNative.ScreenAtPointer();
            bool revealed = Shelf.Revealed;
            try
            {
                TrayMenu.Close(); if (Basket != null) Basket.Close(); if (TextWindow != null) TextWindow.Close();
                if (Appearance != null) Appearance.Close(); if (ShortcutSettings != null) ShortcutSettings.Close();
                // 收起货架后在后台完成抓屏，遮罩就绪前不再固定等待。
                Shelf.HideForCapture();
                if (!await Shelf.WaitHidden()) Shelf.HideImmediately();
                if (disposed) return;
                var shot = await CaptureSource(display);
                if (disposed) return;
                if (capturePool == null || !capturePool.Matches(display))
                {
                    if (capturePool != null) capturePool.Close();
                    capturePool = new CaptureWindow(display);
                }
                capturePool.Prepare(shot.Picture, shot.Windows);
                Capture = capturePool;
                var result = await Capture.PickAsync(); Capture = null;
                if (disposed) return;
                if (result != null) await Captures.AcceptCapture(result);
            }
            catch (Exception error)
            {
                if (!disposed)
                {
                    Gallery.Store.Log(error);
                    Notice("截图未完成，请重试。");
                }
            }
            finally
            {
                if (Capture != null) Capture.Cancel();
                Capture = null;
                Shelf.RestoreVisibility();
                // 截图窗口关闭后恢复截图前的展开状态；初始隐藏则保持隐藏。
                if (!disposed && revealed) Shelf.Reveal(true, false, 2);
                Shelf.Capturing = false;
            }
        }

        async Task CheckForUpdates(bool manual)
        {
            if (disposed || checkingUpdates) return;
            if (manual && availableUpdate != null) { ShowUpdate(); return; }
            checkingUpdates = true; updateMenu.IsEnabled = false; updateMenu.Header = "正在检查更新…";
            try
            {
                availableUpdate = await updates.CheckAsync(updateLifetime.Token);
                if (disposed) return;
                if (availableUpdate == null) { if (manual) Notice("当前已是最新版 " + AppUpdates.CurrentVersion + "。"); }
                else if (manual) ShowUpdate();
                else if (Gallery.Store.State.LastUpdateNotification != availableUpdate.Version)
                {
                    tray.ShowBalloonTip(10000, "图架有新版本 " + availableUpdate.Version, "点击查看更新并下载安装。", Forms.ToolTipIcon.Info);
                    Gallery.Store.State.LastUpdateNotification = availableUpdate.Version; Gallery.Store.Save();
                }
            }
            catch (Exception error)
            {
                if (!disposed && manual) Notice("暂时无法检查更新，请检查网络后重试。" + (error is System.IO.InvalidDataException ? "\n" + error.Message : ""));
            }
            finally
            {
                checkingUpdates = false; updateMenu.IsEnabled = true;
                updateMenu.Header = availableUpdate == null ? "检查更新…" : "更新到 " + availableUpdate.Version + "…";
            }
        }

        void ShowUpdate()
        {
            if (disposed || availableUpdate == null) return;
            if (updateWindow != null) { updateWindow.Activate(); return; }
            updateWindow = new UpdateWindow(availableUpdate, updates, async delegate(string work)
            {
                foreach (var editor in Editors.ToArray()) if (!await editor.ConfirmClose()) return false;
                AppUpdates.Install(work);
                Application.Current.Shutdown();
                return true;
            });
            updateWindow.Closed += delegate { updateWindow = null; };
            updateWindow.Show();
        }

        void EnableClipboard()
        {
            Captures.CollectClipboard = true;
            collect.IsChecked = true;
        }

        void SyncAutoHang() { autoHang.IsChecked = Captures.AutoHang; }

        void ShowCleanup()
        {
            if (cleanupWindow != null) { cleanupWindow.Activate(); return; }
            cleanupWindow = new CleanupWindow(Gallery.Store, CleanupUsage, RunCleanup);
            cleanupWindow.Owner = Shelf;
            cleanupWindow.Closed += delegate { cleanupWindow = null; };
            cleanupWindow.Show();
        }

        long CleanupUsage() { return CaptureCleanup.DirectoryBytes(Gallery.Store.Inbox); }

        internal async Task<CleanupResult> RunCleanup()
        {
            if (disposed) return new CleanupResult { Closed = true };
            if (cleaning) return new CleanupResult { Busy = true };
            var state = Gallery.Store.State;
            if (!state.AutoCleanEnabled)
            {
                long remaining = await Task.Run(() => CleanupUsage());
                return new CleanupResult { Skipped = true, RemainingBytes = remaining, Closed = disposed };
            }
            cleaning = true;
            CleanupResult failedResult = null;
            try
            {
                var protectedFiles = new List<string>();
                // 整个图片篮子都受保护，而不只是当前选中或预览的图片。
                foreach (var item in Gallery.Collected) protectedFiles.Add(item.Path);
                foreach (var item in Gallery.Items) protectedFiles.Add(item.Path);
                foreach (var pin in Shelf.PinWindows) protectedFiles.Add(pin.Item.Path);
                foreach (var editor in Editors) if (!string.IsNullOrEmpty(editor.ImagePath)) protectedFiles.Add(editor.ImagePath);
                if (Basket != null) protectedFiles.AddRange(Basket.InUsePaths);
                var options = new CleanupOptions
                {
                    Enabled = true, Days = state.AutoCleanDays, ThresholdMb = state.AutoCleanThresholdMb,
                    NowUtc = DateTime.UtcNow, ProtectedFiles = protectedFiles
                };
                string inbox = Gallery.Store.Inbox;
                CleanupResult result = await Task.Run(() => CaptureCleanup.Run(inbox, options));
                if (disposed) return new CleanupResult { Closed = true, RemainingBytes = result.RemainingBytes };
                state.LastCleanupUtc = DateTime.UtcNow;
                if (result.Deleted > 0) { Gallery.Prune(); Shelf.Update(); }
                bool notify = !result.ReachedThreshold
                    && (state.LastCleanupNoticeUtc == default(DateTime) || (DateTime.UtcNow - state.LastCleanupNoticeUtc).TotalDays >= 1);
                if (notify) state.LastCleanupNoticeUtc = DateTime.UtcNow;
                try { Gallery.Store.Save(); }
                catch (Exception error) { Gallery.Store.Log(error); }
                if (notify)
                    Notice("截图占用仍高于 " + state.AutoCleanThresholdMb + " MB，剩余 " + CleanupRules.FormatBytes(result.RemainingBytes)
                        + "；正在使用的图片已保留。"
                        + (result.RecycledBytes > 0 ? "另有 " + CleanupRules.FormatBytes(result.RecycledBytes) + " 已移到回收站，清空回收站后才会释放磁盘空间。" : ""));
                return result;
            }
            catch (Exception error)
            {
                if (!disposed) Gallery.Store.Log(error);
                // 旧版 C# 编译器不允许在 catch 中 await；退出异常处理后再统计占用。
                failedResult = new CleanupResult { Failed = true, Closed = disposed };
            }
            finally { cleaning = false; }
            try { failedResult.RemainingBytes = await Task.Run(() => CleanupUsage()); }
            catch (Exception scanError) { if (!disposed) Gallery.Store.Log(scanError); }
            return failedResult;
        }

        void SyncScreens()
        {
            TrayMenu.SetScreens(WindowsNative.Screens, Gallery.Store.State.DisplayDevice, SelectScreen);
        }

        void SelectScreen(string device)
        {
            TrayMenu.Close();
            try { Shelf.SetDisplay(device); }
            catch (Exception error) { Gallery.Store.Log(error); Notice("无法保存屏幕设置：" + error.Message); }
            SyncScreens();
        }

        async void CollectClipboardText()
        {
            uint sequence = WindowsNative.GetClipboardSequenceNumber();
            if (disposed || !Texts.CollectClipboard || sequence == textClipboardSequence) return;
            textClipboardSequence = sequence;
            int version = textClipboardVersion;
            try
            {
                string content = await WindowsClipboard.ReadText(sequence);
                if (disposed || !Texts.CollectClipboard || version != textClipboardVersion || sequence != WindowsNative.GetClipboardSequenceNumber()) return;
                Texts.Add(content);
            }
            catch (Exception error) { if (!disposed) Gallery.Store.Log(error); }
        }

        internal void ShowBasket()
        {
            if (Basket != null) { Basket.Activate(); return; }
            Gallery.Prune();
            Basket = new BasketWindow(Gallery, delegate(bool value) { Captures.AutoHang = value; }, Captures.Hang, Act);
            Basket.Owner = Shelf;
            Shelf.ChoosingBasket = true;
            Shelf.Reveal(true, false, 0);
            Basket.Closed += delegate { Basket = null; Shelf.ChoosingBasket = false; };
            Basket.Show();
        }

        internal void ShowTexts()
        {
            if (TextWindow != null) { TextWindow.Close(); return; }
            Shelf.Reveal(true, false, 0);
            Shelf.ChoosingTexts = true;
            TextWindow = new TextWindow(Texts, Shelf);
            TextWindow.Closed += delegate { TextWindow = null; Shelf.ChoosingTexts = false; };
            TextWindow.Show();
        }

        void ShowAppearance()
        {
            if (Appearance != null) { Appearance.Activate(); return; }
            Appearance = new AppearanceWindow(Shelf.Appearance, Gallery, delegate(LineTheme theme)
            {
                Gallery.Store.State.Theme = theme.Id;
                Gallery.Store.Save();
                Shelf.ApplyTheme(theme);
                Shelf.Reveal(true, false, 3);
            });
            Appearance.Owner = Shelf;
            Shelf.ChoosingAppearance = true;
            Shelf.Reveal(true, false, 0);
            Appearance.Closed += delegate { Appearance = null; Shelf.ChoosingAppearance = false; };
            Appearance.Show();
        }

        internal void ShowTrayMenu()
        {
            WindowsNative.SetForegroundWindow(Shelf.Handle);
            var cursor = WindowsNative.Cursor();
            var point = Shelf.PointFromScreen(new Point(cursor.X, cursor.Y));
            TrayMenu.PlacementTarget = Shelf;
            TrayMenu.Placement = PlacementMode.RelativePoint;
            TrayMenu.HorizontalOffset = point.X - 16;
            TrayMenu.VerticalOffset = point.Y - 16;
            TrayMenu.IsOpen = true;
        }

        void Notice(string message)
        {
            if (notice != null) notice.Close();
            notice = new LightNotice(message);
            var current = notice;
            current.Closed += delegate { if (notice == current) notice = null; };
            notice.Show();
        }

        static string Quote(string path) { return "\"" + path + "\""; }

        public async void Act(ShotAction action, CaptureItem item)
        {
            try
            {
                if (!File.Exists(item.Path)) { Gallery.Prune(); return; }
                switch (action)
                {
                    case ShotAction.RemoveLeft:
                    case ShotAction.RemoveRight:
                    case ShotAction.RemoveOthers:
                    case ShotAction.RemoveAll:
                        var hanging = Shelf.HangingItems();
                        int index = Array.IndexOf(hanging, item);
                        if (index < 0) break;
                        var targets = hanging.Where((image, position) => action == ShotAction.RemoveAll
                            || action == ShotAction.RemoveLeft && position < index
                            || action == ShotAction.RemoveRight && position > index
                            || action == ShotAction.RemoveOthers && position != index).ToArray();
                        Gallery.RemoveMany(targets);
                        break;
                    case ShotAction.Copy:
                        await WindowsClipboard.Write(ShotClipboard.Build(new[] { item.Path }, true));
                        Shelf.ShowCopied(item.Path);
                        break;
                    case ShotAction.Open:
                        Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
                        Shelf.FollowImageViewer(item.Path);
                        break;
                    case ShotAction.Edit:
                        var existing = Editors.Find(editor => FileRules.SameFile(editor.ImagePath, item.Path));
                        if (existing != null)
                        {
                            existing.Present();
                            break;
                        }
                        if (!FileRules.IsInside(item.Path, Gallery.Store.Inbox))
                        {
                            string copy = await Task.Run(() => Captures.CopyToInbox(item.Path));
                            try
                            {
                                var replacement = Gallery.Replace(item, copy);
                                if (replacement == null) { File.Delete(copy); break; }
                                item = replacement;
                            }
                            catch { File.Delete(copy); throw; }
                        }
                        var window = new ImageEditorWindow(item.Path, Gallery.Store, RefreshEditedImage, Captures.IgnoreCurrentClipboard);
                        Editors.Add(window);
                        window.Closed += delegate
                        {
                            Editors.Remove(window);
                            if (!window.ReturnBounds.IsEmpty) Shelf.ShowEditedImage(window.ImagePath, window.ReturnBounds, window.ReturnPicture);
                        };
                        Shelf.Reveal(false, false, 0);
                        window.Present();
                        break;
                    case ShotAction.Save:
                        var dialog = new SaveFileDialog { Title = "保存副本", FileName = Path.GetFileName(item.Path), Filter = "图片|*" + Path.GetExtension(item.Path), OverwritePrompt = true };
                        if (dialog.ShowDialog() == true && !FileRules.SameFile(item.Path, dialog.FileName)) File.Copy(item.Path, dialog.FileName, true);
                        break;
                    case ShotAction.Locate:
                        Process.Start("explorer.exe", "/select," + Quote(item.Path));
                        break;
                    case ShotAction.Remove:
                        Shelf.ShowCollect(item);
                        Gallery.Remove(item);
                        break;
                    case ShotAction.Trash:
                        if (FileRules.IsInside(item.Path, Gallery.Store.Inbox))
                        {
                            FileSystem.DeleteFile(item.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                            Shelf.ShowDiscard(item);
                            Gallery.Prune();
                        }
                        else { Shelf.ShowDiscard(item); Gallery.Forget(item); }
                        break;
                }
            }
            catch (Exception error) { Gallery.Store.Log(error); Notice("操作未完成：" + error.Message); }
        }

        public void Dispose()
        {
            disposed = true; updateTimer.Stop(); cleanupTimer.Stop(); updateLifetime.Cancel();
            if (capturePool != null) { capturePool.Close(); capturePool = null; }
            Capture = null;
            if (ShortcutSettings != null) ShortcutSettings.Close();
            if (updateWindow != null) updateWindow.Close();
            updates.Dispose();
            if (Basket != null) Basket.Close();
            if (TextWindow != null) TextWindow.Close();
            if (Appearance != null) Appearance.Close();
            if (cleanupWindow != null) cleanupWindow.Close();
            if (notice != null) notice.Close();
            foreach (var editor in Editors.ToArray()) editor.CloseWithoutPrompt();
            TrayMenu.Close();
            Gallery.Changed -= SyncAutoHang;
            Texts.Changed -= Shelf.UpdateTexts;
            Captures.Dispose();
            events.Dispose();
            tray.Visible = false;
            var icon = tray.Icon;
            tray.Dispose();
            icon.Dispose();
            Shelf.Close();
            // MenuGuard 持有的是实例方法委托，静态字段本身就是 GC root：
            // 不解除会让整棵对象图（Shelf/Gallery/Captures/托盘图标）无法回收，
            // 更糟的是启动失败路径上排队的菜单 Click 会在已销毁的控制器上调 Notice，弹出孤儿提示窗口。
            // 纯赋值，重复调用安全。
            MenuGuard.Store = null;
            MenuGuard.Notify = null;
        }

        async Task RefreshEditedImage(string path)
        {
            ImageContent image = await Task.Run(() => ImageContent.Read(path));
            var item = Gallery.Items.Find(candidate => FileRules.SameFile(candidate.Path, path));
            if (item == null) Gallery.Add(path, image);
            else
            {
                item.Image = image;
                item.Written = File.GetLastWriteTimeUtc(path);
                Gallery.Notify();
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        public static void Main(string[] arguments)
        {
            if (Array.IndexOf(arguments, "--quit") >= 0) { WindowsNative.RequestExit(); return; }
            bool first;
            using (var instance = new Mutex(true, WindowsNative.InstanceMutex, out first))
            {
                if (!first) { WindowsNative.ShowExisting(); return; }
                var store = new StateStore(StateStore.DefaultRoot);
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                LightTheme.Install(app);
                DesktopController controller = null;
                app.DispatcherUnhandledException += delegate(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs args) { store.Log(args.Exception); args.Handled = true; };
                app.Startup += async delegate
                {
                    try
                    {
                        controller = new DesktopController(store, WindowsNative.ScreenshotFolder());
                        await controller.Start();
                    }
                    catch (Exception error)
                    {
                        StartupFailure.Report(store, error);
                        StartupFailure.Dispose(store, controller); controller = null;
                        StartupFailure.Notify(delegate { app.Shutdown(1); });
                    }
                };
                app.Exit += delegate { if (controller != null) controller.Dispose(); };
                app.Run();
            }
        }
    }
}
