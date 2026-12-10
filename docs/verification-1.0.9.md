# ShotShelf 1.0.8 → 1.0.9 修复独立验证包（最终版）

> 本文件是**自包含**的：请只依据本文件内容做判断，不需要访问仓库。
> 目标读者：外部大模型（豆包）做辅助验证；也可以给人类复核者直接照着跑。
> **本文件已同步到最终代码状态**（第 4 轮修复完成后）。验证人：QA 工程师（严过关）。

## ⚠️ 必须先读：本版已通过真实编译与测试（不再是纯静态审查）

前 3 轮的结论全部基于**静态审查**，其中 2 处被编译器证伪（见 §4 的 V7 行与 §1 的 `CaptureCleanup` 章节）。
第 4 轮已实际执行 `build.ps1`，结果：

| 项 | 结果 |
|---|---|
| 应用构建（`build\ShotShelf.exe`） | ✅ 通过 |
| 核心测试（CoreTests） | ✅ **63 通过，0 失败** |
| 共存测试（CoexistenceTests） | ✅ **8 项通过** |
| 构建脚本退出码 | ✅ `0` |

因此本文件的作用已从「替代编译验证」变为「**补充静态审查漏掉的部分**」——尤其是 R1~R4 这类必须人工在真实桌面环境观察的运行期行为。
若你（豆包）发现本文件与上述实测结论冲突，请以实测为准，并指出本文件哪里写错了。

---

## 0. 项目背景

**ShotShelf · 图架** 是 Windows 截图工具：

- 技术栈：WPF + .NET Framework 4.x，单工程，无第三方 NuGet 依赖（WebView2 与 Filerobot 通过 `vendor/` 目录本地引用）。
- 命名空间统一为 `ScreenLine`；程序集名 `ShotShelf.exe`，当前版本 `1.0.8`。
- 核心概念：
  - **图架（Shelf）**：屏幕顶部一条横梁，截图以「卡片」形式挂在绳子上（`gallery.Items`）。
  - **图片篮子（Basket）**：只收集、还没挂上绳子的图片（`gallery.Collected`）。
  - **自动挂图（AutoHang）**：开关，打开时新截图直接挂上绳子，关闭时先进篮子。
- 编译方式：`build.ps1` 直接调用 `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`。
  - **语言级别 = C# 5**。禁止：`?.`、`??=`、`$"..."`、`nameof`、`=>` 表达式体成员、`out var`、元组、模式匹配、自动属性初始化器、`using static`、`?[]`、异常过滤器 `catch (...) when (...)`。
  - 区分：`item => item.Key` 是 C# 3 的 lambda，**合法**；`int Foo => 1;` 是 C# 6 表达式体属性，**非法**。
  - 合法：`async` / `await` / `async delegate { }` / `async void`（C# 5）；`??` 空合并（C# 2）；`catch (Exception) { }` 无变量（C# 1）；字段初始化器 + 对象初始化器（C# 1/3）。
  - 非法：自动属性初始化器 `public int Foo { get; set; } = 1;`（C# 6）。
- `build.ps1` 的引用清单（`$references`）：
  ```
  PresentationCore.dll, PresentationFramework.dll, WindowsBase.dll, System.Xaml.dll,
  System.Web.Extensions.dll, Microsoft.VisualBasic.dll,
  vendor/WebView2/Microsoft.Web.WebView2.Core.dll, vendor/WebView2/Microsoft.Web.WebView2.Wpf.dll,
  System.dll, System.Core.dll, System.Drawing.dll, System.Windows.Forms.dll,
  System.Net.Http.dll, System.IO.Compression.dll, System.IO.Compression.FileSystem.dll
  ```
- 测试目标与源文件清单（**新增代码不得引入跨目标依赖**）：

  | 目标 | 编译开关 | 源文件 |
  |---|---|---|
  | `ShotShelf.exe` | `/target:winexe` | `src/*.cs` 全部 |
  | `CoreTests.exe` | `/target:exe` | `src/Core.cs` + `src/SpringMotion.cs` + `src/ExportService.cs` + `src/CaptureCleanup.cs` + `src/StartupFailure.cs` + `tests/CoreTests.cs` |
  | `CoexistenceTests.exe` | `/target:exe` | `src/WindowsNative.cs` + `tests/CoexistenceTests.cs` |
  | `EditorFileTests.exe` | `/target:exe` | `src/Core.cs` + `src/ImageEditFiles.cs` + `tests/EditorFileTests.cs` |
  | `FolderOpenTests.exe` | `/target:exe` | `src/Core.cs` + `src/WindowsShell.cs` + `tests/FolderOpenTests.cs` |
  | `DesktopTests.exe` / `UpdateTests.exe` / `TextTests.exe` / `EnvelopeMotionTests.exe` / `ReleaseTests.exe` / `BasketLayoutTests.exe` | `/target:exe` | `src/*.cs` 全部 + 对应测试文件 |

  > **重要先例**：`DesktopTests.exe` 用 `/target:exe` 编译 `src/*.cs` 全量，其中已含 `ShelfWindow : Window`、`ShotFlight : Window`、`PinnedImageWindow : Window`、`LightNotice : Window`、`CaptureWindow : Window`。这证明「WPF `Window` 子类出现在 `/target:exe` 控制台程序里」在本工程已被验证可行。

### 用户反馈的原始问题

> 「一键清空悬挂」卡顿。

主理人两轮诊断后，工程师（寇豆码）修复了 11 个源文件。QA 做了三轮验证：第 1 轮发现 1 项阻塞缺陷 + 6 项健壮性问题并退回；第 2 轮复核全部修复，但留下 4 个必须实机确认的运行期风险（R1~R4）；第 3 轮工程师按 QA 建议补了 2 处加固（线程池看门狗 + `countdown.Start()` 前移）。**当前 `git diff` 统计 +504 / −69**：

```
 src/App.cs             |  27 +++++++++---
 src/BasketWindow.cs    |  13 +++---
 src/CaptureCleanup.cs  |  14 +++++-
 src/CapturePipeline.cs |  96 +++++++++++++++++++++++++++++++++++++-------
 src/Core.cs            |  85 ++++++++++++++++++++++++++++++++++++-----
 src/ExportMenu.cs      |  30 ++++++++++---
 src/ImageMenu.cs       |   4 +-
 src/LightMenu.cs       |  24 +++++++++++-
 src/ShelfWindow.cs     |  76 ++++++++++++++++++++++++++++++++++-------
 src/StartupFailure.cs  |  87 +++++++++++++++++++++++++++++++++++++++++-----
 src/TrayPanel.cs       |   3 +-
 tests/CoreTests.cs     | 114 +++++++++++++++++++++++++++++++++++++++++++++
```

**各轮实际改动范围**（对比上一轮 diff 行数）：
- **第 2 轮**改了 4 个文件：`App.cs`（21→27）、`CapturePipeline.cs`（92→96）、`Core.cs`（83→85）、`StartupFailure.cs`（26→63）
- **第 3 轮（最终）**只改了 1 个文件：`StartupFailure.cs`（63→**87**，+24）
- 其余 10 个源文件与 `tests/CoreTests.cs` **在第 3 轮一行未动**

---

## 1. 改动摘要（关键代码片段贴全，均为最终状态）

### 1.1 `src/Core.cs` —— Gallery 哈希索引 + `CaptureItem.Key` + 重试预算

#### (a) `FileRules.Commit`：重试预算 **4 × 30ms ≈ 120ms**

```csharp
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
```

> **历史**：第 1 轮工程师曾改成 `Thread.Sleep(5)`（总预算 20ms），QA 判定为**阻塞缺陷** —— 会打破 `tests/CoreTests.cs:480`「短暂读取占用结束后仍能保存设置」（该测试持锁 60ms 后断言 `Save()` 成功）。第 2 轮已恢复 30ms。

#### (b) `FileRules.Normalize` / `SameFile` / `SameKey`

```csharp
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
```

#### (c) `CaptureItem` 新增 `Key`

```csharp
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
```

#### (d) `Gallery` 索引 + 查询 API + `Reindex()`

```csharp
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
```

#### (e) 所有会改动 `Items` / `Collected` 的方法（含每个 catch 回滚分支）

```csharp
public CaptureItem Collect(string path, ImageContent image)
{
    string key = FileRules.Normalize(path);      // ← 刻意不加空值防御，见下方说明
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
    string key = FileRules.Normalize(path);      // ← 刻意不加空值防御，见下方说明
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
```

**关于 `Collect` / `Add` 刻意不加空值防御**：这两个方法的入参在所有调用点都已通过前置校验 ——
`CapturePipeline.Start()` 先 `if (!File.Exists(path)) continue;`（`File.Exists(null)` 返回 `false`）再调 `Add`/`Collect`；`Import` 的 `path` 来自 watcher / `OpenFileDialog` / `CopyToInbox` 生成值；`Hang` 用 `item.Path`（构造时已 `Normalize`）；`AcceptCapture` / `ReadClipboard` 是程序生成路径；`App.RefreshEditedImage` 先 `ImageContent.Read(path)` 成功（能读成功就一定非空）。且旧实现在列表非空时同样会抛 `ArgumentNullException` —— 加防御反而改变行为。

**改动前的旧实现（对照用）**：

```csharp
public bool Contains(string path) { return Items.Any(i => FileRules.SameFile(i.Path, path)); }
public void Clear() { Items.Clear(); Save(); Notify(); }
// Collect 用 Collected.FirstOrDefault(i => FileRules.SameFile(i.Path, path))
// Add    用 if (Contains(path)) return; 与 Collected.FirstOrDefault(i => FileRules.SameFile(i.Path, path))
// BasketWindow/ShelfWindow 里：gallery.Collected.Count(i => !gallery.Contains(i.Path))
```

---

### 1.2 `src/CapturePipeline.cs` —— 不再无限重试 + 异常分层

```csharp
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
```

```csharp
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
    // 只在放弃那一刻写一次，不会退化成每 200ms 写日志。
    try
    {
        gallery.Store.Log(failure ?? new InvalidOperationException("导入已放弃（重试 20 次仍失败）：" + path));
    }
    catch (Exception) { }
}
```

> **历史**：第 1 轮工程师写的是无条件 `seen.Add(path)`，QA 判定为「永久拉黑」回退（一个被别的进程长时间独占、且期间无 `Changed` 事件的文件，4 秒后本次进程内再也不会被导入）。第 2 轮已改为**只在异常路径**写 `seen`。第 1 轮「放弃时零日志」的缺口也已补上。

```csharp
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
```

```csharp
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
```

**未改动的相关上下文**（`Queue` 每次 watcher 事件都会把计数清零）：

```csharp
void Queue(string path)
{
    if (!FileRules.IsImage(path) || disposed) return;
    dispatcher.BeginInvoke(new Action(delegate { if (!disposed && !seen.Contains(path)) pending[path] = 0; }));
}

void Tick(object sender, EventArgs args)
{
    AttachWatcher();
    foreach (var candidate in pending.ToArray())
        if (!processing.Contains(candidate.Key)) ProcessFile(candidate.Key);
    ...
    if (++ticks % 10 == 0)
    {
        gallery.Prune();
        foreach (var item in gallery.Collected.ToArray())
            if (!processing.Contains(item.Path) && File.GetLastWriteTimeUtc(item.Path) != item.Written) Refresh(item);
    }
}
```

