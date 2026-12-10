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
