using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenLine
{
    internal sealed class SavedState
    {
        public bool CollectClipboard { get; set; }
        public bool CollectTextClipboard { get; set; }
        public bool AutoHang { get; set; }
        public bool HoverPreview { get; set; }
        public bool RevealOnTopHover { get; set; }
        public string Theme { get; set; }
        public string DisplayDevice { get; set; }
        public string LastUpdateNotification { get; set; }
        public uint CaptureModifiers { get; set; }
        public uint CaptureKey { get; set; }
        public List<string> Images { get; set; }
        public List<string> Collection { get; set; }
        public List<TextItem> Texts { get; set; }
        public bool AutoCleanEnabled { get; set; }
        public int AutoCleanDays { get; set; }
        public int AutoCleanThresholdMb { get; set; }
        public DateTime LastCleanupUtc { get; set; }
        public DateTime LastCleanupNoticeUtc { get; set; }

        public SavedState() { Images = new List<string>(); Collection = new List<string>(); Texts = new List<TextItem>(); Theme = "classic"; AutoHang = true; HoverPreview = true; RevealOnTopHover = true; CaptureModifiers = 3; CaptureKey = (uint)'S'; AutoCleanEnabled = true; AutoCleanDays = CleanupRules.DefaultDays; AutoCleanThresholdMb = CleanupRules.DefaultThresholdMb; }
    }

    internal sealed class StateStore
    {
        public static string DefaultRoot { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data"); } }
        public readonly string Root;
        public readonly string Inbox;
        public readonly SavedState State;
        readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        readonly string file;

        public StateStore(string root)
        {
            Root = Path.GetFullPath(root);
            Inbox = Path.Combine(Root, "Captures");
            file = Path.Combine(Root, "state.json");
            State = new SavedState();
            if (!File.Exists(file)) return;
            try
            {
                string json = File.ReadAllText(file, Encoding.UTF8);
                State = serializer.Deserialize<SavedState>(json) ?? new SavedState();
                if (State.Images == null) State.Images = new List<string>();
                if (State.Collection == null) State.Collection = new List<string>();
                if (State.Texts == null) State.Texts = new List<TextItem>();
                NormalizeCleanup(json);
            }
            catch (ArgumentException ex) { Log(ex); }
            catch (InvalidOperationException ex) { Log(ex); }
            catch (IOException ex) { Log(ex); }
        }

        // 旧版 state.json 没有清理字段时，反序列化会得到 false/0，需要按新版默认值补齐。
        void NormalizeCleanup(string json)
        {
            bool hasEnabled = false, hasDays = false, hasThreshold = false;
            try
            {
                var values = serializer.Deserialize<Dictionary<string, object>>(json);
                if (values != null)
                {
                    hasEnabled = values.ContainsKey("AutoCleanEnabled");
                    hasDays = values.ContainsKey("AutoCleanDays");
                    hasThreshold = values.ContainsKey("AutoCleanThresholdMb");
                }
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            if (!hasEnabled) State.AutoCleanEnabled = true;
            if (!hasDays) State.AutoCleanDays = CleanupRules.DefaultDays;
            if (!hasThreshold) State.AutoCleanThresholdMb = CleanupRules.DefaultThresholdMb;
            if (State.AutoCleanDays < 1 || State.AutoCleanDays > CleanupRules.MaximumDays) State.AutoCleanDays = CleanupRules.DefaultDays;
            if (State.AutoCleanThresholdMb < 1 || State.AutoCleanThresholdMb > CleanupRules.MaximumThresholdMb) State.AutoCleanThresholdMb = CleanupRules.DefaultThresholdMb;
        }

        public void Save()
        {
            Directory.CreateDirectory(Root);
            string temporary = file + ".tmp";
            File.WriteAllText(temporary, serializer.Serialize(State), new UTF8Encoding(false));
            FileRules.Commit(temporary, file);
        }

        public void Log(Exception error)
        {
            Directory.CreateDirectory(Root);
            File.AppendAllText(Path.Combine(Root, "error.log"), DateTime.Now.ToString("s") + " " + error + Environment.NewLine);
        }
    }

    internal sealed class TextItem : System.ComponentModel.INotifyPropertyChanged
    {
        public string Id { get; set; }
        public string Content { get; set; }
        public DateTime CreatedUtc { get; set; }
        bool marked;
        [System.Web.Script.Serialization.ScriptIgnore]
        public bool IsMarked
        {
            get { return marked; }
            set { if (marked == value) return; marked = value; if (PropertyChanged != null) PropertyChanged(this, new System.ComponentModel.PropertyChangedEventArgs("IsMarked")); }
        }
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
    }

    internal sealed class TextCollection
    {
        public readonly StateStore Store;
        public List<TextItem> Items { get { return Store.State.Texts; } }
        public event Action Changed;

        public TextCollection(StateStore store) { Store = store; }

        public bool CollectClipboard
        {
            get { return Store.State.CollectTextClipboard; }
            set
            {
                bool previous = CollectClipboard;
                if (previous == value) return;
                Store.State.CollectTextClipboard = value;
                try { Store.Save(); }
                catch { Store.State.CollectTextClipboard = previous; throw; }
                if (Changed != null) Changed();
            }
        }

        public TextItem Add(string content)
        {
            if (string.IsNullOrWhiteSpace(content)) return null;
            var existing = Items.Find(item => item.Content == content);
            if (existing != null) return existing;
            var added = new TextItem { Id = Guid.NewGuid().ToString("N"), Content = content, CreatedUtc = DateTime.UtcNow };
            Items.Insert(0, added);
            try { Store.Save(); }
            catch { Items.Remove(added); throw; }
            if (Changed != null) Changed();
            return added;
        }

        public void Remove(TextItem item)
        {
            int index = Items.IndexOf(item);
            if (index < 0) return;
            Items.RemoveAt(index);
            try { Store.Save(); }
            catch { Items.Insert(index, item); throw; }
            if (Changed != null) Changed();
        }

        public void RemoveMany(IEnumerable<TextItem> selected)
        {
            var ids = new HashSet<string>(selected.Select(item => item.Id));
            var previous = Items.ToArray();
            if (Items.RemoveAll(item => ids.Contains(item.Id)) == 0) return;
            try { Store.Save(); }
            catch { Items.Clear(); Items.AddRange(previous); throw; }
            if (Changed != null) Changed();
        }
    }

    internal static class FileRules
    {
        static readonly string[] extensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" };

        public static void Commit(string temporary, string destination)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(destination)) File.Replace(temporary, destination, null);
                    else File.Move(temporary, destination);
                    return;
                }
                catch (IOException error)
                {
                    int code = error.HResult & 65535;
                    if (attempt == 4 || (code != 32 && code != 33 && code != 1175)) throw;
                    // 索引或杀毒扫描短暂占用时重试，仍以原子替换保护已有文件。
                    // attempt 取 0..4 共 5 次尝试，但 attempt==4 时在 Sleep 之前就 throw，
                    // 所以实际只有 4 次等待，总预算 4×30ms ≈ 120ms（杀软/索引器占用通常 100~500ms，
                    // 预算再低就等于没有重试）。这里刻意不做异步化：RemoveMany/Forget/Replace/Clear
                    // 全靠 Save() 在 UI 线程同步抛异常来回滚，改成异步等待会破坏失败回滚语义。
                    System.Threading.Thread.Sleep(30);
                }
            }
        }

        public static bool IsImage(string path)
        {
            return extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        }

        public static bool IsInside(string path, string directory)
        {
            string prefix = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        // Path.GetFullPath 在 .NET Framework 上会 P/Invoke GetFullPathName，
        // 热点循环里每比较一次就调用两次会把界面卡死；规范化后的键只算一次。
        public static string Normalize(string path) { return Path.GetFullPath(path); }

        public static bool SameFile(string a, string b)
        {
            return string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
        }

        // 两端都已规范化时直接比较，不再触发系统调用。
        public static bool SameKey(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal static class ClipboardRules
    {
        public const string OwnFormat = "ShotShelf.OwnClipboard";
        internal static readonly KeyValuePair<string, string>[] EncodedFormats = {
            new KeyValuePair<string, string>("PNG", ".png"), new KeyValuePair<string, string>("image/png", ".png"),
            new KeyValuePair<string, string>("image/jpeg", ".jpg"), new KeyValuePair<string, string>("image/jpg", ".jpg"), new KeyValuePair<string, string>("image/jpe", ".jpg"),
            new KeyValuePair<string, string>("image/bmp", ".bmp"), new KeyValuePair<string, string>("image/gif", ".gif"),
            new KeyValuePair<string, string>("image/tiff", ".tiff"), new KeyValuePair<string, string>("image/tif", ".tiff")
        };
        static readonly string[] excluded = { "HTML Format", "UnicodeText", "Text", "System.String", "FileDrop", "Rich Text Format" };
        static readonly TimeSpan htmlTimeout = TimeSpan.FromMilliseconds(200);

        public static bool IsPlainImage(IEnumerable<string> formats)
        {
            var values = new HashSet<string>(formats, StringComparer.OrdinalIgnoreCase);
            return !values.Overlaps(excluded) && HasImage(values);
        }

        static bool HasImage(HashSet<string> formats)
        {
            return formats.Contains("Bitmap") || formats.Contains("DeviceIndependentBitmap") || formats.Contains("Format17")
                || EncodedFormats.Any(format => formats.Contains(format.Key));
        }

        public static bool IsImage(IDataObject data) { return IsImage(data, null); }

        public static bool IsImage(IDataObject data, string source)
        {
            string imageFile;
            return IsImage(data, source, out imageFile);
        }

        public static bool IsImage(IDataObject data, string source, out string imageFile)
        {
            imageFile = null;
            var formats = new HashSet<string>(data.GetFormats(), StringComparer.OrdinalIgnoreCase);
            if (formats.Contains(OwnFormat)) return false;
            if (IsPlainImage(formats)) return true;
            if (formats.Contains("FileDrop"))
            {
                bool wechat = string.Equals(source, "Weixin", StringComparison.OrdinalIgnoreCase) || string.Equals(source, "WeChat", StringComparison.OrdinalIgnoreCase);
                if (!wechat || !formats.Contains("image/png") || !formats.Contains("DeviceIndependentBitmap")
                    || formats.Contains("HTML Format") || formats.Contains("Rich Text Format") || formats.Contains("UnicodeText") || formats.Contains("Text") || formats.Contains("System.String")) return false;
                var files = data.GetData(DataFormats.FileDrop) as string[];
                if (files == null || files.Length != 1 || !FileRules.IsImage(files[0])) return false;
                imageFile = files[0]; return true;
            }
            if (formats.Contains("Rich Text Format") || !formats.Contains("HTML Format") || !HasImage(formats)) return false;
            string html = data.GetData(DataFormats.Html) as string;
            if (string.IsNullOrEmpty(html) || html.Length > 1024 * 1024) return false;
            const string start = "<!--StartFragment-->", end = "<!--EndFragment-->";
            int first = html.IndexOf(start, StringComparison.OrdinalIgnoreCase), last = html.IndexOf(end, StringComparison.OrdinalIgnoreCase);
            if (first >= 0 || last >= 0)
            {
                if (first < 0 || last < first + start.Length) return false;
                html = html.Substring(first + start.Length, last - first - start.Length);
            }
            else
            {
                int document = html.IndexOf("<html", StringComparison.OrdinalIgnoreCase);
                if (document >= 0) html = html.Substring(document);
            }
            try
            {
                var options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
                html = Regex.Replace(html, @"<!--[\s\S]*?-->", "", options, htmlTimeout);
                const string tail = @"(?:[^'"">]|""[^""]*""|'[^']*')*";
                var images = Regex.Matches(html, @"<\s*img\b" + tail + @">", options, htmlTimeout);
                if (images.Count != 1) return false;
                string text = data.GetData(DataFormats.UnicodeText) as string ?? data.GetData(DataFormats.Text) as string ?? data.GetData("System.String") as string;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    var imageSource = Regex.Match(images[0].Value, @"\ssrc\s*=\s*(?:""(?<url>[^""]*)""|'(?<url>[^']*)'|(?<url>[^\s>]+))", options, htmlTimeout);
                    if (!imageSource.Success || !string.Equals(text.Trim(), WebUtility.HtmlDecode(imageSource.Groups["url"].Value), StringComparison.Ordinal)) return false;
                }
                html = html.Remove(images[0].Index, images[0].Length);
                html = Regex.Replace(html, @"<\s*/?\s*(?:html|body|div|span|p|a|figure|br)\b" + tail + @">", "", options, htmlTimeout);
                return string.IsNullOrWhiteSpace(WebUtility.HtmlDecode(html));
            }
            catch (RegexMatchTimeoutException) { return false; }
        }

    }

    internal sealed class ImageContent
    {
        static readonly LinkedList<ImageContent> cache = new LinkedList<ImageContent>();
        BitmapSource thumbnail;
        string backingPath;
        LinkedListNode<ImageContent> cacheNode;
        internal BitmapSource CachedThumbnail
        {
            get
            {
                if (!System.Threading.Monitor.TryEnter(cache)) return null;
                try { if (thumbnail != null) Touch(); return thumbnail; }
                finally { System.Threading.Monitor.Exit(cache); }
            }
        }
        public BitmapSource Thumbnail
        {
            get
            {
                string path;
                lock (cache)
                {
                    if (thumbnail != null) { Touch(); return thumbnail; }
                    path = backingPath;
                }
                BitmapSource loaded;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    loaded = MakeThumbnail(stream, PixelWidth, PixelHeight);
                lock (cache)
                {
                    if (thumbnail == null) thumbnail = loaded;
                    Touch(); return thumbnail;
                }
            }
        }
        public readonly string Fingerprint;
        public readonly int PixelWidth, PixelHeight;

        ImageContent(BitmapSource thumbnail, string fingerprint, int width, int height)
        {
            this.thumbnail = thumbnail;
            Fingerprint = fingerprint;
            PixelWidth = width;
            PixelHeight = height;
        }

        internal void BindFile(string path)
        {
            lock (cache) { backingPath = path; if (thumbnail != null) Touch(); }
        }

        internal ImageContent ForFile(string path)
        {
            lock (cache)
            {
                var image = backingPath != null && !FileRules.SameFile(backingPath, path)
                    ? new ImageContent(thumbnail, Fingerprint, PixelWidth, PixelHeight) : this;
                image.BindFile(path); return image;
            }
        }

        void Touch()
        {
            if (backingPath == null) return;
            if (cacheNode != null) cache.Remove(cacheNode);
            cacheNode = cache.AddLast(this);
            while (cache.Count > 64)
            {
                var evicted = cache.First.Value; cache.RemoveFirst();
                evicted.cacheNode = null; evicted.thumbnail = null;
            }
        }

        public static ImageContent Read(string path)
        {
            return Read(path, true);
        }

        public static ImageContent Read(string path, bool fingerprint)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (stream.Length == 0 || stream.Length > 64L * 1024 * 1024) throw new InvalidDataException("Image file size is invalid");
                if (!fingerprint)
                {
                    var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                    if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 || (long)frame.PixelWidth * frame.PixelHeight > 80000000) throw new InvalidDataException("Image dimensions are invalid");
                    var metadata = new ImageContent(null, null, frame.PixelWidth, frame.PixelHeight); metadata.BindFile(path); return metadata;
                }
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    var image = Decode(memory.ToArray(), fingerprint); image.BindFile(path); return image;
                }
            }
        }

        public static ImageContent Decode(byte[] bytes)
        {
            return Decode(bytes, true);
        }

        static ImageContent Decode(byte[] bytes, bool fingerprint)
        {
            using (var memory = new MemoryStream(bytes))
            {
                var full = BitmapDecoder.Create(memory, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                if (full.PixelWidth <= 0 || full.PixelHeight <= 0 || (long)full.PixelWidth * full.PixelHeight > 80000000)
                    throw new InvalidDataException("Image dimensions are invalid");
                string hash = fingerprint ? HashPixels(full) : null;
                memory.Position = 0;
                return new ImageContent(MakeThumbnail(memory, full.PixelWidth, full.PixelHeight), hash, full.PixelWidth, full.PixelHeight);
            }
        }

        static BitmapSource MakeThumbnail(Stream stream, int width, int height)
        {
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream;
            if (width >= height) image.DecodePixelWidth = Math.Min(240, width); else image.DecodePixelHeight = Math.Min(240, height);
            image.EndInit();
            var color = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            int stride = color.PixelWidth * 4; byte[] pixels = new byte[stride * color.PixelHeight];
            color.CopyPixels(pixels, stride, 0);
            var detached = BitmapSource.Create(color.PixelWidth, color.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            detached.Freeze(); return detached;
        }

        public static byte[] EncodeClipboard(BitmapSource image)
        {
            // 部分 Windows 位图的透明通道全为零，截图应按不透明图像保存。
            var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            int stride = converted.PixelWidth * 4;
            byte[] rows = new byte[stride * Math.Min(32, converted.PixelHeight)];
            bool emptyAlpha = true;
            for (int y = 0; y < converted.PixelHeight && emptyAlpha; y += 32)
            {
                int height = Math.Min(32, converted.PixelHeight - y);
                converted.CopyPixels(new Int32Rect(0, y, converted.PixelWidth, height), rows, stride, 0);
                for (int i = 3; i < stride * height; i += 4)
                    if (rows[i] != 0) { emptyAlpha = false; break; }
            }
            if (emptyAlpha)
            {
                byte[] pixels = new byte[stride * converted.PixelHeight];
                converted.CopyPixels(pixels, stride, 0);
                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
                image = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            }
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var memory = new MemoryStream()) { encoder.Save(memory); return memory.ToArray(); }
        }

        public static string HashPixels(BitmapSource image)
        {
            var color = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            int stride = color.PixelWidth * 4;
            byte[] header = new byte[8];
            BitConverter.GetBytes(color.PixelWidth).CopyTo(header, 0);
            BitConverter.GetBytes(color.PixelHeight).CopyTo(header, 4);
            byte[] pixels = new byte[stride * Math.Min(32, color.PixelHeight)];
            using (var sha = SHA256.Create())
            {
                sha.TransformBlock(header, 0, header.Length, header, 0);
                for (int y = 0; y < color.PixelHeight; y += 32)
                {
                    int height = Math.Min(32, color.PixelHeight - y);
                    color.CopyPixels(new Int32Rect(0, y, color.PixelWidth, height), pixels, stride, 0);
                    sha.TransformBlock(pixels, 0, stride * height, pixels, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return Convert.ToBase64String(sha.Hash);
            }
        }
    }

    internal enum CaptureSource { Folder, Clipboard }

    internal sealed class CaptureReceipts
    {
        sealed class Receipt
        {
            public string Hash;
            public CaptureSource Source;
            public DateTime Time;
            public bool Paired;
        }

        readonly List<Receipt> recent = new List<Receipt>();

        public bool Accept(string hash, CaptureSource source, DateTime time)
        {
            recent.RemoveAll(r => time - r.Time > TimeSpan.FromSeconds(5));
            // 只合并文件夹与剪贴板对同一次截图的通知；连续截取相同内容仍可保留。
            var pair = recent.FirstOrDefault(r => !r.Paired && r.Hash == hash && r.Source != source);
            if (pair != null) { pair.Paired = true; return false; }
            recent.Add(new Receipt { Hash = hash, Source = source, Time = time });
            return true;
        }
    }

    internal sealed class CaptureItem
    {
        public readonly string Path;
        // 构造时一次性规范化好的路径键；Gallery 索引与所有路径比较都复用它，
        // 避免每次比较都调用两次 Path.GetFullPath（每次都是一次系统调用）。
        public readonly string Key;
        public ImageContent Image;
        public DateTime Written;

        public CaptureItem(string path, ImageContent image)
        {
            Path = FileRules.Normalize(path);
            Key = Path;
            Image = image.ForFile(Path);
            Written = File.GetLastWriteTimeUtc(Path);
        }
    }

    internal sealed class Gallery
    {
        public readonly List<CaptureItem> Items = new List<CaptureItem>();
        public readonly List<CaptureItem> Collected = new List<CaptureItem>();
        public readonly StateStore Store;
        public event Action Changed;
        // 挂图与收集的路径索引：Contains / 待挂统计从「逐项比较 + 每项两次系统调用」
        // 降为一次哈希查询。所有增删 Items / Collected 的分支（含回滚）都必须重建索引。
        readonly HashSet<string> hangingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> collectedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public Gallery(StateStore store) { Store = store; }

        // Normalize 是即时调用（不再藏在 Any 的 lambda 里短路），空值/非法路径会直接抛异常，
        // 所以查询入口先做空值防御，保持与旧实现「列表为空时不抛」一致的宽容度。
        public bool Contains(string path) { return !string.IsNullOrEmpty(path) && hangingKeys.Contains(FileRules.Normalize(path)); }

        public bool ContainsCollected(string path) { return !string.IsNullOrEmpty(path) && collectedKeys.Contains(FileRules.Normalize(path)); }

        // 已经有规范化键的条目直接查索引，零系统调用。
        public bool IsHanging(CaptureItem item) { return item != null && hangingKeys.Contains(item.Key); }

        public bool IsCollected(CaptureItem item) { return item != null && collectedKeys.Contains(item.Key); }

        // 图片篮子里还没挂上绳子的数量：只做哈希查询，不再逐项比较路径。
        public int PendingCount
        {
            get
            {
                int pending = 0;
                for (int i = 0; i < Collected.Count; i++)
                    if (!hangingKeys.Contains(Collected[i].Key)) pending++;
                return pending;
            }
        }

        // 每次列表变动后整体重建索引：增删都很稀疏（一次操作对应一次整表序列化落盘），
        // 重建的代价远小于旧实现里 O(n×2) 次 GetFullPathName 系统调用，也杜绝索引与列表脱节。
        void Reindex()
        {
            hangingKeys.Clear();
            collectedKeys.Clear();
            for (int i = 0; i < Items.Count; i++) hangingKeys.Add(Items[i].Key);
            for (int i = 0; i < Collected.Count; i++) collectedKeys.Add(Collected[i].Key);
        }

        public CaptureItem Collect(string path, ImageContent image)
        {
            string key = FileRules.Normalize(path);
            var item = Collected.FirstOrDefault(i => FileRules.SameKey(i.Key, key));
            if (item != null) return item;
            item = new CaptureItem(path, image);
            Collected.Add(item);
            Reindex();
            Save();
            Notify();
            return item;
        }

        public void Add(string path, ImageContent image)
        {
            string key = FileRules.Normalize(path);
            if (hangingKeys.Contains(key)) return;
            var item = Collected.FirstOrDefault(i => FileRules.SameKey(i.Key, key));
            if (item == null) { item = new CaptureItem(path, image); Collected.Add(item); }
            else if (item.Image != image) { item.Image = image.ForFile(path); item.Written = File.GetLastWriteTimeUtc(path); }
            Items.Add(item);
            if (Items.Count > 50) Items.RemoveAt(0);
            Reindex();
            Save();
            Notify();
        }

        public void Remove(CaptureItem item)
        {
            Items.Remove(item);
            Reindex();
            Save();
            Notify();
        }

        public void RemoveMany(IEnumerable<CaptureItem> items)
        {
            var removed = new HashSet<CaptureItem>(items);
            var previous = Items.ToArray();
            if (Items.RemoveAll(item => removed.Contains(item)) == 0) return;
            Reindex();
            try { Save(); }
            catch { Items.Clear(); Items.AddRange(previous); Reindex(); Store.State.Images = Items.Select(i => i.Path).ToList(); throw; }
            Notify();
        }

        public void Clear()
        {
            // 与 RemoveMany 保持同一套语义：Save() 失败时把内存里的挂图恢复原样再抛出，
            // 否则界面卡片还在、内存列表已空，异常又被全局处理器吞掉，用户完全看不到原因。
            var previous = Items.ToArray();
            Items.Clear();
            Reindex();
            try { Save(); }
            catch { Items.Clear(); Items.AddRange(previous); Reindex(); Store.State.Images = Items.Select(i => i.Path).ToList(); throw; }
            Notify();
        }

        public void Forget(CaptureItem item)
        {
            int hanging = Items.IndexOf(item), collected = Collected.IndexOf(item);
            Items.Remove(item);
            Collected.Remove(item);
            Reindex();
            try { Save(); }
            catch
            {
                if (hanging >= 0) Items.Insert(hanging, item);
                if (collected >= 0) Collected.Insert(collected, item);
                Reindex();
                Store.State.Images = Items.Select(i => i.Path).ToList();
                Store.State.Collection = Collected.Select(i => i.Path).ToList();
                throw;
            }
            Notify();
        }

        public CaptureItem Replace(CaptureItem item, string path)
        {
            int hanging = Items.IndexOf(item), collected = Collected.IndexOf(item);
            if (collected < 0) return null;
            var copy = new CaptureItem(path, item.Image);
            if (hanging >= 0) Items[hanging] = copy;
            Collected[collected] = copy;
            Reindex();
            try { Save(); }
            catch
            {
                if (hanging >= 0) Items[hanging] = item;
                Collected[collected] = item;
                Reindex();
                Store.State.Images = Items.Select(i => i.Path).ToList();
                Store.State.Collection = Collected.Select(i => i.Path).ToList();
                throw;
            }
            Notify();
            return copy;
        }

        public void Prune()
        {
            int removed = Items.RemoveAll(i => !File.Exists(i.Path));
            removed += Collected.RemoveAll(i => !File.Exists(i.Path));
            if (removed == 0) return;
            Reindex();
            Save();
            Notify();
        }

        public void Notify() { if (Changed != null) Changed(); }

        void Save()
        {
            Store.State.Images = Items.Select(i => i.Path).ToList();
            Store.State.Collection = Collected.Select(i => i.Path).ToList();
            Store.Save();
        }
    }
}