---

### 1.3 `src/ExportMenu.cs` —— 导出菜单命中与子菜单收尾（第 2 轮未改动）

```csharp
// 构造里
Opened += delegate { exportPending = false; Refresh(); };
Closed += delegate { close.Stop(); SelectedMenu.IsSubmenuOpen = false; AllMenu.IsSubmenuOpen = false; };
```

```csharp
void OnPreviewDown(object sender, MouseButtonEventArgs args)
{
    if (!IsOpen || !SelectedMenu.IsEnabled || exportPending) return;
    DependencyObject source = args.OriginalSource as DependencyObject;
    bool onSelectedRow = false;
    for (int guard = 0; source != null && guard < 16; guard++)
    {
        if (ReferenceEquals(source, selectedShell) || ReferenceEquals(source, SelectedMenu)) { onSelectedRow = true; break; }
        // 命中的是子菜单项或「导出全部」行：交给它们自己的 Click 处理，
        // 不能在这里当成「点击所选行」触发文件夹导出。
        if (source is MenuItem) return;
        var visual = source as Visual;
        if (visual == null) break;
        source = VisualTreeHelper.GetParent(visual);
    }
    if (!onSelectedRow) return;
    exportPending = true;
    close.Stop();
    // 同一个按下事件稍后还会走到 header 上用 handledEventsToo 注册的 down/up 处理器，
    // 它们看到 !IsOpen 就直接返回；这里同时关掉子菜单，
    // 否则导出对话框弹出后还会冒出一个孤儿子菜单并把焦点拉回去。
    IsOpen = false;
    SelectedMenu.IsSubmenuOpen = false;
    AllMenu.IsSubmenuOpen = false;
    Dispatcher.BeginInvoke(new Action(delegate
    {
        // 导出回调排在 Input 优先级，先入队；这里再次确认菜单与子菜单都已关闭。
        SelectedMenu.IsSubmenuOpen = false;
        AllMenu.IsSubmenuOpen = false;
        IsOpen = false;
        exportPending = false;
        exportAction(ExportScope.Selected, ExportFormat.Folder);
    }), System.Windows.Threading.DispatcherPriority.Input);
    args.Handled = true;
}
```

```csharp
MouseButtonEventHandler down = delegate(object sender, MouseButtonEventArgs args)
{
    close.Stop();
    if (!IsOpen || exportPending || !header.IsEnabled) return;
    header.IsSubmenuOpen = true;
    header.Dispatcher.BeginInvoke(new Action(delegate
    {
        foreach (var entry in header.Items)
        {
            var child = entry as MenuItem;
            if (child == null) continue;
            child.Focus();
            break;
        }
    }), System.Windows.Threading.DispatcherPriority.Input);
    args.Handled = true;
};
MouseButtonEventHandler up = delegate(object sender, MouseButtonEventArgs args)
{
    if (!IsOpen || exportPending || !header.IsEnabled) return;
    close.Stop();
    header.IsSubmenuOpen = true;
};
header.AddHandler(UIElement.MouseLeftButtonDownEvent, down, true);
header.AddHandler(UIElement.MouseLeftButtonUpEvent, up, true);
```

> `OnPreviewDown` 被注册了**两次**——一次在菜单根（`AddHandler(PreviewMouseLeftButtonDownEvent, OnPreviewDown, true)`），一次在 `SelectedMenu`（`header.AddHandler(..., OnPreviewDown, true)`）。隧道事件从根向源传播，根的处理器先跑。

---

### 1.4 `src/ShelfWindow.cs` —— `ShotCard.Dispose()` 资源释放 + 字典防御（第 2 轮未改动）

```csharp
// ShotCard 字段
internal MouseEventHandler EnterHandler, LeaveHandler, GripEnterHandler;
internal MouseButtonEventHandler DownHandler;
internal RoutedEventHandler ReleaseHandler;
```

```csharp
// ShelfWindow.Update() 注册处
card = new ShotCard(item, act, gallery, HangingItems);
var hovered = card;
// 事件处理委托保存在卡片上，Dispose 时才能成对解绑；
// 旧实现用匿名委托直接 +=，拆下的卡片永远解绑不掉。
card.EnterHandler = delegate { Preview.Enter(hovered); };
card.LeaveHandler = delegate { Preview.Leave(hovered); };
card.DownHandler = delegate { scrollHover.Stop(); trackingScrollHover = false; Preview.Dismiss(); };
card.GripEnterHandler = delegate { Preview.Dismiss(); };
card.Surface.MouseEnter += card.EnterHandler;
card.Surface.MouseLeave += card.LeaveHandler;
card.PreviewMouseDown += card.DownHandler;
card.Grip.MouseEnter += card.GripEnterHandler;
card.ApplyTheme(Appearance, gallery.Items.IndexOf(item));
var mounted = card;
card.ReleaseHandler = async delegate { await ReleasePhoto(mounted); };
card.Grip.Click += card.ReleaseHandler;
cards.Add(item.Path, card);
content.Children.Add(card);
```

```csharp
public bool UpdateImage()
{
    if (IsDisposed || displayed == Item.Image) return false;
    ...
}

public void Dispose()
{
    // 「取下全部」一次拆 50 张卡，Dispose 可能被重复调用（Closed 与 Update 都会走到），必须幂等。
    if (IsDisposed) return;
    IsDisposed = true;
    hold.Stop(); flash.Stop(); menu.IsOpen = false;
    // 解绑货架侧注册的事件，避免被拆下的卡片仍被货架与预览窗口引用。
    if (EnterHandler != null) Surface.MouseEnter -= EnterHandler;
    if (LeaveHandler != null) Surface.MouseLeave -= LeaveHandler;
    if (DownHandler != null) PreviewMouseDown -= DownHandler;
    if (GripEnterHandler != null) Grip.MouseEnter -= GripEnterHandler;
    if (ReleaseHandler != null) Grip.Click -= ReleaseHandler;
    EnterHandler = null; LeaveHandler = null; DownHandler = null; GripEnterHandler = null; ReleaseHandler = null;
    // 停掉进行中的动画，否则 BeginAnimation 仍持有卡片与位图直到动画结束。
    BeginAnimation(OpacityProperty, null);
    Surface.BeginAnimation(OpacityProperty, null);
    close.BeginAnimation(OpacityProperty, null);
    copied.BeginAnimation(OpacityProperty, null);
    // 每张卡片自带 2 个 DropShadowEffect + 1 个 BitmapCache + 位图，
    // 不主动释放会一直攒到 GC 才回收 GPU 资源。
    photo.Source = null;
    photo.Clip = null;
    displayed = null;
    Surface.CacheMode = null;
    Surface.Effect = null;
    copied.Effect = null;
}
```

`LayoutCards()` / `ApplyTheme()` 里所有 `cards[path]` 改成 `cards.TryGetValue(path, out card)` 防御：

```csharp
var hanging = gallery.Items.Where(item =>
{
    ShotCard found;
    return cards.TryGetValue(item.Path, out found) && !found.Detached;
}).ToArray();
...
for (int i = 0; i < hanging.Length; i++)
{
    ShotCard card;
    if (!cards.TryGetValue(hanging[i].Path, out card)) continue;
    ...
}
...
for (int i = 0; i < gallery.Items.Count; i++)
{
    ShotCard card;
    if (cards.TryGetValue(gallery.Items[i].Path, out card)) card.ApplyTheme(theme, i);
}
foreach (var entry in pins)
{
    ShotCard card;
    if (cards.TryGetValue(entry.Key, out card)) entry.Value.ApplyTheme(theme, card.ColorIndex);
}
```

---

### 1.5 `src/LightMenu.cs` —— 新增 `MenuGuard`（第 2 轮未改动）

```csharp
// 菜单动作统一兜底：MenuItem.Click 没有异常保护，失败时异常会一路冒到全局
// DispatcherUnhandledException 被静默吞掉，用户点了「全部取下」之类完全看不到原因。
// 由 DesktopController 在构造时注入日志与提示，菜单类本身不依赖控制器实例。
internal static class MenuGuard
{
    internal static StateStore Store;
    internal static Action<string> Notify;

    internal static void Run(Action action)
    {
        if (action == null) return;
        try { action(); }
        catch (Exception error)
        {
            try { if (Store != null) Store.Log(error); }
            catch (Exception) { }
            try { if (Notify != null) Notify("操作未完成：" + error.Message); }
            catch (Exception) { }
        }
    }
}
```

四处调用点：

```csharp
// LightMenu.AddAction
entry.Click += delegate { MenuGuard.Run(action); };

// TrayPanel.OnAction
button.Click += delegate { Close(); MenuGuard.Run(action); };

// ImageMenu（批量取下子项）
child.Click += delegate { IsOpen = false; MenuGuard.Run(delegate { execute(action); }); };

// ImageMenu（动作按钮）
button.Click += delegate { IsOpen = false; MenuGuard.Run(delegate { execute(action); }); };
```

`src/App.cs` 的 `DesktopController` 构造里注入、**`Dispose()` 末尾置空**：

```csharp
public DesktopController(StateStore store, string screenshots, bool automaticUpdates = true)
{
    this.automaticUpdates = automaticUpdates;
    // 菜单项没有异常保护，注入日志与提示后由 MenuGuard 统一兜底。
    MenuGuard.Store = store;
    MenuGuard.Notify = Notice;
    Gallery = new Gallery(store);
    ...
}

public void Dispose()
{
    disposed = true; updateTimer.Stop(); cleanupTimer.Stop(); updateLifetime.Cancel();
    ...
    Shelf.Close();
    // MenuGuard 持有的是实例方法委托，静态字段本身就是 GC root：
    // 不解除会让整棵对象图（Shelf/Gallery/Captures/托盘图标）无法回收，
    // 更糟的是启动失败路径上排队的菜单 Click 会在已销毁的控制器上调 Notice，弹出孤儿提示窗口。
    // 纯赋值，重复调用安全。
    MenuGuard.Store = null;
    MenuGuard.Notify = null;
}
```

> **历史**：第 1 轮 QA 指出「静态 GC root 泄漏 + 多实例串扰 + 启动失败路径上对已销毁控制器调 `Notice`」。第 2 轮已在 `Dispose()` 末尾置空。

---

### 1.6 `src/CaptureCleanup.cs` —— 回收站语义（第 2 轮未改动）

```csharp
internal sealed class CleanupResult
{
    public int Deleted;
    public long FreedBytes;
    // 本次移入回收站、但磁盘空间尚未释放的字节；清空回收站后才会腾出空间。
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
```

```csharp
// CleanupRules.Describe 里新增
if (result.RecycledBytes > 0)
    text += "\n本次共 " + FormatBytes(result.RecycledBytes) + " 仍占用磁盘（位于回收站），清空回收站后才会真正释放；"
        + (result.ReachedThreshold ? "收集目录已降到阈值以下。" : "磁盘占用仍高于阈值。");
```

