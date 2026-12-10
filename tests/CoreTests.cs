using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenLine.Tests
{
    internal static class CoreTests
    {
        static int passed, failed;
        static string root;

        [STAThread]
        public static void Main()
        {
            Console.OutputEncoding = Encoding.UTF8;
            root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-data", "core-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Run("导出：文件夹模式保留中文名、重名递增且不覆盖", delegate
            {
                string one = Path.Combine(root, "export-one"), two = Path.Combine(root, "export-two");
                string destination = Path.Combine(root, "export-folder-out");
                Directory.CreateDirectory(destination);
                string first = WriteExport(one, "截图 甲.png", 1), second = WriteExport(two, "截图 甲.png", 2);
                var result = ExportService.Run(new ExportRequest { Scope = ExportScope.All, Format = ExportFormat.Folder, Destination = destination, Files = new[] { first, second } }, null);
                Check(result.Error == null && result.Succeeded == 2 && result.Failures.Count == 0 && Directory.Exists(result.Output));
                string plain = Path.Combine(result.Output, "截图 甲.png"), numbered = Path.Combine(result.Output, "截图 甲 (2).png");
                Check(File.Exists(plain) && File.Exists(numbered));
                Check(File.ReadAllBytes(plain).SequenceEqual(File.ReadAllBytes(first)));
                Check(File.ReadAllBytes(numbered).SequenceEqual(File.ReadAllBytes(second)));
                var again = ExportService.Run(new ExportRequest { Scope = ExportScope.Selected, Format = ExportFormat.Folder, Destination = destination, Files = new[] { first } }, null);
                Check(again.Error == null && again.Output != result.Output && File.Exists(Path.Combine(again.Output, "截图 甲.png")));
            });
            Run("导出：ZIP 与文件夹内容一致且无临时残留", delegate
            {
                string source = Path.Combine(root, "export-zip-source"), folderTarget = Path.Combine(root, "export-zip-folder"), zipTarget = Path.Combine(root, "export-zip-target");
                Directory.CreateDirectory(folderTarget); Directory.CreateDirectory(zipTarget);
                string a = WriteExport(source, "图 一.png", 3), b = WriteExport(source, "图 二.png", 4), c = WriteExport(source, "图 三.png", 5);
                var folder = ExportService.Run(new ExportRequest { Scope = ExportScope.All, Format = ExportFormat.Folder, Destination = folderTarget, Files = new[] { a, b, c } }, null);
                var zip = ExportService.Run(new ExportRequest { Scope = ExportScope.All, Format = ExportFormat.Zip, Destination = zipTarget, Files = new[] { a, b, c } }, null);
                Check(folder.Error == null && folder.Succeeded == 3);
                Check(zip.Error == null && zip.Succeeded == 3 && zip.Output.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
                Check(Directory.GetFiles(zipTarget, "*.tmp").Length == 0);
                var names = new List<string>();
                using (var archive = ZipFile.OpenRead(zip.Output))
                {
                    Check(archive.Entries.Count == 3);
                    foreach (var entry in archive.Entries)
                    {
                        names.Add(entry.FullName);
                        using (var stream = entry.Open())
                        using (var memory = new MemoryStream())
                        {
                            stream.CopyTo(memory);
                            Check(memory.ToArray().SequenceEqual(File.ReadAllBytes(Path.Combine(folder.Output, entry.FullName))));
                        }
                    }
                }
                Check(names.Contains("图 一.png") && names.Contains("图 二.png") && names.Contains("图 三.png"));
            });
            Run("导出：丢失文件记入失败项，其余继续导出", delegate
            {
                string source = Path.Combine(root, "export-missing-source"), target = Path.Combine(root, "export-missing-out");
                Directory.CreateDirectory(target);
                string valid = WriteExport(source, "有效.png", 6);
                string missing = Path.Combine(source, "已被清理.png");
                var folder = ExportService.Run(new ExportRequest { Scope = ExportScope.All, Format = ExportFormat.Folder, Destination = target, Files = new[] { valid, missing } }, null);
                Check(folder.Error == null && folder.Succeeded == 1 && folder.Total == 2 && folder.Failures.Count == 1 && folder.Failures[0] == "已被清理.png");
                Check(folder.FailurePaths.Count == 1 && folder.FailurePaths[0] == missing, "文件夹导出记录失败文件的原路径");
                var zip = ExportService.Run(new ExportRequest { Scope = ExportScope.All, Format = ExportFormat.Zip, Destination = target, Files = new[] { valid, missing } }, null);
                Check(zip.Error == null && zip.Succeeded == 1 && zip.Failures.Count == 1 && zip.FailurePaths.Count == 1 && zip.FailurePaths[0] == missing, "ZIP 导出记录失败文件的原路径");
                Check(Directory.GetFiles(target, "*.tmp").Length == 0);
            });
            Run("导出：没有图片或全部丢失时给出明确错误并清理残留", delegate
            {
                string source = Path.Combine(root, "export-empty-source"), target = Path.Combine(root, "export-empty-out");
                Directory.CreateDirectory(source); Directory.CreateDirectory(target);
                var zero = ExportService.Run(new ExportRequest { Scope = ExportScope.Selected, Format = ExportFormat.Folder, Destination = target, Files = new string[0] }, null);
                Check(zero.Error != null && zero.Total == 0);
                string missing = Path.Combine(source, "不存在.png");
                var folder = ExportService.Run(new ExportRequest { Scope = ExportScope.All, Format = ExportFormat.Folder, Destination = target, Files = new[] { missing } }, null);
                Check(folder.Error != null && folder.Succeeded == 0 && folder.Output == null && Directory.GetFileSystemEntries(target).Length == 0);
                var zip = ExportService.Run(new ExportRequest { Scope = ExportScope.All, Format = ExportFormat.Zip, Destination = target, Files = new[] { missing } }, null);
                Check(zip.Error != null && Directory.GetFiles(target).Length == 0);
            });
            Run("导出：锁定文件不会在 ZIP 中留下空条目", delegate
            {
                string source = Path.Combine(root, "export-locked-source"), target = Path.Combine(root, "export-locked-out");
                Directory.CreateDirectory(target);
                int stagedBefore = Directory.GetFiles(Path.GetTempPath(), "ShotShelf-export-*.tmp").Length;
                string valid = WriteExport(source, "正常.png", 9);
                string locked = WriteExport(source, "锁定.png", 10);
                using (var stream = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var zip = ExportService.Run(new ExportRequest { Scope = ExportScope.All, Format = ExportFormat.Zip, Destination = target, Files = new[] { valid, locked } }, null);
                    Check(zip.Error == null && zip.Succeeded == 1 && zip.Failures.Count == 1 && zip.Failures[0] == "锁定.png");
                    Check(zip.FailurePaths.Count == 1 && zip.FailurePaths[0] == locked, "锁定文件失败项保留原路径供重试");
                    using (var archive = ZipFile.OpenRead(zip.Output))
                    {
                        Check(archive.Entries.Count == 1 && archive.Entries[0].FullName == "正常.png");
                        using (var entry = archive.Entries[0].Open())
                        using (var memory = new MemoryStream())
                        {
                            entry.CopyTo(memory);
                            Check(memory.Length > 0);
                        }
                    }
                }
                Check(Directory.GetFiles(target, "*.tmp").Length == 0);
                Check(Directory.GetFiles(Path.GetTempPath(), "ShotShelf-export-*.tmp").Length == stagedBefore);
            });
            Run("导出：只清理超过一天的 ZIP 临时文件", delegate
            {
                string source = Path.Combine(root, "export-temp-source"), target = Path.Combine(root, "export-temp-out");
                Directory.CreateDirectory(source); Directory.CreateDirectory(target);
                string stale = Path.Combine(target, "ShotShelf-导出-20260101-000000.zip.tmp");
                string recent = Path.Combine(target, "ShotShelf-导出-20260102-000000.zip.tmp");
                File.WriteAllText(stale, "旧临时文件"); File.WriteAllText(recent, "新临时文件");
                File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-25));
                File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddHours(-1));
                string valid = WriteExport(source, "临时清理.png", 12);
                var result = ExportService.Run(new ExportRequest { Scope = ExportScope.All, Format = ExportFormat.Folder, Destination = target, Files = new[] { valid } }, null);
                Check(result.Error == null && result.Succeeded == 1);
                Check(!File.Exists(stale), "超过 24 小时的导出临时文件被删除");
                Check(File.Exists(recent), "未过期的导出临时文件保留");
            });
            Run("自动清理：超过保留天数的最旧截图先删除，三天边界一致", delegate
            {
                string inbox = Path.Combine(root, "cleanup-age", "Captures");
                DateTime now = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
                string expired = CleanupFile(inbox, "旧.png", 100, now.AddDays(-3).AddSeconds(-1));
                string boundary = CleanupFile(inbox, "刚好三天.png", 200, now.AddDays(-3));
                string recent = CleanupFile(inbox, "新.png", 300, now.AddSeconds(-1));
                var result = CaptureCleanup.Run(inbox, new CleanupOptions { Days = 3, ThresholdMb = 500, NowUtc = now });
                Check(!File.Exists(expired) && !File.Exists(boundary) && File.Exists(recent));
                Check(result.Deleted == 2 && result.FreedBytes == 300 && result.RemainingBytes == 300 && result.ReachedThreshold);
            });
            Run("自动清理：超出阈值时按最旧优先删除，保留较新文件", delegate
            {
                string inbox = Path.Combine(root, "cleanup-threshold", "Captures");
                DateTime now = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
                string a = CleanupFile(inbox, "a.png", 400 * 1024, now.AddDays(-5));
                string b = CleanupFile(inbox, "b.png", 400 * 1024, now.AddDays(-4));
                string c = CleanupFile(inbox, "c.png", 400 * 1024, now.AddDays(-3).AddMinutes(-1));
                string d = CleanupFile(inbox, "d.png", 400 * 1024, now.AddDays(-2));
                var result = CaptureCleanup.Run(inbox, new CleanupOptions { Days = 30, ThresholdMb = 1, NowUtc = now });
                Check(!File.Exists(a) && !File.Exists(b) && File.Exists(c) && File.Exists(d));
                Check(result.Deleted == 2 && result.RemainingBytes == 800 * 1024 && result.ReachedThreshold);
            });
            Run("自动清理：当前篮子与桌面挂图受保护，无法达标时保留占用", delegate
            {
                string inbox = Path.Combine(root, "cleanup-protected", "Captures");
                DateTime now = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
                string a = CleanupFile(inbox, "篮子.png", 700 * 1024, now.AddDays(-10));
                string b = CleanupFile(inbox, "桌面.png", 700 * 1024, now.AddDays(-9));
                var result = CaptureCleanup.Run(inbox, new CleanupOptions { Days = 3, ThresholdMb = 1, NowUtc = now, ProtectedFiles = new[] { a, b } });
                Check(File.Exists(a) && File.Exists(b));
                Check(result.Deleted == 0 && result.ProtectedSkipped == 2 && result.RemainingBytes == 1400 * 1024 && !result.ReachedThreshold);
            });
            Run("自动清理：锁定文件记录失败后继续删除其他文件", delegate
            {
                string inbox = Path.Combine(root, "cleanup-locked", "Captures");
                DateTime now = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
                string locked = CleanupFile(inbox, "使用中.png", 500, now.AddDays(-4));
                string free = CleanupFile(inbox, "可删除.png", 300, now.AddDays(-4).AddMinutes(1));
                using (var stream = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var result = CaptureCleanup.Run(inbox, new CleanupOptions { Days = 3, ThresholdMb = 500, NowUtc = now });
                    Check(File.Exists(locked) && !File.Exists(free));
                    Check(result.Deleted == 1 && result.Failures.Count == 1 && result.RemainingBytes == 500);
                }
            });
            Run("自动清理：关闭后不删除，重复触发不会二次删除", delegate
            {
                string inbox = Path.Combine(root, "cleanup-repeat", "Captures");
                DateTime now = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
                string old = CleanupFile(inbox, "旧.png", 400, now.AddDays(-8));
                var disabled = CaptureCleanup.Run(inbox, new CleanupOptions { Enabled = false, Days = 3, ThresholdMb = 500, NowUtc = now });
                Check(disabled.Skipped && disabled.Deleted == 0 && File.Exists(old));
                var first = CaptureCleanup.Run(inbox, new CleanupOptions { Days = 3, ThresholdMb = 500, NowUtc = now });
                var second = CaptureCleanup.Run(inbox, new CleanupOptions { Days = 3, ThresholdMb = 500, NowUtc = now });
                Check(first.Deleted == 1 && second.Deleted == 0 && second.RemainingBytes == 0 && second.ReachedThreshold);
            });
            Run("自动清理：只处理收集目录，外部原图保持原样", delegate
            {
                string rootFolder = Path.Combine(root, "cleanup-scope");
                string inbox = Path.Combine(rootFolder, "Captures"), outside = Path.Combine(rootFolder, "outside");
                DateTime now = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
                string original = CleanupFile(outside, "原图.png", 700, now.AddDays(-30));
                string copy = CleanupFile(inbox, "副图.png", 700, now.AddDays(-30));
                var result = CaptureCleanup.Run(inbox, new CleanupOptions { Days = 3, ThresholdMb = 500, NowUtc = now });
                Check(!File.Exists(copy) && File.Exists(original) && result.Deleted == 1);
            });
            Run("自动清理：不跟随收集目录中的目录联接", delegate
            {
                string rootFolder = Path.Combine(root, "cleanup-link");
                string inbox = Path.Combine(rootFolder, "Captures"), outside = Path.Combine(rootFolder, "outside");
                Directory.CreateDirectory(inbox); Directory.CreateDirectory(outside);
                DateTime now = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
                string target = CleanupFile(outside, "外部旧图.png", 900, now.AddDays(-30));
                string link = Path.Combine(inbox, "junction");
                bool linked = false;
                try
                {
                    var start = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + outside + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                    using (var process = Process.Start(start)) { process.WaitForExit(); linked = process.ExitCode == 0 && Directory.Exists(link); }
                }
                catch (Exception) { }
                if (!linked) return;
                try
                {
                    var result = CaptureCleanup.Run(inbox, new CleanupOptions { Days = 3, ThresholdMb = 1, NowUtc = now });
                    Check(result.Deleted == 0 && File.Exists(target));
                }
                finally { Directory.Delete(link); }
            });
            Run("自动清理：旧版设置按开启、三天、500 MB 兼容", delegate
            {
                string profile = Path.Combine(root, "cleanup-settings");
                Directory.CreateDirectory(profile);
                File.WriteAllText(Path.Combine(profile, "state.json"), "{\"Theme\":\"linen\"}");
                var store = new StateStore(profile);
                Check(store.State.AutoCleanEnabled && store.State.AutoCleanDays == 3 && store.State.AutoCleanThresholdMb == 500);
                store.State.AutoCleanEnabled = false; store.State.AutoCleanDays = 7; store.State.AutoCleanThresholdMb = 1200;
                store.Save();
                var restored = new StateStore(profile);
                Check(!restored.State.AutoCleanEnabled && restored.State.AutoCleanDays == 7 && restored.State.AutoCleanThresholdMb == 1200);
            });
            Run("自动清理：结果文字包含回收站说明、移除数量与未达标提示", delegate
            {
                var result = new CleanupResult { Deleted = 2, FreedBytes = 3 * 1024 * 1024, RemainingBytes = 7 * 1024 * 1024, ReachedThreshold = false, ProtectedSkipped = 1 };
                string text = CleanupRules.Describe(result, 5);
                Check(text.Contains("已将 2 个文件") && text.Contains("移到回收站") && text.Contains("清空回收站后才会释放磁盘空间") && text.Contains("3 MB") && text.Contains("当前占用 7 MB") && text.Contains("仍高于 5 MB 阈值"));
                string failedText = CleanupRules.Describe(new CleanupResult { Failed = true, RemainingBytes = 2 * 1024 * 1024 }, 5);
                Check(failedText.Contains("清理检查未完成") && failedText.Contains("当前占用 2 MB"));
                string busyText = CleanupRules.Describe(new CleanupResult { Busy = true }, 5);
                string closedText = CleanupRules.Describe(new CleanupResult { Closed = true }, 5);
                Check(busyText.Contains("已有清理任务正在运行") && closedText.Contains("程序正在退出") && busyText != closedText,
                    "清理忙碌与程序退出使用不同提示");
            });
            Run("启动失败会写入 error.log 并给出可理解的提示", delegate
            {
                string profile = Path.Combine(root, "startup-failure");
                var store = new StateStore(profile);
                StartupFailure.Report(store, new InvalidOperationException("初始化步骤失败"));
                string log = File.ReadAllText(Path.Combine(profile, "error.log"));
                Check(log.Contains("初始化步骤失败") && StartupFailure.Message.Contains("初始化失败") && StartupFailure.Title.Contains("ShotShelf"));
            });
            Run("弹簧在不同帧率下有一致轨迹", delegate
            {
                var slow = new SpringMotion(0.55, 0.78, 0) { Target = 172 };
                var fast = new SpringMotion(0.55, 0.78, 0) { Target = 172 };
                for (int i = 0; i < 12; i++) slow.Step(1.0 / 30);
                for (int i = 0; i < 58; i++) fast.Step(0.4 / 58);
                Check(Math.Abs(slow.Position - fast.Position) < 0.000001 && Math.Abs(slow.Velocity - fast.Velocity) < 0.000001);
            });
            Run("动画改向时保留当前位置与速度", delegate
            {
                var motion = new SpringMotion(0.42, 0.82, -240) { Target = 0 };
                motion.Step(0.08);
                double position = motion.Position, velocity = motion.Velocity;
                motion.Target = -240;
                Check(motion.Position == position && motion.Velocity == velocity);
                motion.Step(0.001);
                Check(Math.Abs(motion.Position - position) < 3);
                motion.Step(3);
                Check(motion.Position == -240 && motion.Velocity == 0);
            });
            Run("管理目录包含其子目录", delegate { Check(FileRules.IsInside(Path.Combine(root, "captures", "a.png"), root)); });
            Run("同名前缀目录不属于管理目录", delegate { Check(!FileRules.IsInside(root + "-other\\a.png", root)); });
            Run("父目录跳转不能绕过目录边界", delegate { Check(!FileRules.IsInside(Path.Combine(root, "..", "outside.png"), root)); });
            Run("图片扩展名不区分大小写", delegate { Check(FileRules.IsImage("截图.PNG") && !FileRules.IsImage("截图.txt")); });
            Run("纯图片剪贴板可收集", delegate { Check(ClipboardRules.IsPlainImage(new[] { "Bitmap", "PNG", "DeviceIndependentBitmap" })); });
            Run("MIME PNG 剪贴板可收集", delegate { Check(ClipboardRules.IsPlainImage(new[] { "image/png" })); });
            Run("仅原生 DIB 位图的剪贴板可收集", delegate { Check(ClipboardRules.IsPlainImage(new[] { "DeviceIndependentBitmap" })); });
            Run("微信 Alt+A 的实际格式组合可收集", delegate
            {
                Check(ClipboardRules.IsPlainImage(new[] {
                    "DeviceIndependentBitmap", "application/x-capturer-status", "WeChatScreenshotFormat",
                    "image/png", "image/bmp", "image/jpeg", "image/jpg", "image/pbm", "image/pgm",
                    "image/ppm", "image/webp", "image/xbm", "image/xpm"
                }));
            });
            Run("文档与网页复制不误收集", delegate
            {
                foreach (string type in new[] { "HTML Format", "UnicodeText", "Text", "FileDrop", "Rich Text Format", "System.String" })
                    Check(!ClipboardRules.IsPlainImage(new[] { "Bitmap", type }));
            });
            Run("文字剪贴板不收集", delegate { Check(!ClipboardRules.IsPlainImage(new[] { "UnicodeText" })); });
            Run("同尺寸不同图片有不同指纹", delegate { Check(ImageContent.HashPixels(Picture(20)) != ImageContent.HashPixels(Picture(80))); });
            Run("同图片重新编码后指纹不变", delegate
            {
                var image = Picture(30);
                Check(ImageContent.HashPixels(image) == ImageContent.Decode(ImageContent.EncodeClipboard(image)).Fingerprint);
            });
            Run("图片编码保留局部透明像素", delegate
            {
                byte[] pixels = { 20, 40, 60, 0, 30, 50, 70, 128, 40, 60, 80, 255, 50, 70, 90, 255 };
                var image = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, pixels, 8);
                Check(ImageContent.HashPixels(image) == ImageContent.Decode(ImageContent.EncodeClipboard(image)).Fingerprint);
            });
            Run("全零透明通道的 Windows 位图仍按不透明图片保存", delegate
            {
                byte[] pixels = { 20, 40, 60, 0, 30, 50, 70, 0 };
                var image = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 8);
                byte[] encoded = ImageContent.EncodeClipboard(image);
                using (var stream = new MemoryStream(encoded))
                {
                    var decoded = new FormatConvertedBitmap(BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0], PixelFormats.Bgra32, null, 0);
                    var actual = new byte[8]; decoded.CopyPixels(actual, 8, 0);
                    Check(actual[0] == 20 && actual[3] == 255 && actual[4] == 30 && actual[7] == 255);
                }
            });
            Run("同一次截图的两个来源只收一次", delegate
            {
                var ledger = new CaptureReceipts();
                DateTime now = DateTime.UtcNow;
                Check(ledger.Accept("a", CaptureSource.Folder, now));
                Check(!ledger.Accept("a", CaptureSource.Clipboard, now.AddMilliseconds(100)));
            });
            Run("连续相同截图不会被尺寸或内容误过滤", delegate
            {
                var ledger = new CaptureReceipts();
                DateTime now = DateTime.UtcNow;
                Check(ledger.Accept("a", CaptureSource.Clipboard, now));
                Check(ledger.Accept("a", CaptureSource.Clipboard, now.AddMilliseconds(100)));
                Check(!ledger.Accept("a", CaptureSource.Folder, now.AddMilliseconds(200)));
                Check(!ledger.Accept("a", CaptureSource.Folder, now.AddMilliseconds(300)));
            });
            Run("不同内容跨来源都能收集", delegate
            {
                var ledger = new CaptureReceipts();
                Check(ledger.Accept("a", CaptureSource.Folder, DateTime.UtcNow));
                Check(ledger.Accept("b", CaptureSource.Clipboard, DateTime.UtcNow));
            });
            Run("去重记录过期后可重新收集", delegate
            {
                var ledger = new CaptureReceipts();
                DateTime now = DateTime.UtcNow;
                Check(ledger.Accept("a", CaptureSource.Folder, now));
                Check(ledger.Accept("a", CaptureSource.Clipboard, now.AddSeconds(6)));
            });
            Run("损坏图片会被拒绝", delegate
            {
                bool rejected = false;
                try { ImageContent.Decode(new byte[] { 1, 2, 3, 4 }); }
                catch (NotSupportedException) { rejected = true; }
                catch (IOException) { rejected = true; }
                Check(rejected);
            });
            Run("读取缩略图后文件仍可移动", delegate
            {
                string file = WritePicture("可移动.png", 50);
                var image = ImageContent.Read(file);
                File.Move(file, Path.Combine(root, "移动后.png"));
                Check(image.Thumbnail.PixelWidth > 0);
            });
            Run("取下外部图片不会删除原文件", delegate
            {
                var store = new StateStore(Path.Combine(root, "detach-profile"));
                var gallery = new Gallery(store);
                string file = WritePicture("外部图片.png", 70);
                gallery.Add(file, ImageContent.Read(file));
                gallery.Remove(gallery.Items[0]);
                Check(File.Exists(file) && gallery.Items.Count == 0);
            });
            Run("相同文件不会重复挂上", delegate
            {
                var gallery = new Gallery(new StateStore(Path.Combine(root, "duplicate-profile")));
                string file = WritePicture("同一文件.png", 90);
                var image = ImageContent.Read(file);
                gallery.Add(file, image);
                gallery.Add(file, image);
                Check(gallery.Items.Count == 1);
            });
            Run("只收集的图片不会挂上，取下后仍在图片篓", delegate
            {
                var store = new StateStore(Path.Combine(root, "basket-profile"));
                var gallery = new Gallery(store);
                string file = WritePicture("待挂.png", 100);
                var item = gallery.Collect(file, ImageContent.Read(file));
                Check(gallery.Items.Count == 0 && gallery.Collected.Single() == item);
                gallery.Add(file, item.Image);
                Check(gallery.Items.Single() == item && gallery.Collected.Count == 1);
                gallery.Remove(item);
                Check(gallery.Items.Count == 0 && gallery.Collected.Single() == item && File.Exists(file));
                var restored = new StateStore(store.Root);
                Check(restored.State.Images.Count == 0 && restored.State.Collection.Single() == file);
            });
            Run("绳子达到上限后仍保留所有收集记录", delegate
            {
                var gallery = new Gallery(new StateStore(Path.Combine(root, "basket-limit-profile")));
                for (int i = 0; i < 52; i++)
                {
                    string file = WritePicture("收集_" + i + ".png", (byte)i);
                    gallery.Add(file, ImageContent.Read(file));
                }
                Check(gallery.Items.Count == 50 && gallery.Collected.Count == 52);
                gallery.Clear();
                Check(gallery.Items.Count == 0 && gallery.Collected.Count == 52);
            });
            Run("重新挂上已编辑的图片时使用最新内容", delegate
            {
                var gallery = new Gallery(new StateStore(Path.Combine(root, "basket-edited-profile")));
                string file = WritePicture("编辑后重挂.png", 40);
                gallery.Collect(file, ImageContent.Read(file));
                File.WriteAllBytes(file, ImageContent.EncodeClipboard(Picture(150)));
                var edited = ImageContent.Read(file);
                gallery.Add(file, edited);
                Check(gallery.Items.Single().Image.Fingerprint == edited.Fingerprint);
            });
            Run("删除本地文件时同时清理挂图和收集记录", delegate
            {
                var gallery = new Gallery(new StateStore(Path.Combine(root, "basket-prune-profile")));
                string file = WritePicture("已删除.png", 120);
                gallery.Add(file, ImageContent.Read(file));
                File.Delete(file);
                gallery.Prune();
                Check(gallery.Items.Count == 0 && gallery.Collected.Count == 0);
            });
            Run("自动挂图开关保存后可恢复，旧版配置默认开启", delegate
            {
                var store = new StateStore(Path.Combine(root, "auto-hang-profile"));
                Check(store.State.AutoHang);
                store.State.AutoHang = false;
                store.Save();
                Check(!new StateStore(store.Root).State.AutoHang);
                File.WriteAllText(Path.Combine(store.Root, "state.json"), "{\"Images\":[\"旧截图.png\"]}");
                Check(new StateStore(store.Root).State.AutoHang);
            });
            Run("顶部悬停展开默认开启，关闭和重新开启后可恢复", delegate
            {
                var store = new StateStore(Path.Combine(root, "top-hover-profile"));
                Check(store.State.RevealOnTopHover);
                store.State.RevealOnTopHover = false; store.Save();
                Check(!new StateStore(store.Root).State.RevealOnTopHover);
                store.State.RevealOnTopHover = true; store.Save();
                Check(new StateStore(store.Root).State.RevealOnTopHover);
                File.WriteAllText(Path.Combine(store.Root, "state.json"), "{\"Images\":[\"旧截图.png\"],\"HoverPreview\":false}");
                var legacy = new StateStore(store.Root);
                Check(legacy.State.RevealOnTopHover && !legacy.State.HoverPreview && legacy.State.Images.Single() == "旧截图.png");
            });
            Run("设置与中文路径可持久化并原子替换", delegate
            {
                string profile = Path.Combine(root, "state-profile");
                var store = new StateStore(profile);
                store.State.Images.Add(Path.Combine(root, "中文截图.png"));
                store.Save();
                store.State.CollectClipboard = true;
                store.Save();
                var restored = new StateStore(profile);
                Check(restored.State.CollectClipboard && restored.State.Images.Single().EndsWith("中文截图.png"));
                Check(!File.Exists(Path.Combine(profile, "state.json.tmp")));
            });
            Run("旧版配置保留截图与收集设置，并使用经典主题", delegate
            {
                string profile = Path.Combine(root, "legacy-theme-profile");
                Directory.CreateDirectory(profile);
                File.WriteAllText(Path.Combine(profile, "state.json"), "{\"CollectClipboard\":true,\"Images\":[\"旧截图.png\"]}");
                var restored = new StateStore(profile);
                Check(restored.State.Theme == "classic" && restored.State.CollectClipboard && restored.State.Images.Single() == "旧截图.png");
            });
            Run("五套主题保存后可恢复，截图与收集设置保持不变", delegate
            {
                string profile = Path.Combine(root, "theme-profile");
                var store = new StateStore(profile);
                store.State.Images.Add("保留截图.png"); store.State.CollectClipboard = true;
                foreach (string theme in new[] { "classic", "linen", "porcelain", "color", "graphite" })
                {
                    store.State.Theme = theme; store.Save();
                    var restored = new StateStore(profile);
                    Check(restored.State.Theme == theme && restored.State.CollectClipboard && restored.State.Images.Single() == "保留截图.png");
                }
            });
            Run("短暂读取占用结束后仍能保存设置", delegate
            {
                string profile = Path.Combine(root, "state-lock-profile");
                var store = new StateStore(profile);
                store.Save();
                var reader = new FileStream(Path.Combine(profile, "state.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
                var release = System.Threading.Tasks.Task.Run(delegate { System.Threading.Thread.Sleep(60); reader.Dispose(); });
                store.State.CollectClipboard = true;
                try { store.Save(); }
                finally { release.Wait(); }
                Check(new StateStore(profile).State.CollectClipboard);
            });
            Run("文字收集忽略空白，不创建空记录", delegate
            {
                var texts = new TextCollection(new StateStore(Path.Combine(root, "empty-texts")));
                Check(texts.Add(null) == null && texts.Add(" \r\n\t") == null && texts.Items.Count == 0);
            });
            Run("收下文字完整保留中文、缩进和换行，重复收下只保留一条", delegate
            {
                var texts = new TextCollection(new StateStore(Path.Combine(root, "exact-texts")));
                string content = "  拍摄清单\r\n\t领夹麦 🔋\n第二段  ";
                var first = texts.Add(content);
                var second = texts.Add("另一段文字");
                Check(texts.Add(content) == first && texts.Items.Count == 2 && texts.Items[0] == second && first.Content == content);
                var restored = new TextCollection(new StateStore(texts.Store.Root));
                Check(restored.Items[1].Content == content && restored.Items[1].Id == first.Id && Math.Abs((restored.Items[1].CreatedUtc - first.CreatedUtc).TotalMilliseconds) < 1);
            });
            Run("删除文字持久化，保留其他文字、截图和主题设置", delegate
            {
                var store = new StateStore(Path.Combine(root, "delete-texts"));
                store.State.Images.Add("原有图片.png"); store.State.Collection.Add("待挂截图.png"); store.State.Theme = "linen";
                var texts = new TextCollection(store);
                var removed = texts.Add("删除这段");
                var retained = texts.Add("保留这段");
                texts.Remove(removed);
                var restored = new StateStore(store.Root);
                Check(restored.State.Texts.Count == 1 && restored.State.Texts[0].Id == retained.Id && restored.State.Images.Single() == "原有图片.png"
                    && restored.State.Collection.Single() == "待挂截图.png" && restored.State.Theme == "linen");
            });
            Run("旧版配置可直接收下文字，大段文字重启后仍完整", delegate
            {
                string profile = Path.Combine(root, "large-texts"); Directory.CreateDirectory(profile);
                File.WriteAllText(Path.Combine(profile, "state.json"), "{\"Images\":[\"保留截图.png\"],\"Texts\":null}");
                var texts = new TextCollection(new StateStore(profile));
                string content = new string('中', 2200000);
                texts.Add(content);
                var restored = new StateStore(profile);
                Check(restored.State.Texts.Single().Content == content && restored.State.Images.Single() == "保留截图.png");
            });
            Run("显示屏幕选择可保存，旧版配置默认跟随鼠标", delegate
            {
                string profile = Path.Combine(root, "display-preference"); Directory.CreateDirectory(profile);
                File.WriteAllText(Path.Combine(profile, "state.json"), "{\"Images\":[\"保留截图.png\"],\"Theme\":\"linen\"}");
                var store = new StateStore(profile);
                Check(store.State.DisplayDevice == null && store.State.Images.Single() == "保留截图.png" && store.State.Theme == "linen");
                store.State.DisplayDevice = @"\\.\DISPLAY2";
                store.Save();
                var restored = new StateStore(store.Root);
                Check(restored.State.DisplayDevice == @"\\.\DISPLAY2");
                restored.State.DisplayDevice = null;
                restored.Save();
                Check(new StateStore(store.Root).State.DisplayDevice == null);
            });
            Run("缩略图不保留原文件流，像素指纹保持兼容", delegate
            {
                var original = Picture(42);
                var content = ImageContent.Decode(ImageContent.EncodeClipboard(original));
                Check(!(content.Thumbnail is BitmapImage));
                Check(content.Fingerprint == ImageContent.HashPixels(original));
            });
            Run("历史截图只读取尺寸，缩略图按需载入且缓存有界", delegate
            {
                var images = new System.Collections.Generic.List<ImageContent>();
                var field = typeof(ImageContent).GetField("thumbnail", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                for (int i = 0; i < 80; i++) images.Add(ImageContent.Read(WritePicture("缓存" + i + ".png", (byte)i), false));
                Check(images.All(image => field.GetValue(image) == null));
                foreach (var image in images) Check(image.Thumbnail.IsFrozen && image.Thumbnail.PixelWidth == 8);
                Check(images.Count(image => field.GetValue(image) != null) <= 64 && field.GetValue(images[0]) == null);
                Check(images[0].Thumbnail.PixelHeight == 4);
            });
            Run("路径键：Normalize 与 SameKey 组合等价于 SameFile", delegate
            {
                string folder = Path.Combine(root, "键等价");
                string lower = Path.Combine(folder, "mixedcase.png"), upper = Path.Combine(folder, "MIXEDCASE.PNG");
                string other = Path.Combine(folder, "other.png");
                string lowerKey = FileRules.Normalize(lower), upperKey = FileRules.Normalize(upper), otherKey = FileRules.Normalize(other);
                Check(FileRules.SameKey(lowerKey, upperKey), "规范化键大小写不敏感");
                Check(!FileRules.SameKey(lowerKey, otherKey), "不同路径的键不相等");
                Check(FileRules.SameFile(lower, upper) == FileRules.SameKey(lowerKey, upperKey), "SameFile 与 SameKey 在大小写场景结论一致");
                Check(FileRules.SameFile(lower, other) == FileRules.SameKey(lowerKey, otherKey), "SameFile 与 SameKey 在不同文件场景结论一致");
                Check(FileRules.Normalize(lowerKey) == lowerKey, "规范化是幂等的");
                string relative = Path.Combine(folder, "..", "键等价", "mixedcase.png");
                Check(FileRules.SameKey(FileRules.Normalize(relative), lowerKey), "相对路径规范化后落到同一个键");
            });
            Run("图片条目：键与规范化路径一致且构造时一次算好", delegate
            {
                string file = WritePicture("键条目.png", 41);
                var item = new CaptureItem(file, ImageContent.Read(file));
                Check(item.Key == item.Path, "键与规范化路径一致");
                Check(item.Key == FileRules.Normalize(file), "键等于规范化后的路径");
                Check(item.Path == FileRules.Normalize(item.Path), "路径本身已规范化");
            });
            Run("图架索引：增删改后 Contains 与待挂统计始终与列表一致", delegate
            {
                var gallery = new Gallery(new StateStore(Path.Combine(root, "index-sync-profile")));
                string one = WritePicture("索引_1.png", 21), two = WritePicture("索引_2.png", 22), three = WritePicture("索引_3.png", 23);
                ImageContent imageOne = ImageContent.Read(one), imageTwo = ImageContent.Read(two), imageThree = ImageContent.Read(three);

                Check(!gallery.Contains(one) && !gallery.ContainsCollected(one) && gallery.PendingCount == 0, "空图架索引为空");

                gallery.Collect(one, imageOne);
                Check(!gallery.Contains(one) && gallery.ContainsCollected(one) && gallery.PendingCount == 1, "只收集不挂图时索引与待挂统计正确");

                gallery.Add(one, imageOne);
                Check(gallery.Contains(one) && gallery.PendingCount == 0, "挂上后待挂归零");

                gallery.Add(two, imageTwo);
                Check(gallery.Contains(two) && gallery.Collected.Count == 2 && gallery.PendingCount == 0, "第二张挂上后索引同步");

                gallery.Remove(gallery.Items.Single(item => FileRules.SameKey(item.Key, FileRules.Normalize(two))));
                Check(!gallery.Contains(two) && gallery.ContainsCollected(two) && gallery.PendingCount == 1, "取下后挂图索引移除、收集索引保留");

                gallery.Collect(three, imageThree);
                Check(gallery.PendingCount == 2 && gallery.ContainsCollected(three), "新增收集项后待挂统计增加");

                gallery.RemoveMany(new[] { gallery.Items.Single() });
                // 取下后 Items 为空、Collected 仍有 one/two/three 三张，待挂数应为 3。
                Check(!gallery.Contains(one) && gallery.ContainsCollected(one) && gallery.PendingCount == 3, "批量取下后索引同步");

                gallery.Forget(gallery.Collected.Single(item => FileRules.SameKey(item.Key, FileRules.Normalize(one))));
                Check(!gallery.ContainsCollected(one) && gallery.PendingCount == 2, "遗忘后收集索引移除");

                Check(!gallery.Contains(one.ToUpperInvariant()) && gallery.ContainsCollected(two.ToUpperInvariant()), "索引大小写不敏感");

                File.Delete(two); File.Delete(three);
                gallery.Prune();
                Check(gallery.Items.Count == 0 && gallery.Collected.Count == 0 && gallery.PendingCount == 0, "清理失效文件后索引清空");
            });
            Run("图架索引：同路径重复项不会让待挂统计与旧实现不一致", delegate
            {
                var gallery = new Gallery(new StateStore(Path.Combine(root, "index-duplicate-profile")));
                string one = WritePicture("重复_1.png", 51), two = WritePicture("重复_2.png", 52);
                gallery.Add(one, ImageContent.Read(one));
                gallery.Add(two, ImageContent.Read(two));
                var itemOne = gallery.Items.Single(item => FileRules.SameKey(item.Key, FileRules.Normalize(one)));
                gallery.Replace(itemOne, two);
                Check(gallery.Collected.Count == 2 && gallery.Items.Count == 2, "替换后出现同路径重复项");
                Check(gallery.PendingCount == gallery.Collected.Count(item => !gallery.Items.Any(hanging => FileRules.SameFile(hanging.Path, item.Path))),
                    "重复路径下哈希索引与逐项比较结论一致");
                Check(gallery.PendingCount == 0, "重复项都已在绳子上，待挂为零");
            });
            Run("图架索引：保存失败回滚后索引仍与列表一致", delegate
            {
                var store = new StateStore(Path.Combine(root, "index-rollback-profile"));
                var gallery = new Gallery(store);
                string one = WritePicture("回滚_1.png", 31), two = WritePicture("回滚_2.png", 32), three = WritePicture("回滚_3.png", 33);
                gallery.Add(one, ImageContent.Read(one));
                gallery.Add(two, ImageContent.Read(two));
                gallery.Collect(three, ImageContent.Read(three));

                using (var locked = new FileStream(Path.Combine(store.Root, "state.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    bool removeManyFailed = false, clearFailed = false, forgetFailed = false, replaceFailed = false;

                    try { gallery.RemoveMany(new[] { gallery.Items[0] }); } catch (IOException) { removeManyFailed = true; }
                    Check(removeManyFailed && gallery.Items.Count == 2 && gallery.Contains(one) && gallery.Contains(two), "批量取下回滚后挂图索引完整");
                    Check(gallery.PendingCount == 1 && gallery.ContainsCollected(three), "批量取下回滚后待挂统计不变");

                    try { gallery.Clear(); } catch (IOException) { clearFailed = true; }
                    Check(clearFailed && gallery.Items.Count == 2 && gallery.Contains(one) && gallery.Contains(two), "全部取下回滚后挂图索引完整");

                    var itemTwo = gallery.Items[1];
                    try { gallery.Forget(itemTwo); } catch (IOException) { forgetFailed = true; }
                    Check(forgetFailed && gallery.Contains(two) && gallery.ContainsCollected(two) && gallery.Collected.Count == 3, "遗忘回滚后两个索引完整");

                    try { gallery.Replace(itemTwo, one); } catch (IOException) { replaceFailed = true; }
                    Check(replaceFailed && gallery.Contains(two) && gallery.Collected.Count == 3, "替换回滚后索引完整");
                }

                gallery.RemoveMany(new[] { gallery.Items[0] });
                Check(gallery.Items.Count == 1 && !gallery.Contains(one) && gallery.Contains(two), "锁释放后批量取下成功且索引同步");
            });
            Run("自动清理：移入回收站的字节单独累计，目录内占用如实统计", delegate
            {
                string inbox = Path.Combine(root, "cleanup-recycled", "Captures");
                DateTime now = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
                string expired = CleanupFile(inbox, "旧.png", 400, now.AddDays(-4));
                string recent = CleanupFile(inbox, "新.png", 600, now.AddSeconds(-1));
                var result = CaptureCleanup.Run(inbox, new CleanupOptions { Days = 3, ThresholdMb = 500, NowUtc = now });
                Check(!File.Exists(expired) && File.Exists(recent), "过期文件移走、近期文件保留");
                Check(result.Deleted == 1 && result.FreedBytes == 400 && result.RecycledBytes == 400, "移入回收站的字节单独累计");
                Check(result.RemainingBytes == 600 && result.ReachedThreshold, "目录内占用只统计仍在收集目录里的文件");
                string text = CleanupRules.Describe(result, 500);
                Check(text.Contains("回收站") && text.Contains("400 B"), "文案如实说明回收站仍占用磁盘");
            });
            Console.WriteLine("核心测试：{0} 通过，{1} 失败", passed, failed);
            Environment.ExitCode = failed == 0 ? 0 : 1;
        }

        internal static BitmapSource Picture(byte color)
        {
            byte[] pixels = new byte[8 * 4 * 3];
            for (int i = 0; i < pixels.Length; i += 3) { pixels[i] = color; pixels[i + 1] = 180; pixels[i + 2] = 240; }
            var image = BitmapSource.Create(8, 4, 96, 96, PixelFormats.Rgb24, null, pixels, 24);
            image.Freeze();
            return image;
        }

        static string WritePicture(string name, byte color)
        {
            string path = Path.Combine(root, name);
            File.WriteAllBytes(path, ImageContent.EncodeClipboard(Picture(color)));
            return path;
        }

        static string WriteExport(string directory, string name, byte color)
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, name);
            File.WriteAllBytes(path, ImageContent.EncodeClipboard(Picture(color)));
            return path;
        }

        static string CleanupFile(string directory, string name, int bytes, DateTime writtenUtc)
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, name);
            File.WriteAllBytes(path, new byte[bytes]);
            File.SetLastWriteTimeUtc(path, writtenUtc);
            return path;
        }

        static void Check(bool condition) { if (!condition) throw new Exception("断言未通过"); }
        static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

        static void Run(string name, Action test)
        {
            try { test(); passed++; Console.WriteLine("通过：" + name); }
            catch (Exception error) { failed++; Console.WriteLine("失败：" + name + " " + error); }
        }
    }
}
