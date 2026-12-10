using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace ScreenLine
{
    internal sealed class CleanupOptions
    {
        public bool Enabled = true;
        public int Days = CleanupRules.DefaultDays;
        public int ThresholdMb = CleanupRules.DefaultThresholdMb;
        public DateTime NowUtc = DateTime.UtcNow;
        public IEnumerable<string> ProtectedFiles;
    }

    internal sealed class CleanupResult
    {
        public int Deleted;
        public long FreedBytes;
        // 本次移入回收站、但磁盘空间尚未释放的字节；清空回收站后才会真正腾出空间。
        public long RecycledBytes;
        public long RemainingBytes;
        public int ProtectedSkipped;
        public bool ReachedThreshold;
        public bool Skipped;
        public bool Busy;
        public bool Closed;
        public bool Failed;
        public readonly List<string> Failures = new List<string>();
    }

    internal static class CleanupRules
    {
        public const int DefaultDays = 3;
        public const int DefaultThresholdMb = 500;
        public const int MaximumDays = 3650;
        public const int MaximumThresholdMb = 1024 * 1024;

        internal static long ThresholdBytes(int megabytes) { return Math.Max(0, megabytes) * 1024L * 1024L; }

        internal static DateTime Cutoff(DateTime nowUtc, int days)
        {
            return nowUtc.AddDays(-Math.Max(1, Math.Min(MaximumDays, days)));
        }

        internal static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            double value = bytes / 1024.0;
            if (value < 1024) return value.ToString("0.#") + " KB";
            value /= 1024.0;
            if (value < 1024) return value.ToString("0.#") + " MB";
            return (value / 1024.0).ToString("0.##") + " GB";
        }

        // 把一次清理的结果整理成可直接显示给用户的文字。
        internal static string Describe(CleanupResult result, int thresholdMb)
        {
            if (result == null || result.Busy) return "已有清理任务正在运行，请稍后重试。";
            if (result.Closed) return "程序正在退出，本次清理未执行。";
            if (result.Failed) return "清理检查未完成，请稍后重试；当前占用 " + FormatBytes(result.RemainingBytes) + "。详情见 error.log。";
            if (result.Skipped) return "自动清理已关闭，未删除文件。当前占用 " + FormatBytes(result.RemainingBytes) + "。";
            string text = result.Deleted > 0
                ? "已将 " + result.Deleted + " 个文件（" + FormatBytes(result.FreedBytes) + "）移到回收站，可在回收站恢复；清空回收站后才会释放磁盘空间。当前占用 " + FormatBytes(result.RemainingBytes) + "。"
                : "没有删除文件；当前占用 " + FormatBytes(result.RemainingBytes) + "。";
            if (!result.ReachedThreshold)
                text += "\n仍高于 " + thresholdMb + " MB 阈值"
                    + (result.ProtectedSkipped > 0 ? "，图片篮子、桌面挂图和编辑器中的图片已保留。" : "，部分文件正在使用或无法删除。");
            else if (result.ProtectedSkipped > 0)
                text += "\n保留了 " + result.ProtectedSkipped + " 个正在使用的文件。";
            if (result.RecycledBytes > 0)
                text += "\n本次共 " + FormatBytes(result.RecycledBytes) + " 仍占用磁盘（位于回收站），清空回收站后才会真正释放；"
                    + (result.ReachedThreshold ? "收集目录已降到阈值以下。" : "磁盘占用仍高于阈值。");
            if (result.Failures.Count > 0)
            {
                int shown = Math.Min(3, result.Failures.Count);
                text += "\n" + result.Failures.Count + " 个文件未能删除：" + string.Join("、", result.Failures.Take(shown).ToArray());
                if (result.Failures.Count > shown) text += " 等";
                text += "。";
            }
            return text;
        }
    }

    // 只处理 data/Captures 下的文件；当前篮子、桌面挂图与编辑中的图片由调用方传入保护名单。
    internal static class CaptureCleanup
    {
        // 刚落盘或仍在写入的截图不参与超阈值删除，避免清理与导入互相踩踏。
        static readonly TimeSpan WriteGrace = TimeSpan.FromMinutes(2);

        // 后台自动清理必须「静默」移入回收站。Microsoft.VisualBasic.FileIO.UIOption 只有
        // AllDialogs / OnlyErrorDialogs 两个成员（管得住确认框、管不住错误框），
        // 想彻底不弹框（回收站已满、该卷回收站被禁用、文件超过回收站上限等）只能用
        // SHFileOperation 的 FOF_NOERRORUI。这里自包含实现，不引 WindowsNative.cs——
        // CoreTests.exe 的源文件清单不含它，引用会连带编译失败。
        const uint FO_DELETE = 0x0003;
        const ushort FOF_SILENT = 0x0004;         // 不显示进度条
        const ushort FOF_NOCONFIRMATION = 0x0010; // 不弹确认框
        const ushort FOF_ALLOWUNDO = 0x0040;      // 移入回收站（唯一开关，漏掉就是永久删除）
        const ushort FOF_NOERRORUI = 0x0400;      // 不弹错误框 —— 原方案缺失的正是这一位

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public IntPtr pFrom;
            public IntPtr pTo;
            public ushort fFlags;
            public int fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public IntPtr lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        static extern int SHFileOperation(ref SHFILEOPSTRUCT operation);

        // 移入回收站：成功返回 true；失败/被中断把原因写进 result.Failures 并返回 false。
        // 语义仍是「移到回收站、可恢复」，磁盘空间要等清空回收站才会释放（与 Describe / RecycledBytes 一致）。
        static bool Recycle(string path, CleanupResult result)
        {
            IntPtr from = IntPtr.Zero;
            try
            {
                // pFrom 必须是双空字符终止：path 自带的终止符 + StringToHGlobalUni 追加的终止符
                // = "path\0\0"。这里用手动分配而不是 [MarshalAs(LPWStr)] string，便于证明终止符个数。
                from = Marshal.StringToHGlobalUni(path + "\0");
                // hwnd / pTo / hNameMappings / lpszProgressTitle 全为 IntPtr.Zero：
                // 后台清理不该被任何窗口模态，也没有目标路径与进度标题。
                var operation = new SHFILEOPSTRUCT
                {
                    hwnd = IntPtr.Zero,
                    wFunc = FO_DELETE,
                    pFrom = from,
                    pTo = IntPtr.Zero,
                    fFlags = (ushort)(FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI),
                    fAnyOperationsAborted = 0,
                    hNameMappings = IntPtr.Zero,
                    lpszProgressTitle = IntPtr.Zero
                };
                int code = SHFileOperation(ref operation);
                if (code != 0)
                {
                    result.Failures.Add(Path.GetFileName(path) + "：SHFileOperation 返回 0x" + code.ToString("X") + "，文件可能仍在原处");
                    return false;
                }
                if (operation.fAnyOperationsAborted != 0)
                {
                    result.Failures.Add(Path.GetFileName(path) + "：移入回收站被中断（SHFileOperation 返回 0x" + code.ToString("X") + "）");
                    return false;
                }
                return true;
            }
            catch (Exception error)
            {
                result.Failures.Add(Path.GetFileName(path) + "：" + error.Message);
                return false;
            }
            finally
            {
                // 异常路径也必须释放，否则每次清理都会泄漏一块非托管内存。
                if (from != IntPtr.Zero) Marshal.FreeHGlobal(from);
            }
        }

        internal static long DirectoryBytes(string directory)
        {
            long total = 0;
            foreach (var file in Scan(directory))
            {
                try { total += file.Length; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return total;
        }

        internal static CleanupResult Run(string inbox, CleanupOptions options)
        {
            var result = new CleanupResult();
            if (options == null) options = new CleanupOptions();
            long threshold = CleanupRules.ThresholdBytes(options.ThresholdMb);
            var files = Scan(inbox);
            long total = 0;
            foreach (var file in files)
            {
                try { total += file.Length; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            result.RemainingBytes = total;
            if (!options.Enabled) { result.Skipped = true; result.ReachedThreshold = total <= threshold; return result; }
            if (files.Count == 0) { result.ReachedThreshold = true; return result; }
            var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (options.ProtectedFiles != null)
                foreach (string path in options.ProtectedFiles)
                {
                    if (string.IsNullOrEmpty(path)) continue;
                    try { protectedPaths.Add(Path.GetFullPath(path)); }
                    catch (ArgumentException) { }
                    catch (NotSupportedException) { }
                }
            var counted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            DateTime cutoff = CleanupRules.Cutoff(options.NowUtc, options.Days);
            var remaining = new List<FileInfo>();
            foreach (var file in Ordered(files))
            {
                if (LastWrite(file) > cutoff) remaining.Add(file);
                else if (!Delete(file, inbox, protectedPaths, counted, result)) remaining.Add(file);
            }
            if (result.RemainingBytes > threshold)
            {
                var kept = new List<FileInfo>();
                foreach (var file in Ordered(remaining))
                {
                    if (result.RemainingBytes <= threshold) kept.Add(file);
                    else if (LastWrite(file) > options.NowUtc - WriteGrace) kept.Add(file);
                    else if (!Delete(file, inbox, protectedPaths, counted, result)) kept.Add(file);
                }
            }
            // RemainingBytes 只统计收集目录内的占用（文件移入回收站后确实离开了目录），
            // 磁盘空间是否真正释放由 RecycledBytes 单独表达，调用方必须据此如实提示用户。
            result.ReachedThreshold = result.RemainingBytes <= threshold;
            return result;
        }

        static IEnumerable<FileInfo> Ordered(IEnumerable<FileInfo> files)
        {
            return files.OrderBy(LastWrite).ThenBy(file => file.FullName, StringComparer.OrdinalIgnoreCase);
        }

        static DateTime LastWrite(FileInfo file)
        {
            try { return file.LastWriteTimeUtc; }
            catch (IOException) { return DateTime.MaxValue; }
            catch (UnauthorizedAccessException) { return DateTime.MaxValue; }
        }

        static bool Delete(FileInfo file, string root, HashSet<string> protectedPaths, HashSet<string> counted, CleanupResult result)
        {
            string path;
            try { path = Path.GetFullPath(file.FullName); }
            catch (Exception) { return false; }
            try
            {
                if (!FileRules.IsInside(path, root)) return false;
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            if (protectedPaths.Contains(path))
            {
                if (counted.Add(path)) result.ProtectedSkipped++;
                return false;
            }
            long size = 0;
            try { size = file.Length; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            // 自动清理的文件改为移到回收站，可恢复；先确认文件未被占用，
            // 这样能在 SHFileOperation 之前给出更精确的「文件被占用」原因（1.0.5 特意保留）。
            try
            {
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
            }
            catch (Exception error)
            {
                result.Failures.Add(Path.GetFileName(path) + "：" + error.Message);
                return false;
            }
            if (!Recycle(path, result)) return false;
            result.Deleted++;
            result.FreedBytes += size;
            // 移入回收站并不释放磁盘：单独累计，供文案如实告知用户。
            result.RecycledBytes += size;
            result.RemainingBytes -= size;
            return true;
        }

        static List<FileInfo> Scan(string root)
        {
            var files = new List<FileInfo>();
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return files;
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string directory = pending.Pop();
                try
                {
                    foreach (string child in Directory.GetDirectories(directory))
                    {
                        try
                        {
                            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
                        }
                        catch (IOException) { continue; }
                        catch (UnauthorizedAccessException) { continue; }
                        pending.Push(child);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                try { files.AddRange(new DirectoryInfo(directory).GetFiles()); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return files;
        }
    }
}