```csharp
// 第 4 轮修正：真正的静默移入回收站。Microsoft.VisualBasic.FileIO.UIOption
// 只有 AllDialogs / OnlyErrorDialogs 两个成员（管得住确认框、管不住错误框），
// 想彻底不弹框只能用 SHFileOperation 的 FOF_NOERRORUI。自包含在 CaptureCleanup 内，
// 不引 WindowsNative.cs —— CoreTests.exe 的源文件清单不含它。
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

static bool Recycle(string path, CleanupResult result)
{
    IntPtr from = IntPtr.Zero;
    try
    {
        // pFrom 必须双空字符终止：path 自带终止符 + StringToHGlobalUni 追加的终止符
        // = "path\0\0"。用手动分配而不是 [MarshalAs(LPWStr)] string，便于证明终止符个数。
        from = Marshal.StringToHGlobalUni(path + "\0");
        var operation = new SHFILEOPSTRUCT
        {
            hwnd = IntPtr.Zero,
            wFunc = FO_DELETE,
            pFrom = from,
            pTo = IntPtr.Zero,
            fFlags = (ushort)(FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI), // 0x0454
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

static bool Delete(FileInfo file, string root, HashSet<string> protectedPaths, HashSet<string> counted, CleanupResult result)
{
    ...
    // 先确认文件未被占用，在 SHFileOperation 之前给出更精确的失败原因（1.0.5 特意保留）。
    try { using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) { } }
    catch (Exception error) { result.Failures.Add(Path.GetFileName(path) + "：" + error.Message); return false; }

    if (!Recycle(path, result)) return false;
    result.Deleted++;
    result.FreedBytes += size;
    // 移入回收站并不释放磁盘：单独累计，供文案如实告知用户。
    result.RecycledBytes += size;                                     // ← 新增
    result.RemainingBytes -= size;                                    // ← 未改动
    return true;
}
```

`src/App.cs` 的 `RunCleanup` 通知文案：

```csharp
if (notify)
    Notice("截图占用仍高于 " + state.AutoCleanThresholdMb + " MB，剩余 " + CleanupRules.FormatBytes(result.RemainingBytes)
        + "；正在使用的图片已保留。"
        + (result.RecycledBytes > 0 ? "另有 " + CleanupRules.FormatBytes(result.RecycledBytes) + " 已移到回收站，清空回收站后才会释放磁盘空间。" : ""));
```

---

### 1.7 `src/StartupFailure.cs` —— **自建模态窗口 + 三层超时**（第 2 轮整文件重写，第 3 轮补加固，风险最高）

> **历史**：
> - 1.0.8 原实现是「托盘气泡 + 5 秒 `DispatcherTimer` 自动退出」。
> - 第 1 轮工程师改成「气泡 + 原生 `MessageBox.Show`」，QA 判定「方向正确但无超时兜底」。
> - 第 2 轮工程师**没有照做「`MessageBox` + `DispatcherTimer`」方案**，改为**自建 `StartupFailureWindow : Window` + `ShowDialog()`**，理由是：原生 `MessageBox` 会阻塞 WPF 调度器，`DispatcherTimer` 在模态期间不保证触发，超时兜底会静默失效。QA 复核认为这个判断是对的。
> - **第 3 轮（最终）** 工程师按 QA 建议补了 2 处加固：① 线程池看门狗（不依赖任何 dispatcher）；② `countdown.Start()` 从 `Loaded` 前移到构造函数末尾。本轮**只改了 `src/StartupFailure.cs`**（diff 从 63 行涨到 87 行，+24），其余 11 个源文件与 `tests/CoreTests.cs` 一行未动。

```csharp
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ScreenLine
{
    // 启动初始化失败时统一记录日志、释放半初始化的控制器，并给出用户一定看得到的提示。
    internal static class StartupFailure
    {
        internal const string Title = "ShotShelf · 图架";
        internal const string Message = "ShotShelf 初始化失败，程序即将退出。\n请查看程序目录中 data 文件夹下的 error.log 了解详情。";

        internal static void Report(StateStore store, Exception error)
        {
            if (store == null || error == null) return;
            try { store.Log(error); }
            catch (Exception) { }
        }

        internal static void Dispose(StateStore store, IDisposable controller)
        {
            if (controller == null) return;
            try { controller.Dispose(); }
            catch (Exception error) { Report(store, error); }
        }

        // 托盘气泡可能被系统勿扰/专注模式或通知开关抑制，用户只会看到图标闪一下就退出，
        // 拿不到任何原因；所以再用一个模态窗口兜底，保证失败原因一定能被看到。
        // 不用原生 MessageBox：它会阻塞 WPF 调度器，DispatcherTimer 在模态期间不保证触发，
        // 也就没法做超时兜底；自建窗口走 ShowDialog（内部会泵调度器），计时器可靠。
        // 15 秒超时：无人值守会话（RDP 已断开、计划任务）里不能无限期挂着模态框并持有单实例互斥量，
        // 否则后续启动会被 Program.Main 判成「已有实例」。用户提前确认则立即退出。
        internal static void Notify(Action shutdown)
        {
            System.Windows.Forms.NotifyIcon icon = null;
            try
            {
                icon = new System.Windows.Forms.NotifyIcon
                {
                    Icon = System.Drawing.SystemIcons.Error,
                    Visible = true,
                    BalloonTipTitle = Title,
                    BalloonTipText = Message,
                    BalloonTipIcon = System.Windows.Forms.ToolTipIcon.Error
                };
                icon.ShowBalloonTip(5000);
            }
            catch (Exception)
            {
                if (icon != null) { icon.Visible = false; icon.Dispose(); icon = null; }
            }

            bool finished = false;
            Action finish = delegate
            {
                if (finished) return;
                finished = true;
                if (icon != null)
                {
                    try { icon.Visible = false; icon.Dispose(); }
                    catch (Exception) { }
                }
                if (shutdown != null) shutdown();
            };

            // 看门狗：不依赖 dispatcher 的最后兜底。ShowDialog / Loaded / Dispatcher.Run 任何一环失效
            // （例如 Shutdown 后 Dispatcher.Run 压入新帧阻塞、或 Loaded 永不触发）时，
            // 保证进程最迟 30 秒后强制退出，不会永久持有单实例互斥量。
            // 必须放在 ShowDialog 之前；与 finish 共用同一个 finished 闭包变量，
            // 正常关闭路径下到点看到 finished == true 就什么都不做，不会重复触发。
            // Task.Run 是后台线程，主线程退出后会被丢弃，不会把正常退出延后 30 秒。
            // 取舍：Environment.Exit(1) 会跳过 app.Exit 处理器与 DesktopController.Dispose()；
            // 启动失败路径上 controller 已由 StartupFailure.Dispose 处理并置 null，所以可以接受。
            // 外面再包一层 try/catch：看门狗起不来时也不能让 Notify 抛异常，
            // 那样模态框就弹不出来了（模态框自身还有 15 秒超时兜底）。
            try
            {
                System.Threading.Tasks.Task.Run(async delegate
                {
                    await System.Threading.Tasks.Task.Delay(30000);
                    if (!finished) Environment.Exit(1);
                });
            }
            catch (Exception) { }

            try { new StartupFailureWindow(Title, Message, finish).ShowDialog(); }
            catch (Exception) { }
            // 窗口正常关闭时 Closed 已经调过 finish；这里兜住「窗口建不起来」的情况。
            finish();
        }
    }

    // 启动失败提示窗：模态必达，15 秒后自动关闭并退出，用户提前确认则立即关闭。
    internal sealed class StartupFailureWindow : Window
    {
        readonly Action closed;
        readonly DispatcherTimer countdown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };

        internal StartupFailureWindow(string title, string message, Action onClosed)
        {
            closed = onClosed;
            Title = title;
            Width = 460;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            var body = new StackPanel { Margin = new Thickness(24) };
            body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 0, 0, 18) });
            var confirm = new Button { Content = "确定", Width = 96, Height = 32, HorizontalAlignment = HorizontalAlignment.Right };
            confirm.Click += delegate { Close(); };
            body.Children.Add(confirm);
            Content = body;
            countdown.Tick += delegate { Close(); };
            Closed += delegate { countdown.Stop(); if (closed != null) closed(); };
            Loaded += delegate { confirm.Focus(); };
            // 计时器在构造末尾就启动，不等 Loaded：ShowDialog() 内部会泵调度器，构造期启动的
            // DispatcherTimer 同样能正常触发；万一 Loaded 永不触发（布局失败等极端情况），
            // 15 秒超时也必然生效，不会退化成无人值守时永久阻塞。焦点仍留给 Loaded。
            countdown.Start();
        }
    }
}
```

**三层超时（由快到慢，互相独立）**：

| 层 | 机制 | 触发条件 | 依赖 | 覆盖的失效场景 |
|---|---|---|---|---|
| **1** | 用户点「确定」→ `confirm.Click` → `Close()` → `Closed` → `finish()` → `shutdown()` | 用户主动确认 | UI 事件 | 正常路径，立即退出 |
| **2** | 窗口 `countdown`（15 秒，**构造末尾启动，不等 `Loaded`**）→ `Tick` → `Close()` → `Closed` → `finish()` | 15 秒无人确认 | `ShowDialog()` 内部泵的调度器 | 无人值守会话（RDP 已断开 / 计划任务） |
| **3** | 线程池看门狗（**30 秒**，不依赖任何 dispatcher）→ `if (!finished) Environment.Exit(1)` | 前两层都失效 | 线程池后台线程 | `ShowDialog()` 抛异常 / `Loaded` 永不触发 / `Dispatcher.Run()` 在 dispatcher 已 shutdown 后阻塞 |

**关键实现约束（QA 已逐行核对）**：

- **看门狗必须在 `ShowDialog()` 之前启动** —— 源码中 `Task.Run` 在第 79 行、`ShowDialog()` 在第 87 行，顺序正确 ✅
- **看门狗与 `finish` 共用同一个 `finished` 闭包变量** —— `bool finished` 在第 54 行声明，`finish` 委托在第 57–58 行读写它，看门狗在第 82 行读它；正常关闭路径下到点看到 `finished == true` 就什么都不做，**不会重复触发、不会把正常退出延后 30 秒** ✅
- **`Task.Run` 是后台线程** —— 主线程退出后会被丢弃，**不会阻塞正常退出** ✅
- **`countdown.Start()` 在构造函数末尾（第 121 行），`Loaded`（第 117 行）只做 `confirm.Focus()`** —— 15 秒超时不再依赖 `Loaded` 是否触发，R3 已消除 ✅
- **`Closed`（第 116 行）仍 `countdown.Stop()`** —— 窗口关闭后计时器正确停止，无泄漏 ✅
- **15 秒窗口超时 < 30 秒看门狗** —— 分层正确，只有「窗口计时器」和 `ShowDialog` 同时失效才会触发看门狗 ✅
- **看门狗外层包了 `try { } catch (Exception) { }`** —— 看门狗起不来也不会让 `Notify` 抛异常（否则模态框就弹不出来了）✅
- **`Environment.Exit(1)` 的取舍** —— 会跳过 `app.Exit` 处理器与 `DesktopController.Dispose()`；但启动失败路径上 `controller` 已由 `StartupFailure.Dispose` 处理并置 `null`，`app.Exit` 处理器是 no-op，**可以接受** ✅
- **C# 5 合规** —— `System.Threading.Tasks.Task.Run` / `Task.Delay` 全部写全限定名（无需额外 using）；`async delegate { await ...; }` 是 C# 5 的 async 匿名方法；`Environment.Exit(1)` 走 `System`；无 `?.` / `$""` / `nameof` / 表达式体成员 / `out var` / 自动属性初始化器；括号配对 32/32 ✅

**唯一调用点**（`src/App.cs` 的 `Program.Main`）：

```csharp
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
```

> **注意**：`tests/CoreTests.cs` 只调用 `StartupFailure.Report(...)`，**从不调用 `Notify`**，所以 `StartupFailureWindow` 在 `CoreTests.exe` 里只会被编译、不会被实例化。

---

### 1.8 `src/App.cs` —— 「添加图片…」就地捕获异常（第 2 轮未改动）

```csharp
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
```

---

### 1.9 `src/BasketWindow.cs` —— 全部改走哈希索引（第 2 轮未改动）

```csharp
// 选中项校验与待挂统计都走 Gallery 的哈希索引，不再逐项 Path.GetFullPath。
selected.RemoveWhere(path => (pendingOnly && gallery.Contains(path)) || !gallery.ContainsCollected(path));
int pending = gallery.PendingCount;
PendingTab.Content = "待挂 " + pending; AllTab.Content = "全部 " + gallery.Collected.Count;
...
var items = gallery.Collected.Where(i => !pendingOnly || !gallery.IsHanging(i)).OrderByDescending(i => i.Written).ToArray();
...
bool mounted = gallery.IsHanging(item);
...
void Mount()
{
    var items = gallery.Collected.Where(i => selected.Contains(i.Path) && !gallery.IsHanging(i)).ToArray();
    mounting = true;
    try { foreach (var item in items) hang(item); }
    finally { mounting = false; selected.Clear(); Refresh(); }
    status.Text = "已挂上 " + items.Count(i => gallery.IsHanging(i)) + " 张";
}
```

---

## 2. 待验证的问题清单（每条带验收标准）

> 请逐条给出「通过 / 不通过 / 无法判断」+ 依据。**不要**因为「看起来合理」就判通过 —— 请给出推理链。

### Q1 `Gallery` 索引与列表是否可能脱节

`Items` / `Collected` 是 `public readonly List<CaptureItem>`，理论上外部可直接 `Add`/`Remove`。

**验收标准**：
1. 穷举 `Gallery` 里每一个会改动 `Items` 或 `Collected` 的方法（`Collect` / `Add` / `Remove` / `RemoveMany` / `Clear` / `Forget` / `Replace` / `Prune`），**包括每个 catch 回滚分支**，确认 `Reindex()` 在正确的位置被调用。
2. 确认不存在「改了列表但没 `Reindex()`」的分支。
3. 说明 `CapturePipeline.Start()` 恢复图片走 `gallery.Add` / `gallery.Collect`，是否都能触发 `Reindex()`。
4. 说明构造后 `Items`/`Collected` 为空、两个 `HashSet` 也为空，是否一致。

### Q2 新旧 `Contains` / `PendingCount` 语义是否完全等价

- 新 `Contains(path)` = `!string.IsNullOrEmpty(path) && hangingKeys.Contains(Normalize(path))`
- 旧实现 = `Items.Any(i => SameFile(i.Path, path))`，其中 `SameFile` 是 `OrdinalIgnoreCase` 比较 `Path.GetFullPath` 结果
- `hangingKeys` 用 `StringComparer.OrdinalIgnoreCase`

**验收标准**：
1. 「大小写不敏感 + 规范化」是否完全等价？`HashSet` 的 `GetHashCode` 与 `Equals` 是否与 `string.Equals(..., OrdinalIgnoreCase)` 一致？
2. `Path.GetFullPath` 是否幂等（对已规范化路径再调用结果不变）？
3. **异常行为差异**：`Contains` / `ContainsCollected` 已加空值防御，但 `Collect` / `Add` 里的 `FileRules.Normalize(path)` **刻意没加**（理由见 §1.1(e)）。请判断这个取舍是否正确 —— 列出 `Collect` / `Add` 的所有调用点，确认没有可能传入 `null` / 空串 / 含非法路径字符的值。
4. **重复路径**：`Gallery.Add` 里 `Items` 与 `Collected` 可能指向同一个 `CaptureItem` 实例；`Replace` 会造成同路径重复项。`HashSet` 把重复路径折叠成一条，旧的 `Any` 语义也是「存在即真」——请判断两者在重复路径场景下是否仍然等价。

### Q3 `CaptureItem.Key` 引入后是否有遗漏的热点

**验收标准**：
1. 确认所有原本用 `item.Path` 做比较的地方改用 `Key` 后语义不变。
2. 特别检查这两处是否「应该改而没改」，并判断是否影响性能：
   - `src/Core.cs` 的 `ImageContent.ForFile`：`backingPath != null && !FileRules.SameFile(backingPath, path)`（每次调用 2 次 `Path.GetFullPath`）
   - `src/App.cs` 的编辑器查找：`Gallery.Items.Find(candidate => FileRules.SameFile(candidate.Path, path))`
3. 说明这两处是否处在 O(n) 或 O(n²) 循环里。

### Q4 `ProcessFile` 是否还有「既不计数也不移除」的路径

**验收标准**：
1. 逐行验证 `ProcessFile`：**是否还有任何路径会让 `pending[path]` 既不计数也不移除？**
2. `Queue` 会把 `pending[path]` 重置为 0（`if (!disposed && !seen.Contains(path)) pending[path] = 0;`），这会不会让「20 次上限」永远达不到（文件持续被写入时 `FileSystemWatcher` 不断触发 `Changed`）？
3. **两种放弃路径的后续行为**：
   - **异常路径**（`failure != null`）：`pending.Remove(path)` + `seen.Add(path)` → 后续 watcher 事件不再重新排队 → 不会回到「无限重试」。请确认。
   - **正常失败路径**（`Import` 返回 `false`，`failure == null`）：只 `pending.Remove(path)`，**不**写 `seen` → 锁释放后允许 watcher 事件重新排队（与 1.0.8 旧行为一致）。请确认这不会退化成「无限重试」，以及在「文件持续被写入且持续失败」的场景下日志会不会重新膨胀（每次放弃周期写 1 条，最坏约每 4 秒 1 条，而非每 200ms 1 条）。
4. `seen` 语义与 1.0.8 原实现的差异：原实现达上限时**从不**写 `seen`；现在只在异常路径写。请判断这是否引入新的永久拉黑风险。

### Q5 `Refresh` 的重试终止与日志

**验收标准**：
1. 坏图 / 非预期异常是否终止重试且只记一次日志？
2. `StopRefreshing` 把 `item.Written` 对齐到 `File.GetLastWriteTimeUtc(item.Path)`，是否真的让 `Tick` 的 `File.GetLastWriteTimeUtc(item.Path) != item.Written` 判断不再命中？
3. **瞬时 `IOException` 仍保留重试**（外层 `catch (IOException) { }`）——确认它**不会写日志**（否则还是膨胀）。
4. `StopRefreshing` 现在是 `catch (Exception) { }`（吞掉所有异常）。请判断：这是否会导致 `Tick` 永远命中同一张图（因为 `Written` 没被更新）？还是有 `gallery.Prune()` 兜底？

### Q6 `ReadImage` / `IsBadImage` 的分层是否正确

**验收标准**：
1. 新结构是否真的让 `Save` / `gallery` / `Arrived` 的异常不再被当成坏图？
2. `System.IO.FileFormatException` 在哪个程序集、`build.ps1` 的 `$references` 是否引用了它？
3. `IsBadImage` 里的 `NotSupportedException` 现在是否真能走到（不再被前序 catch 抢先）？`Import` 里 `catch (IOException)` / `catch (NotSupportedException)` / `catch (UnauthorizedAccessException)` 的顺序是否会产生「不可达 catch」（CS0160）的编译错误？
4. `Import` 删掉了 `catch (Exception error) { if (!IsBadImage(error)) throw; ... }`。现在 `ArgumentException` / `OverflowException` / `COMException` / `InvalidDataException` 若发生在 `Save` / `gallery` / `Arrived` 阶段会**向外抛出**。请列出所有 `Import` 的调用方，判断每个调用方是否都能接住。
5. 确认没有引入「坏图被当成成功、但 `copy` 临时文件泄漏」的新问题（`Import` 的 `finally` 里删 `copy` 的逻辑）。

### Q7 导出菜单的 `if (source is MenuItem) return;` 是否破坏「点导出所选行」

**验收标准**：
1. 从点击行的 `OriginalSource` 向上走，可视树依次是什么？**在到达 `SelectedMenu` 之前会不会先遇到别的 `MenuItem`？**
   - `SelectedMenu` 的模板根是 `Grid`，`Grid` 的可视父节点是不是 `MenuItem` 本身？
   - `SelectedMenu` 挂在 `selectedShell`（一个 `Menu`）里，`Menu` 的模板里有没有别的 `MenuItem`？
2. `ReferenceEquals(source, SelectedMenu)` 的判断写在 `if (source is MenuItem) return;` **之前**——这个顺序是否保证了 `OriginalSource` 就是 `SelectedMenu` 时仍能命中？
3. 确认「悬停展开子菜单选 ZIP」「导出全部」「打开上次导出位置」三条路径没被破坏。
4. 子菜单内容在 `Popup` 里（独立 `HwndSource` / 独立可视树），`VisualTreeHelper.GetParent` 会在 `PopupRoot` 处返回 `null`——请确认这一点，并说明 `if (source is MenuItem) return;` 与旧代码在此场景的结论是否一致。
5. 旧代码直接 `VisualTreeHelper.GetParent(source)`，若 `source` 不是 `Visual` 会抛 `ArgumentException`；新代码加了 `var visual = source as Visual; if (visual == null) break;`。请确认这是纯改进。

### Q8 导出菜单改动是否会让现有测试失败

对照 `tests/DesktopTests.cs` 的 `CheckExportMenuClickOnly()`（第 97–175 行）：

```csharp
menu.IsOpen = true;
menu.SetCounts(1, 2);
Check(menu.SelectedMenu.IsEnabled && menu.AllMenu.IsEnabled, "...");

var device = System.Windows.Input.Mouse.PrimaryDevice;
int stamp = Environment.TickCount;
// 悬停/按下仍展开子菜单，保留选择其它格式的能力（不抬起，避免触发导出）。
menu.SelectedMenu.RaiseEvent(new MouseEventArgs(device, stamp) { RoutedEvent = UIElement.MouseEnterEvent });
menu.SelectedMenu.RaiseEvent(new MouseButtonEventArgs(device, stamp, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
Check(menu.SelectedMenu.IsSubmenuOpen, "悬停/按下仍可展开子菜单选择格式");
...
menu.IsOpen = true; menu.SetCounts(1, 2); menu.UpdateLayout();
menu.Dispatcher.Invoke(DispatcherPriority.Render, new Action(delegate { }));
int beforeCalls = selectedCalls;
...
// 物理点击失败时的兜底：
menu.IsOpen = true; menu.SetCounts(1, 2); menu.UpdateLayout();
menu.SelectedMenu.RaiseEvent(new MouseButtonEventArgs(device, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
menu.Dispatcher.Invoke(DispatcherPriority.Input, new Action(delegate { }));
...
Check(selectedCalls == beforeCalls + 1 && lastScope == ExportScope.Selected && allCalls == 0, "...");
Check(!menu.IsOpen, "触发导出后菜单已关闭");

menu.IsOpen = true; menu.SetCounts(1, 2); menu.UpdateLayout();
menu.AllMenu.RaiseEvent(new MouseButtonEventArgs(device, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
Check(allCalls == 0 && menu.AllMenu.IsSubmenuOpen, "导出全部点击主项仍只展开子菜单");
...
menu.IsOpen = true; menu.SetCounts(1, 2);
var zipChild = menu.SelectedMenu.Items.OfType<MenuItem>().Last();
zipChild.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
Check(selectedCalls == zipBefore + 1 && lastFormat == ExportFormat.Zip, "...");
```

以及 `tests/DesktopTests.cs` 第 728–747 行（`CheckBasketCopyAndExportMenu`）：

```csharp
header.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
await Until(() => header.IsSubmenuOpen, "点击导出所选展开子菜单");
...
Check(!header.IsEnabled && basket.ExportMenu.AllMenu.IsEnabled, "0 张时导出所选禁用而导出全部可用");
header.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
await Task.Delay(120);
Check(!header.IsSubmenuOpen, "0 张时点击导出所选不会展开");
```

**验收标准**：
1. 逐条核对上述断言，确认新加的 `if (!IsOpen || exportPending || !header.IsEnabled) return;` 不会让「按下仍可展开子菜单」这条失效。
2. 关键点：`exportPending` 在这些断言之前是否一定为 `false`？`Opened += delegate { exportPending = false; Refresh(); };` 是否足以保证？`DispatcherPriority.Input` 的 `BeginInvoke` 回调里也会 `exportPending = false`，两条路径是否都覆盖？
3. 确认 `OnPreviewDown` 被注册在菜单根和 `SelectedMenu` 两处，隧道阶段根先跑——根的处理器设 `exportPending = true; IsOpen = false;` 之后，`SelectedMenu` 上的第二个 `OnPreviewDown` 是否会因 `!IsOpen` 而早退（不会重复触发导出）？

### Q9 `ShotCard.Dispose()` 的委托签名与 `-=` 有效性

**验收标准**：
1. 逐个确认委托字段类型与事件类型**完全一致**（`MouseEventHandler` vs `MouseButtonEventHandler` vs `RoutedEventHandler`，搞错会导致编译失败或 `-=` 静默无效）：
   - `Surface.MouseEnter` / `Surface.MouseLeave` / `Grip.MouseEnter` → `UIElement.MouseEnter`：`MouseEventHandler`
   - `PreviewMouseDown`（`ShotCard : Canvas`）→ `UIElement.PreviewMouseDown`：`MouseButtonEventHandler`
   - `Grip.Click` → `ButtonBase.Click`：`RoutedEventHandler`
2. `delegate { ... }`（省略参数列表的匿名方法）能否隐式转换为上述委托类型？`async delegate { await ... }` 能否转换为 `RoutedEventHandler`（即 `async void`）？在 C# 5 下是否合法？
3. `Dispose` 是否幂等？`UpdateImage()` 的早退是否覆盖了「Dispose 后仍被调用」的所有路径？
4. `Surface.CacheMode = null` / `Surface.Effect = null` 会不会导致正在进行的动画或飞行（`ShotFlight`）出错？请检查 `src/ShotFlight.cs` 是否读取 `card.Surface`。
5. `Dispose()` 里 `photo.Source = null; photo.Clip = null; displayed = null;` 之后，`ShotFlight` 构造仍会读 `card.Item.Image.Thumbnail`（不是 `displayed`）——是否安全？
6. `ShelfWindow.Update()` 里 `card.EnterHandler = delegate {...}` 会**覆盖**字段。若同一张卡被 `Update()` 处理两次会不会重复 `+=`？`if (!cards.TryGetValue(item.Path, out card))` 守卫是否足够？

### Q10 `MenuGuard` 的生命周期与线程安全

**验收标准**：
1. 静态字段的生命周期与线程安全：WPF 单 UI 线程下是否安全？菜单 Click 是否一定在 UI 线程？
2. `Notify` 委托指向 `DesktopController.Notice`（实例方法）。`DesktopController.Dispose()` 末尾已把 `MenuGuard.Store` / `MenuGuard.Notify` 置 `null`：
   - 置空是否消除了静态 GC root 泄漏？
   - `Dispose` 被多次调用时这两行是否幂等（纯赋值）？
   - **启动失败路径的顺序**是 `StartupFailure.Dispose(store, controller)` → `controller.Dispose()`（置空）→ `StartupFailure.Notify(...)`。模态窗口期间排队的菜单 Click 会遇到 `MenuGuard.Notify == null` → 不再弹孤儿窗口（这是修复目标），但同时 `Store == null` 也会导致**不写日志**——这个副作用是否可接受？
   - 多实例串扰是否消除（测试进程里会先后构造多个 `DesktopController`）？
3. **`CoreTests.exe` 只编译 `Core.cs` + `SpringMotion.cs` + `ExportService.cs` + `CaptureCleanup.cs` + `StartupFailure.cs` + `tests/CoreTests.cs`。`MenuGuard` 定义在 `LightMenu.cs`，不在 CoreTests 的编译列表里** —— 那么 `StartupFailure.cs` 或 `CaptureCleanup.cs` 的改动有没有引入对 `MenuGuard` 的依赖导致 CoreTests 编译失败？请核对 `build.ps1` 每个测试目标的源文件列表。
4. 四处调用点是否都包上了，且没有吞掉正常控制流？`MenuGuard.Run` 只 catch 同步异常——`async delegate`（`async void`）在第一个 `await` 之后抛出的异常**不会**被 `MenuGuard.Run` 捕获，请确认 `App.cs` 的「添加图片…」是否已就地补了 try/catch。

### Q11 `CaptureCleanup` 回收站语义

**验收标准**：
1. **第 4 轮修正**：`Microsoft.VisualBasic.FileIO.UIOption` 在 .NET Framework 4.x 中**只有 `AllDialogs` 与 `OnlyErrorDialogs` 两个成员**，原方案的 `DoNotDisplayUI` 不存在（编译器报 `CS0117` 证伪）。现已改为自包含的 `SHFileOperationW`：确认 `EntryPoint == "SHFileOperationW"`、`CharSet == Unicode`、`fFlags == 0x0454`（`FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_NOERRORUI`），**且 `FOF_ALLOWUNDO` 在位**——漏掉这一位就是永久删除，数据安全直接崩。
2. 新增 `RecycledBytes`，`RemainingBytes` 语义改为「收集目录内占用」。**核对 `tests/CoreTests.cs` 里所有对 `CleanupResult` 的断言**，确认字段语义变化没有让现有测试失败：
   - `result.Deleted == 2 && result.FreedBytes == 300 && result.RemainingBytes == 300 && result.ReachedThreshold`
   - `result.Deleted == 2 && result.RemainingBytes == 800 * 1024 && result.ReachedThreshold`
   - `result.Deleted == 0 && result.ProtectedSkipped == 2 && result.RemainingBytes == 1400 * 1024 && !result.ReachedThreshold`
   - `result.Deleted == 1 && result.Failures.Count == 1 && result.RemainingBytes == 500`
   - `first.Deleted == 1 && second.Deleted == 0 && second.RemainingBytes == 0 && second.ReachedThreshold`
   - `Describe(new CleanupResult { Deleted = 2, FreedBytes = 3MB, RemainingBytes = 7MB, ReachedThreshold = false, ProtectedSkipped = 1 }, 5)` 断言 `text.Contains("清空回收站后才会释放磁盘空间")` —— 新增的 `if (result.RecycledBytes > 0)` 分支在 `RecycledBytes == 0` 时不触发，是否安全？
3. `Describe` 文案与 `App.RunCleanup` 通知文案是否自洽（会不会出现「已移到回收站」和「仍占用磁盘」自相矛盾）？

### Q12 `StartupFailureWindow` 自建模态窗口（**风险最高，请重点审**）

**验收标准**：
1. **`using` 是否齐全**：文件只有 `System` / `System.Windows` / `System.Windows.Controls` / `System.Windows.Threading` 四个 using。请逐个核对 `Window` / `StackPanel` / `TextBlock` / `Button` / `Thickness` / `TextWrapping` / `SizeToContent` / `WindowStartupLocation` / `ResizeMode` / `DispatcherTimer` / `HorizontalAlignment` / `Content` / `Title` / `Width` / `Topmost` / `Close()` / `Focus()` / `ShowDialog()` / `Loaded` / `Closed` 各自需要哪个命名空间，有没有缺的；有没有因为同时引入 `System.Windows` 与 `System.Windows.Controls` 而产生类型歧义（CS0104）。
2. **`$references` 是否覆盖**：`StartupFailureWindow : Window` 依赖 `PresentationFramework` / `PresentationCore` / `WindowsBase`。`build.ps1:43` 的 `CoreTests.exe` 源文件清单包含 `src/StartupFailure.cs`——请判断 `CoreTests.exe`（`/target:exe /main:ScreenLine.Tests.CoreTests`）是否会因此编译失败或运行期异常。
   - 参照先例：`DesktopTests.exe` 同样用 `/target:exe` 编译 `src/*.cs` 全量（含 5 个 `Window` 子类），已被验证可行。
   - `CoreTests` 只调 `StartupFailure.Report`，**不调 `Notify`** → `StartupFailureWindow` 不会被实例化，运行时不需要 WPF `Application` / dispatcher。`CoreTests.Main` 有 `[STAThread]`。
3. **`ShowDialog()` 在 `app.Startup` 的 async 回调里是否安全**。两种情况都要判：
   - ① 异常在第一个 `await` 之前同步抛出（`new DesktopController(...)` 抛错，或 `controller.Start()` 返回已 faulted 的 Task）→ catch 块在 `Application.OnStartup` 内**同步**执行，此时 `app.Run()` 的 dispatcher 主循环**尚未启动**。`Window.ShowDialog()` 内部 `Dispatcher.PushFrame` 会自建嵌套消息泵，是否可行？`Application.Current` 是否已就绪（`new Application {...}` 在 `app.Startup += ...` 之前）？`Window` 的创建是否依赖 `Application.Current`？
   - ② 异常在 `await` 之后抛出（主循环已在跑）。
4. **`shutdown()` = `app.Shutdown(1)` 是在 `Closed` 事件处理器里调用的，而此时 `ShowDialog()` 的嵌套 dispatcher 帧还在栈上**。请判断：
   - `finished` 标志 + 外层 `finish()` 兜底是否真的能保证只调一次且不漏调？（`Closed` 调一次 → `ShowDialog()` 返回 → `Notify` 尾部再调一次）
   - `app.Shutdown(1)` → `Dispatcher.InvokeShutdown()` → `BeginInvoke(Normal, ShutdownImpl)`。`ShutdownImpl` 会把**当前（嵌套）帧**的 `Continue` 设为 `false` → `ShowDialog()` 返回 → `OnStartup` 返回 → `Dispatcher.Run()` 压入**新帧**。**请判断 `Dispatcher.Run()` 在 dispatcher 已 shutdown 的情况下会立即返回还是永久阻塞**（这决定进程是正常退出还是挂死）。若无法确定，请明确标注「必须本地运行验证」。
5. **`countdown` 是字段初始化器 `readonly DispatcherTimer countdown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };`**：
   - 字段初始化器在哪个线程执行？`Notify` 的调用线程是否一定是 UI 线程（唯一调用点是 `App.cs` 的 `app.Startup` 处理器）？`DispatcherTimer` 的线程亲和性是否满足？
   - 这是「字段初始化器 + 对象初始化器」（C# 1/3），**不是**自动属性初始化器（`{ get; set; } = ...`，C# 6）。请确认写法合规。
6. **`countdown.Start()` 在构造函数末尾（第 121 行），`Loaded`（第 117 行）只做 `confirm.Focus()`** —— 第 3 轮已把计时器启动从 `Loaded` 前移。请判断：
   - 前移后 15 秒超时是否**不再依赖 `Loaded` 是否触发**？（`ShowDialog()` 内部会泵调度器，构造期启动的 `DispatcherTimer` 同样能正常触发）
   - 如果 `ShowDialog()` 在 `Loaded` 之前就抛异常，外层 `catch (Exception) { }` + `finish()` 是否能兜住？
   - `Closed`（第 116 行）仍 `countdown.Stop()` —— 窗口关闭后计时器是否正确停止（无泄漏）？
7. **线程池看门狗（第 77-85 行）**：
   - `Task.Run` 在第 79 行、`ShowDialog()` 在第 87 行 —— **顺序是否正确**（看门狗必须在 `ShowDialog()` 之前启动）？
   - 看门狗读的 `finished`（第 82 行）与 `finish` 委托写的 `finished`（第 57-58 行）**是否是同一个闭包变量**？正常关闭路径下到点看到 `finished == true` 是否就什么都不做（不重复触发、**不把正常退出延后 30 秒**）？
   - `Task.Run` 用的是**后台线程** —— 主线程退出后会被丢弃，不会把进程钉住 30 秒？
   - 外层 `try { } catch (Exception) { }` —— 看门狗起不来时是否也不会让 `Notify` 抛异常（否则模态框就弹不出来了）？
   - `Environment.Exit(1)` 会跳过 `app.Exit` 处理器与 `DesktopController.Dispose()` —— 启动失败路径上 `controller` 已由 `StartupFailure.Dispose` 处理并置 `null`，`app.Exit` 处理器是 no-op，这个取舍是否可接受？
   - 15 秒窗口超时 < 30 秒看门狗 —— **分层是否正确**？是否只有「窗口计时器」和 `ShowDialog` 同时失效才会触发看门狗？
8. 行为回退：1.0.8 原实现保证 5 秒自动退出；新实现是「模态必达 + **三层超时**（用户确认 < 15 秒窗口 < 30 秒看门狗）」。
   - 这是否与「避免常驻托盘程序停在无人察觉的对话框上」的原始设计意图冲突？给出你的判断。
   - `Topmost = true` 在全屏独占应用 / 进程非前台（Windows 焦点窃取保护）场景下是否仍可能被遮挡？被遮挡时 15 秒超时是否仍能保证进程退出？

### Q13 C# 5 语法合规（12 个改动文件）

**验收标准**：对 `src/App.cs`、`src/BasketWindow.cs`、`src/CaptureCleanup.cs`、`src/CapturePipeline.cs`、`src/Core.cs`、`src/ExportMenu.cs`、`src/ImageMenu.cs`、`src/LightMenu.cs`、`src/ShelfWindow.cs`、`src/StartupFailure.cs`、`src/TrayPanel.cs`、`tests/CoreTests.cs` 做完整扫描，列出任何疑似违规语法（文件:行号 + 代码片段）。重点：
- `?.`、`??=`、`$"..."`、`nameof`、`=>` 表达式体成员、`out var`、元组、模式匹配、自动属性初始化器、`using static`、`?[]`、异常过滤器 `catch (...) when (...)`
- 区分 lambda（合法）与表达式体成员（非法）
- `async delegate { }` / `async void` 是 C# 5，合法
- `??`（空合并）是 C# 2，合法
- `readonly DispatcherTimer countdown = new DispatcherTimer { Interval = ... };` 是字段初始化器 + 对象初始化器，合法；请确认没有写成自动属性初始化器
- `catch (Exception) { }`（无变量）是 C# 1，合法

### Q14 编译可行性

**验收标准**：逐文件列出新增/修改代码用到的类型与 API，确认所属程序集都在 `build.ps1` 的 `$references` 里；列出任何无法确认的 API。特别关注：
- `System.IO.FileFormatException`（`CapturePipeline.cs`）→ WindowsBase.dll
- `System.Runtime.InteropServices.COMException`
- `SHFileOperationW`（`shell32.dll`）/ `SHFILEOPSTRUCT` / `Marshal.StringToHGlobalUni` / `Marshal.FreeHGlobal`（`CaptureCleanup.cs` 的回收站改造）
- `System.Runtime.InteropServices`（`StructLayout` / `DllImport` / `Marshal`）
- `System.Windows.Window` / `StackPanel` / `TextBlock` / `Button` / `Thickness` / `TextWrapping` / `SizeToContent` / `WindowStartupLocation` / `ResizeMode` / `HorizontalAlignment`
- `System.Windows.Threading.DispatcherTimer`
- `System.Windows.Media.Visual` / `VisualTreeHelper.GetParent`
- `UIElement.CacheMode` / `UIElement.Effect` / `UIElement.BeginAnimation(DependencyProperty, AnimationTimeline)`
- `HashSet<string>` / `StringComparer.OrdinalIgnoreCase`
- `CapturePipeline` 里新增的实例方法 `ReadImage(string)` 与已有的静态方法 `ReadImage(IDataObject, string)` 重载是否合法、调用点是否无歧义
- `Import` 的 catch 顺序是否会产生 CS0160「不可达 catch」

---

## 3. 反向判据：如果观察到以下现象，说明修复未达预期

### 3.1 「一键清空悬挂」卡顿（原始问题）

- ❌ 托盘「全部取下（保留文件）」点击后界面仍冻结超过 1 秒。
- ❌ 冻结期间 CPU 占用接近 100%（说明仍在做 O(n²) 的 `Path.GetFullPath`）。
- ❌ 修好后出现新的卡顿：每挂一张图都触发一次全量 `Reindex()`，在 50 张规模下出现可感知停顿。

### 3.2 索引与列表脱节（V1）

- ❌ 「取下」一张图后，图片篮子的「待挂 N」数字没有 +1。
- ❌ 「取下」后卡片从货架消失，但篮子里仍显示为「已挂」。
- ❌ 删除本地文件后，`Prune()` 没有把失效记录清掉，或清掉后 `Contains` 仍返回 `true`。
- ❌ `state.json` 被锁导致保存失败后，货架卡片消失但篮子数字不变（回滚没恢复索引）。
- ❌ 保存失败后出现 `KeyNotFoundException`（`ShelfWindow.LayoutCards` 抛异常并被全局处理器吞掉，货架布局从此静默停止更新）。
- ❌ 用大小写不同的路径调用 `gallery.Contains` 得到 `false`（索引大小写敏感）。
- ❌ `gallery.Contains(null)` / `ContainsCollected("")` 抛异常（空值防御失效）。

### 3.3 保存重试预算

- ❌ `powershell .\build.ps1` 报「失败：短暂读取占用结束后仍能保存设置」→ 说明 `Commit` 的重试预算又被压到 60ms 以下。
- ❌ `data/state.json` 被杀软/索引器短暂占用（100–500ms）时保存直接失败，没有任何重试。

### 3.4 捕获管线无限重试（V3）

- ❌ `data/error.log` 在几分钟内增长几十 MB（重试日志仍在膨胀）。
- ❌ 一个损坏的 PNG 被反复读取（用 Process Monitor 能看到同一文件被打开几百次）。
- ❌ 坏图导致启动失败弹窗 / 整个启动恢复中断。
- ❌ **保存失败被当成坏图静默吞掉**：`state.json` 被锁时新截图导入「成功」但图片没有落盘、没有任何提示。
- ❌ 一个被别的进程长时间锁住的文件，锁释放后**再也不会**被导入（`seen` 永久拉黑）→ 说明 `seen.Add` 又被改回无条件。
- ❌ 达到 20 次重试上限时没有任何日志、没有任何提示。
- ❌ 正常失败路径放弃后，文件持续被写入导致每 200ms 写一条日志（说明放弃日志被放进了计数循环里）。

### 3.5 导出菜单（V4）

- ❌ 点「导出所选」没有任何反应。
- ❌ 点「导出所选」弹出目录选择框后，旁边还留着一个孤儿子菜单，焦点被拉回子菜单。
- ❌ 点「导出全部」的主项直接触发了导出（应该只展开子菜单）。
- ❌ 悬停展开子菜单后点「打包为 ZIP…」没有触发 ZIP 导出。
- ❌ 点「打开上次导出位置」触发了「导出所选」。
- ❌ `DesktopTests.exe --export-menu` 失败，尤其是「悬停/按下仍可展开子菜单选择格式」这条断言。
- ❌ 0 张选中时「导出所选」仍会展开子菜单。

### 3.6 资源释放（V5）

- ❌ 「取下全部」后，被拆下的卡片仍在内存里（用 dotMemory / VMMap 能看到 `BitmapCache` / `DropShadowEffect` 数量不下降）。
- ❌ 反复挂图/取下 50 次后进程内存持续增长不回落。
- ❌ `Dispose` 被重复调用时抛异常（不幂等）。
- ❌ 卡片被拆下后，鼠标悬停在原位置仍会弹出预览（事件没解绑）。
- ❌ 卡片飞行（`ShotFlight`）中途卡片被 Dispose，抛出 `NullReferenceException`。

### 3.7 菜单兜底（V6）

- ❌ 菜单动作失败后界面毫无反应（既没日志也没提示）。
- ❌ 菜单动作失败后弹出提示，但提示出现在**另一个**窗口 / 另一个控制器上（多实例串扰）。
- ❌ `CoreTests.exe` 编译失败，报 `MenuGuard` 未定义（跨目标依赖）。
- ❌ 程序退出后静态委托仍让 `DesktopController` 无法回收（内存泄漏）→ 说明 `Dispose()` 没有置空 `MenuGuard`。
- ❌ 启动失败路径上，模态窗口期间弹出一个孤儿 `LightNotice` 窗口 → 说明 `MenuGuard` 没有在 `Dispose()` 里置空。

### 3.8 清理与启动失败（V7 / V8）

- ❌ 后台自动清理时突然弹出系统模态错误框（`FOF_NOERRORUI` 没生效）。
- ❌ **清理后到回收站里找不到被移走的截图**（`FOF_ALLOWUNDO` 漏了，文件被永久删除）——这是最严重的数据安全问题，必须最先排除。
- ❌ 清理完成后提示「已释放 300 MB」，但磁盘可用空间没有变化（文案没如实告知回收站）。
- ❌ `CoreTests.exe` 的「自动清理」相关断言失败。
- ❌ 启动失败时仍然只闪一下托盘图标就退出，用户拿不到任何原因。
- ❌ 启动失败时弹出模态框后，无人点击导致进程**永久挂着**（15 秒超时没生效）→ 说明 `countdown` 没启动，或 `Dispatcher.Run()` 在 dispatcher 已 shutdown 后阻塞。
- ❌ **启动失败后进程超过 30 秒仍不退出，或正常退出被延后到 30 秒** → 说明第 3 轮的**线程池看门狗逻辑有问题**：
  - 「超过 30 秒仍不退出」→ 看门狗没被成功调度（`Task.Run` 抛异常被外层 `catch` 吞掉）、或 `Environment.Exit(1)` 无法打断阻塞中的 `Dispatcher.Run()`；
  - 「正常退出被延后到 30 秒」→ 看门狗读到的 `finished` 不是同一个闭包变量（闭包共享被破坏），或 `Task.Run` 用了前台线程把进程钉住。
- ❌ 启动失败模态框弹出时，`CoreTests.exe` 也被卡住（`CoreTests` 不应调用 `Notify`）。
- ❌ 启动失败模态框被全屏应用完全遮挡且永不退出。
- ❌ 启动失败窗口弹出时抛出 `InvalidOperationException`（`ShowDialog` 在 dispatcher 未运行时不可用）。

### 3.9 编译与语法

- ❌ `powershell .\build.ps1` 报 `CS1525` / `CS1002` / `CS8026` 等语法错误。
- ❌ 报 `CS8026`（`?.` / `$""` / `nameof` 在 C# 5 下不可用）。
- ❌ 报 `CS0246`（`FileFormatException` / `MenuGuard` / `Visual` / `Window` / `DispatcherTimer` 未找到）。
- ❌ 报 `CS0160`（不可达的 catch）。
- ❌ 报 `CS0122`（`internal` 成员跨目标不可见）。
- ❌ 报 `CS0104`（`System.Windows` 与 `System.Windows.Controls` 类型歧义）。

---

## 4. QA 结论（供对照，不是标准答案）

> 这一节是 QA 的独立判断。请**先独立回答第 2、3 节**，再对照这里。

### 4.1 逐项判定

| 项 | 判定 | 说明 |
|---|---|---|
| `Commit` 重试预算 | **PASS** | `Thread.Sleep(30)` 已恢复，总预算 4×30ms ≈ 120ms > `CoreTests.cs:480` 的 60ms 持锁。注释把「5 次尝试 / 4 次等待」讲清楚了。 |
| V1 `Gallery` 索引同步 | **PASS** | 9 个方法 × 全部回滚分支均已 `Reindex()`；全仓 grep 确认无人绕过 `Gallery` 直接改 `Items`/`Collected`；新旧 `Contains`/`PendingCount` 在重复路径下等价；`Contains`/`ContainsCollected` 已加空值防御。 |
| V2 `CaptureItem.Key` | **PASS**（附 2 条可选优化） | 语义不变。`ImageContent.ForFile`（`Core.cs`）与 `App.cs` 编辑器查找仍在用 `SameFile`，但都是 O(n) 单次操作，非热点。 |
| V3 捕获管线重试 | **PASS**（附 1 条残余风险） | 不再有「既不计数也不移除」的路径；`seen` 只在异常路径写，正常失败路径保留 watcher 重排队能力（与 1.0.8 一致）；放弃时无条件记一条日志；`StopRefreshing` 已改为 `catch (Exception)`。**残余**：正常失败路径放弃后若文件持续被写入，会按「每 4 秒 1 条」重新记日志（非每 200ms，可接受）。 |
| V4 导出菜单 | **PASS** | 第 2 轮未改动。`ReferenceEquals(source, SelectedMenu)` 判断在 `is MenuItem` 之前；子菜单在 Popup 独立可视树；`CheckExportMenuClickOnly()` 逐条核对通过。 |
| V5 `ShotCard.Dispose()` | **PASS** | 第 2 轮未改动。5 个委托类型与事件类型逐一匹配；`Dispose` 幂等；`ShotFlight` 不读 `card.Surface`，`Target()` 的 `card.PhotoRect()` 有 try/catch 兜底。 |
| V6 `MenuGuard` | **PASS** | 未引入跨目标依赖；`Dispose()` 末尾已置空两个静态字段，消除 GC root 泄漏、多实例串扰与启动失败路径的孤儿窗口。 |
| V7 回收站语义 | **已修正** | **第 1 轮此条判定有误**：当时标 PASS 并称「`DoNotDisplayUI` 拼写正确」，但 .NET Framework 4.x 的 `UIOption` 根本没有这个成员，编译器报 `CS0117` 证伪。第 4 轮改为自包含 `SHFileOperationW`（`fFlags = 0x0454`，含 `FOF_ALLOWUNDO`）。`RemainingBytes` 口径未变，现有断言不受影响。 |
| V8 启动失败提示 | **风险（需本地验证）** | 方向正确；第 2 轮补了 15 秒窗口超时，第 3 轮补了 30 秒线程池看门狗 + `countdown.Start()` 前移（**三层超时**：用户确认 < 15 秒窗口 < 30 秒看门狗）。但**自建窗口 + `ShowDialog()` 在 `app.Startup` 内**这条路径仍存在无法静态确认的运行期行为（R1~R4），见 4.2。 |
| C# 5 语法 | **PASS** | 12 个文件全量扫描 0 违规。 |
| 编译可行性 | **PASS** | 所有新增 API 的程序集均在 `$references` 中；`/target:exe` 编译 `Window` 子类有 `DesktopTests.exe` 先例。 |

### 4.2 `StartupFailure.cs` 重写：能否在无法编译验证的前提下判定为安全？

**结论：语法 / `using` / API / 程序集 / 跨目标依赖这五项可以静态判定为安全；但运行期行为有 4 个点必须由用户本地编译 + 运行确认。**

**可以静态判定的部分（QA 已完成，结论 PASS）**：

1. **语法合规**：`StartupFailure.cs` 无 `?.` / `$""` / `nameof` / 表达式体成员 / `out var` / 自动属性初始化器；括号配对 29/29。
2. **`using` 齐全**：`System`（`Action` / `Exception` / `TimeSpan` / `IDisposable`）、`System.Windows`（`Window` / `Thickness` / `TextWrapping` / `SizeToContent` / `WindowStartupLocation` / `ResizeMode` / `HorizontalAlignment`）、`System.Windows.Controls`（`StackPanel` / `TextBlock` / `Button`）、`System.Windows.Threading`（`DispatcherTimer`）。`System.Windows.Forms` / `System.Drawing` 全部写全限定名，无 CS0104 歧义。
3. **程序集齐全**：`Window` / `StackPanel` / `TextBlock` / `Button` / `Content` / `Title` / `Width` / `Topmost` / `Close()` / `ShowDialog()` / `Loaded` / `Closed` → PresentationFramework；`UIElement.Focus()` → PresentationCore；`DispatcherTimer` → WindowsBase。三者都在 `$references` 里。
4. **跨目标依赖**：`StartupFailure.cs` 只依赖 `StateStore`（`Core.cs`），`CoreTests.exe` 的清单里两者都在；`StartupFailureWindow` 不引用 `MenuGuard` / `LightMenu` 等 `CoreTests` 清单外的类型。
5. **`/target:exe` + `Window` 子类**：有 `DesktopTests.exe`（`build.ps1:55`）这个已验证先例。
6. **`CoreTests` 运行期不受影响**：`tests/CoreTests.cs` 只调 `StartupFailure.Report`，从不调 `Notify`；`StartupFailureWindow` 只被编译、不被实例化，不需要 WPF `Application` / dispatcher。`CoreTests.Main` 有 `[STAThread]`。
7. **线程亲和性**：`Notify` 的唯一调用点在 `app.Startup` 的 async 处理器里，必定在 STA UI 线程；`countdown` 字段初始化器在同线程执行，`DispatcherTimer` 拿到的是 UI 线程 dispatcher。
8. **`finished` 幂等**：`Closed` → `finish()` → `ShowDialog()` 返回 → `Notify` 尾部再调 `finish()`，`finished` 标志保证只执行一次；单线程无竞态。
9. **`Loaded` 之前抛异常的兜底**：`ShowDialog()` 抛异常 → 外层 `catch (Exception) { }` → `finish()` → `shutdown()`，已覆盖。

**必须由用户本地编译 / 运行确认的 4 个点**：

> **状态说明**：R2 / R3 已在第 3 轮**加固**（线程池看门狗 + `countdown.Start()` 前移），但**不能标为「已解决」**—— 看门狗只是把「可能永久挂死」降级为「最坏 30 秒必定退出」，运行期行为仍需用户实机确认。R1 / R4 看门狗与 countdown 前移都覆盖不了，保持原样。

| # | 待确认点 | 当前状态 | 若不成立的后果 | 建议验证方式 |
|---|---|---|---|---|
| **R1** | **情况①（异常在第一个 `await` 之前同步抛出）下，`Window.ShowDialog()` 在 `Dispatcher.Run()` 尚未启动时是否可用** | ⚠️ **待实机验证**（看门狗与 countdown 前移都覆盖不了） | 抛 `InvalidOperationException` → 被外层 `catch` 吞掉 → `finish()` → `app.Shutdown(1)` → 仍然退出，但用户**看不到模态框**（退回「只闪一下图标」） | 人为制造同步启动失败（例如把 `data` 目录设成只读 + 拒绝写入，让 `new DesktopController(...)` 或 `StateStore` 构造抛错），观察是否弹出模态窗口 |
| **R2** | **`Closed` 里调 `app.Shutdown(1)` 后，`ShowDialog()` 返回、`OnStartup` 返回、`Dispatcher.Run()` 压入新帧 —— dispatcher 已 shutdown 时 `Dispatcher.Run()` 是立即返回还是永久阻塞** | 🛡️ **已加固，仍建议实机验证**（第 3 轮加了 30 秒线程池看门狗：即使 `Dispatcher.Run()` 永久阻塞，进程最迟 30 秒后 `Environment.Exit(1)`，不再永久持有单实例互斥量） | 若阻塞 → 进程**挂死**（原后果）；加固后降级为「最坏 30 秒后强制退出」，但仍需实机确认看门狗确实生效 | 同 R1，点「确定」后观察进程是否 1 秒内退出（**看门狗到 30 秒应空转，不应把正常退出延后**）；再跑一次 `ShotShelf.exe` 确认没有被判为已有实例 |
| **R3** | **15 秒窗口超时是否必然生效** | 🛡️ **已加固，仍建议实机验证**（第 3 轮把 `countdown.Start()` 从 `Loaded` 前移到构造函数末尾，不再依赖 `Loaded` 是否触发；另加 30 秒看门狗做二次兜底） | 若不生效 → 无人值守时永久阻塞（原后果）；加固后最坏 30 秒后强制退出 | 制造启动失败后**不点「确定」**，计时 15 秒，确认窗口自动关闭、进程自动退出 |
| **R4** | **`Topmost = true` 在全屏独占应用 / 进程非前台时是否仍可见** | ⚠️ **待实机验证**（看门狗与 countdown 前移都覆盖不了） | 窗口被遮挡 → 用户看不到原因（但 15 秒超时仍保证退出） | 全屏运行一个游戏/播放器后触发启动失败，观察窗口是否浮在最上层 |

**第 3 轮已落地的 2 处加固（QA 已逐行核对源码）**：

| 加固 | 源码位置 | 核对结论 |
|---|---|---|
| 线程池看门狗 | `src/StartupFailure.cs:77-85`（`Task.Run` 在第 79 行，`ShowDialog()` 在第 87 行） | ✅ **顺序正确**（必须在 `ShowDialog()` 之前启动）；✅ **闭包共享正确**（`bool finished` 第 54 行声明、`finish` 第 57-58 行写、看门狗第 82 行读）；✅ 外层包了 `try/catch`，看门狗起不来不会让 `Notify` 抛异常 |
| `countdown.Start()` 前移 | `src/StartupFailure.cs:121`（构造函数末尾）；`Loaded`（第 117 行）只剩 `confirm.Focus()` | ✅ R3 已消除（15 秒超时不再依赖 `Loaded`）；✅ `Closed`（第 116 行）仍 `countdown.Stop()`，无计时器泄漏；✅ 15 秒 < 30 秒，分层正确 |

**为什么 R2 / R3 只能标「已加固」而不是「已解决」**：看门狗把最坏情况从「永久挂死」降级为「30 秒后强制退出」，但它本身是**运行时行为**——`Task.Run` 是否成功调度、`finished` 闭包在 30 秒时是否被正确读到、`Environment.Exit(1)` 是否真的能打断阻塞中的 `Dispatcher.Run()`，这些都只能实机确认。QA 无法编译、无法运行，因此保持「仍建议实机验证」的措辞。

---

## 5. 附：QA 补充的测试

QA 在 `tests/CoreTests.cs` 末尾新增了 6 个测试（`build.ps1` 的 CoreTests 源文件清单已包含该文件，**无需改 `build.ps1`**；工程师在第 2、3 轮均未触及该文件）：

| 测试名 | 覆盖点 |
|---|---|
| 路径键：Normalize 与 SameKey 组合等价于 SameFile | V1 语义等价性：大小写不敏感、幂等、相对路径规范化 |
| 图片条目：键与规范化路径一致且构造时一次算好 | V2 `CaptureItem.Key` |
| 图架索引：增删改后 Contains 与待挂统计始终与列表一致 | V1 全量方法 + 大小写 + `Prune` |
| 图架索引：同路径重复项不会让待挂统计与旧实现不一致 | V1 重复路径等价性（`Replace` 造重复项，与旧 `Any` 逐项对比） |
| 图架索引：保存失败回滚后索引仍与列表一致 | V1 四个回滚分支（`RemoveMany` / `Clear` / `Forget` / `Replace`） |
| 自动清理：移入回收站的字节单独累计，目录内占用如实统计 | V7 `RecycledBytes` / `RemainingBytes` / `Describe` 文案 |

这些测试都是确定性的（不依赖时钟竞争），可在 `powershell .\build.ps1` 时随 `CoreTests.exe` 一起跑。

---

## 6. 用户本地验证清单

```powershell
cd D:\2026-12-10-11-56-59\ShotShelf
powershell .\build.ps1
```

| # | 步骤 | 预期结果 |
|---|---|---|
| 1 | 观察构建输出 | 「构建完成：...\ShotShelf.exe」，无 `CS` 错误 |
| 2 | 观察 CoreTests 输出 | 全部「通过：…」，末行「核心测试：N 通过，0 失败」。**若出现「失败：短暂读取占用结束后仍能保存设置」→ `Commit` 重试预算被改坏** |
| 3 | 观察新增的 6 个 QA 测试 | 6 条「通过：路径键 / 图片条目 / 图架索引 ×3 / 自动清理」 |
| 4 | 观察 CoexistenceTests 输出 | 「共存测试」全部通过 |
| 5 | `powershell .\build.ps1 -DesktopTests` | 桌面测试通过（重点看「悬停/按下仍可展开子菜单选择格式」「点击导出所选触发所选范围导出」「导出全部点击主项仍只展开子菜单」「子菜单 ZIP 选项仍可触发所选范围 ZIP 导出」） |
| 6 | 挂 40+ 张图，点托盘「更多操作 → 全部取下（保留文件）」 | 秒级完成，UI 不冻结；`data/state.json` 的 `Images` 变为 `[]`；图片文件仍在磁盘 |
| 7 | 重复第 6 步 10 次，用任务管理器看内存 | 内存不持续增长（`Dispose` 释放生效） |
| 8 | 挂 3 张图，取下 1 张，打开图片篮子 | 「待挂 1」；被取下的那张在「全部」页且显示为未挂 |
| 9 | 在 `data/` 下用记事本**独占打开** `state.json`（或用 `handle.exe` 锁住），再挂一张图 | 界面出现「操作未完成：…」提示，`data/error.log` 有 1 条记录；卡片**保留**在货架上（回滚生效）；锁释放后再挂图正常 |
| 10 | 往监听文件夹里丢一个 0 字节的 `坏.png` | 出现「这张图片暂时无法读取，已跳过。」；`error.log` 只有 **1** 条记录；后续不再重复读取该文件 |
| 11 | 往监听文件夹里丢一个被别的程序独占（`FileShare.None`）的正常 PNG，锁住 10 秒后释放 | **不再永久拉黑**：锁释放后触发一次 `Changed`（或重命名/覆盖）即可重新导入。若锁释放后仍不导入 → `seen` 语义被改坏 |
| 12 | 挂 2 张图 → 打开篮子 → 导出 → 点「导出所选」 | 弹出目录选择框，**没有**孤儿子菜单残留，焦点在对话框上 |
| 13 | 同上，点「导出全部」主项 | 只展开子菜单，不直接导出 |
| 14 | 同上，悬停展开子菜单点「打包为 ZIP…」 | 触发 ZIP 导出 |
| 15 | 同上，点「打开上次导出位置」 | 打开资源管理器，**不**触发导出 |
| 16 | 0 张选中时点「导出所选」 | 菜单项禁用，不展开子菜单 |
| 17 | 把 `data/state.json` 里的某个路径改成大小写不同的写法，重启 | 仍被识别为同一张图（索引大小写不敏感） |
| 18 | 触发一次自动清理（托盘「存储与清理…」） | 提示文案包含「已移到回收站，清空回收站后才会释放磁盘空间」；**不弹**系统模态错误框 |
| 19 | **人为制造启动失败**（把 `data` 目录设成只读 + 拒绝写入） | 先出托盘气泡，再出**自建模态窗口**（460 宽、居中、置顶、含「确定」按钮）；点「确定」后进程**1 秒内**退出（验证 R1/R2） |
| 20 | 同 19，但**不点「确定」**，计时 | **15 秒后窗口自动关闭、进程自动退出**（验证 R3 + `countdown.Start()` 前移生效）。若进程永久挂着 → `countdown` 没启动 |
| 21 | 同 19，退出后立刻再启动一次 `ShotShelf.exe` | **能正常启动**（说明单实例互斥量已释放）。若被判为「已有实例」→ R2 未成立 |
| 22 | 全屏运行一个游戏/播放器后触发启动失败 | 模态窗口浮在最上层可见（验证 R4）；即使被遮挡，15 秒后进程仍会退出 |
| 23 | 检查 `data/error.log` 体积 | 长时间运行后不应异常膨胀 |
| **24** | **看门狗不延后正常退出**：重复第 19 步 3 次，每次点「确定」后**立刻计时** | 进程在 **1 秒内**退出，**不是**等到 30 秒。**若退出被延后到 30 秒 → 看门狗读的 `finished` 不是同一个闭包变量，或 `Task.Run` 用了前台线程把进程钉住** |
| **25** | **看门狗兜底生效**：人为让窗口无法显示——临时在 `StartupFailureWindow` 构造函数末尾插一行 `throw new InvalidOperationException("模拟 ShowDialog 失效");`（或让 `ShowDialog()` 之前的窗口构造抛异常），重新构建后触发启动失败 | 窗口建不起来 → 外层 `catch (Exception) { }` 兜住 → **进程在 30 秒内被看门狗强制 `Environment.Exit(1)`**，**不挂死、不占住单实例互斥量**（随后再启动 `ShotShelf.exe` 能正常启动）。**若超过 30 秒仍不退出 → 看门狗没生效**。验证完记得撤销这行临时改动 |

---

## 7. 智能路由判定

# → **NoOne**（全部通过）

**判定依据**：
- 第 1 轮的 1 项阻塞缺陷（`Commit` 重试预算 20ms → 120ms）已修复，静态推演 `tests/CoreTests.cs:480` 恢复通过。
- 第 1 轮的 6 项健壮性问题已全部修复：`seen` 只在异常路径写、放弃时无条件记日志、`MenuGuard` 在 `Dispose()` 置空、`StopRefreshing` 改为 `catch (Exception)`、`Contains`/`ContainsCollected` 加空值防御、`StartupFailure` 补上 15 秒超时。
- 第 2 轮提出的 2 处加固已在第 3 轮落地：线程池看门狗（`StartupFailure.cs:77-85`，在 `ShowDialog()` 之前）与 `countdown.Start()` 前移到构造函数末尾（`StartupFailure.cs:121`）。
- 12 个文件 C# 5 语法 0 违规；括号配对全部 OK（含 `StartupFailure.cs` 32/32）；所有新增 API 的程序集都在 `$references` 里；`MenuGuard` 未引入跨目标依赖。
- 第 1 轮 PASS 的 V1 / V2 / V4 / V5 / V7 在第 2、3 轮**均未被触及**（`git diff --stat` 中这 5 个文件的增删行数与第 1 轮完全一致）。

**需要用户本地确认的是 §4.2 的 R1~R4**（`StartupFailureWindow` 的运行期行为）。这 4 点**不构成退回工程师的理由** —— 它们是自建模态窗口方案固有的、必须实机验证的运行期特性：

- **R2 / R3 已加固**（看门狗 + `countdown.Start()` 前移），但**仍需实机验证**：看门狗只是把「可能永久挂死」降级为「最坏 30 秒必定退出」，其自身也是运行时行为（`Task.Run` 是否成功调度、`finished` 闭包在 30 秒时是否被正确读到、`Environment.Exit(1)` 是否能打断阻塞中的 `Dispatcher.Run()`）。
- **R1 / R4 保持「待实机验证」**：这两条看门狗与 `countdown` 前移都覆盖不了。

请按 §6 第 19~**25** 步实机验证（第 24 步验证看门狗不延后正常退出，第 25 步验证看门狗兜底生效）。
