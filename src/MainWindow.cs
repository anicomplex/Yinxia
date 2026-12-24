// 主窗口：解锁、列表、隐藏和打开、退出。外观在 ui.xaml 和 Look.cs，设置页在 Settings.cs，真正动文件的代码在 Engine.cs。
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Ui = Wpf.Ui.Controls;

namespace HideBox
{
    internal sealed partial class MainWindow
    {
        public readonly Window Window;

        readonly SecretBox pass1, pass2, oldPass, newPass1, newPass2;
        readonly Dialog card, sheet;                // 对话框；生成密码和打印预览单独一层，能盖在对话框上面
        readonly BoxLogo lockLogo = new BoxLogo(76, true), addLogo = new BoxLogo(102, false), emptyLogo = new BoxLogo(104, true), dropLogo = new BoxLogo(112, true);
        readonly ObservableCollection<Row> rows = new ObservableCollection<Row>();
        readonly DispatcherTimer settle = new DispatcherTimer();
        Session session;                    // 正在用的空间，null 表示锁着
        Session outer;                      // 正在布置伪装空间时，真实空间在这里等着
        List<string> asks;                  // 右键菜单、拖放、命令行传来的请求，格式见 Program.Parse
        string view;                        // 现在显示的是哪一页
        int wrong;                          // 连续输错了几次密码
        bool creating, busy, leaving, ending, closeLater;
        bool guarded, free;                 // 有没有要密码的、不用密码的保险箱
        Op working;                         // 正在后台做的操作
        Task job;

        public MainWindow(Application app, List<string> asks)
        {
            this.asks = asks;
            Look.Load();
            Maker.Load(Encoding.UTF8.GetString(Program.Resource("words.txt")));
            Wpf.Ui.Markup.ThemesDictionary theme = new Wpf.Ui.Markup.ThemesDictionary();
            theme.Theme = Look.Theme();
            app.Resources.MergedDictionaries.Add(theme);
            app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
            using (MemoryStream m = new MemoryStream(Program.Resource("ui.xaml"))) Window = (Window)XamlReader.Load(m);
            app.MainWindow = Window;

            Window.Icon = BitmapFrame.Create(new MemoryStream(Program.Resource("icon.ico")), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Get<ContentControl>("BarLogo").Content = new BoxLogo(16, true);
            Window.TaskbarItemInfo = new TaskbarItemInfo();
            Get<ContentControl>("LockLogo").Content = lockLogo;
            Get<ContentControl>("AddLogo").Content = addLogo;
            Get<ContentControl>("EmptyLogo").Content = emptyLogo;
            Get<ContentControl>("DropLogo").Content = dropLogo;
            Get<ItemsControl>("List").ItemsSource = rows;

            Action<bool> moved = delegate (bool opened)
            {
                if (!opened) Untoast();
                if (session == null && !card.IsOpen && !sheet.IsOpen) FocusLock();
                Drift();
            };
            card = new Dialog(Get<FrameworkElement>("Overlay"), Get<FrameworkElement>("Card"), Get<FrameworkElement>("CardButtons"), moved);
            sheet = new Dialog(Get<FrameworkElement>("SheetOverlay"), Get<FrameworkElement>("Sheet"), Get<FrameworkElement>("SheetButtons"), moved);

            pass1 = new SecretBox(Get<ContentControl>("Pass1"), "密码");
            pass2 = new SecretBox(Get<ContentControl>("Pass2"), "再输入一次");
            oldPass = new SecretBox(Get<ContentControl>("OldPass"), "当前密码");
            newPass1 = new SecretBox(Get<ContentControl>("NewPass1"), "新密码（至少 6 位）");
            newPass2 = new SecretBox(Get<ContentControl>("NewPass2"), "再输入一次新密码");
            pass1.Changed += delegate { LockNote(null); };
            pass1.Enter += delegate { if (creating && pass2.Text.Length == 0) pass2.Focus(); else Do(EnterPassword); };
            pass2.Enter += delegate { Do(EnterPassword); };
            Get<UIElement>("HintBox").KeyDown += delegate (object s, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; Do(EnterPassword); } };
            newPass1.Changed += delegate { bool weak; Note("PasswordNote", newPass1.Text.Length == 0 ? "" : Strength(newPass1.Text, out weak), false); };

            OnClick("LockButton", delegate { Do(EnterPassword); });
            OnClick("HintLink", ShowHint);
            OnClick("ForgotLink", delegate { Do(Forgot); });
            OnClick("BackLink", delegate { ShowLock(false); });
            OnClick("MakeLink", delegate { UseMade(pass1, pass2, "LockNote"); });
            OnClick("MakeLink2", delegate { UseMade(newPass1, newPass2, "PasswordNote"); });
            OnClick("LockNowButton", delegate { Do(Lock); });
            OnClick("SettingsButton", delegate { Settings(); Get<ScrollViewer>("SettingsScroll").ScrollToTop(); GoTo("SettingsView", 28, 0); });
            OnClick("BackButton", delegate { GoTo("MainView", -28, 0); });
            OnClick("VisitSeen", delegate { Do(VisitSeen); });
            OnClick("ArrangeDone", delegate { Do(Arranged); });
            OnClick("HideAll", delegate { Do(async delegate { if (await HideOpen(session)) { addLogo.Act(true); Toast("都藏好了，原位置看不到它们了"); } }); });
            foreach (string b in new[] { "AddFolder", "AddFolder2" }) OnClick(b, delegate { Pick(true); });
            foreach (string b in new[] { "AddFile", "AddFile2" }) OnClick(b, delegate { Pick(false); });
            Get<ItemsControl>("List").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(RowClick));
            SetUpDialogs();

            meter.Interval = TimeSpan.FromSeconds(3);
            meter.Tick += delegate { Measure(); };
            settle.Interval = TimeSpan.FromMilliseconds(400);       // 一次选中多个文件时，请求是一个一个到的，等齐了再处理
            settle.Tick += delegate { settle.Stop(); Next(); };

            FrameworkElement art = Get<FrameworkElement>("AddArt");
            art.SizeChanged += delegate { art.Clip = new RectangleGeometry(new Rect(art.RenderSize), 12, 12); };        // 装饰的圆不能超出圆角

            Window.PreviewKeyDown += delegate (object s, KeyEventArgs e) { if (!sheet.Key(e)) card.Key(e); };
            Window.DragEnter += DragOver;
            Window.DragOver += DragOver;
            Window.DragLeave += delegate (object s, DragEventArgs e)
            {
                Point p = e.GetPosition(Window);
                if (p.X <= 0 || p.Y <= 0 || p.X >= Window.ActualWidth || p.Y >= Window.ActualHeight) DropHint(false);
            };
            Window.Drop += Drop;
            Window.Closing += Closing;
            Window.SourceInitialized += delegate
            {
                IntPtr h = new WindowInteropHelper(Window).Handle;
                HwndSource.FromHwnd(h).AddHook(Hook);
                Fit(h);
                Look.Apply(Window);
            };
            Window.Loaded += delegate
            {
                Shell.RepairMenu();
                Drift();
                if (session == null) FocusLock(); else Do(Entered);
            };
            Window.Activated += delegate { Drift(); };
            Window.Deactivated += delegate { Drift(); };
            Window.StateChanged += delegate { Drift(); };
            app.SessionEnding += delegate { Shutdown(); };

            ShowLock(false);
            if (free) Straight();
        }

        // ==================== 小工具 ====================

        T Get<T>(string name) where T : class { return (T)Window.FindName(name); }
        void SetText(string name, string s) { Get<TextBlock>(name).Text = s; }
        void Show(string name, bool on) { Get<UIElement>(name).Visibility = on ? Visibility.Visible : Visibility.Collapsed; }
        void OnClick(string name, Action a) { Get<ButtonBase>(name).Click += delegate { a(); }; }

        void Note(string name, string text, bool bad)
        {
            TextBlock t = Get<TextBlock>(name);
            t.Text = text;
            t.SetResourceReference(TextBlock.ForegroundProperty, bad ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
        }

        static string Explain(Exception e)
        {
            if (e is HbException) return e.Message;
            if (e is OperationCanceledException) return "操作已取消。";
            return "遇到了意外的错误：" + e.Message + "\n（" + e.GetType().Name + "）";
        }

        static string Quote(string s) { return "“" + s + "”"; }

        // ==================== 切换页面、换配色 ====================

        // dx、dy：从哪个方向移进来。
        void GoTo(string name, double dx, double dy)
        {
            foreach (string v in new[] { "LockView", "MainView", "SettingsView" }) Show(v, v == name);
            view = name;
            Untoast();
            Motion.Enter(Get<UIElement>(name == "LockView" ? "LockCard" : name), dx, dy, 280, 0);
            Drift();
            if (name == "MainView") Refresh();
        }

        // 锁定页背景上的三团光慢慢地飘。看不到窗口、开着对话框、或者正在用别的程序时停下。
        readonly List<AnimationClock> drift = new List<AnimationClock>();
        readonly DispatcherTimer meter = new DispatcherTimer();
        TimeSpan spent;         // 上次量的时候，一共用了多少处理器时间
        bool costly;

        void Drift()
        {
            bool on = Motion.Endless && !costly && view == "LockView" && !card.IsOpen && !sheet.IsOpen && Window.IsActive && Window.WindowState != WindowState.Minimized;
            if (on != meter.IsEnabled) { spent = TimeSpan.Zero; meter.IsEnabled = on; }
            if (on && drift.Count == 0)
                for (int i = 0; i < 6; i++)
                {
                    TranslateTransform t = Get<UIElement>("Spot" + i / 2).RenderTransform as TranslateTransform;
                    if (t == null || t.IsFrozen) Get<UIElement>("Spot" + i / 2).RenderTransform = t = new TranslateTransform();
                    DoubleAnimation a = new DoubleAnimation(0, new double[] { 120, 90, -140, -80, -90, 130 }[i], TimeSpan.FromSeconds(9 + i * 1.7));
                    a.AutoReverse = true;
                    a.RepeatBehavior = RepeatBehavior.Forever;
                    a.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
                    Timeline.SetDesiredFrameRate(a, 30);
                    AnimationClock c = a.CreateClock();
                    t.ApplyAnimationClock(i % 2 == 0 ? TranslateTransform.XProperty : TranslateTransform.YProperty, c);
                    drift.Add(c);
                }
            foreach (AnimationClock c in drift) if (on) c.Controller.Resume(); else c.Controller.Pause();
        }

        // 没有真显卡时（虚拟机、远程桌面），一直动着很费处理器。量一量，超过一个核心的四分之一就不再动了。
        void Measure()
        {
            TimeSpan now;
            using (Process p = Process.GetCurrentProcess()) now = p.TotalProcessorTime;
            if (spent != TimeSpan.Zero && !busy && (now - spent).TotalSeconds > meter.Interval.TotalSeconds / 4) { costly = true; Drift(); }
            spent = busy ? TimeSpan.Zero : now;
        }

        // 换配色或明暗：新的样子从 from 这个控件开始，像水波一样铺开。
        void Restyle(FrameworkElement from, Action change)
        {
            Grid root = Get<Grid>("Root");
            Point at = from.TranslatePoint(new Point(from.ActualWidth / 2, from.ActualHeight / 2), root);
            Image old = Motion.On ? Snapshot(root) : null;
            change();
            Look.Save();
            Look.Apply(Window);
            if (old == null) return;
            Grid.SetRowSpan(old, 2);
            Panel.SetZIndex(old, 9);
            root.Children.Add(old);
            EllipseGeometry hole = new EllipseGeometry(at, 0, 0);
            old.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(root.RenderSize)), hole);
            double x = Math.Max(at.X, root.ActualWidth - at.X), y = Math.Max(at.Y, root.ActualHeight - at.Y), far = Math.Sqrt(x * x + y * y);
            Motion.Run(hole, EllipseGeometry.RadiusXProperty, 0, far, 560, 0, Motion.Slow, null);
            Motion.Run(hole, EllipseGeometry.RadiusYProperty, 0, far, 560, 0, Motion.Slow, delegate { root.Children.Remove(old); });
        }

        Image Snapshot(FrameworkElement e)
        {
            Matrix m = PresentationSource.FromVisual(e).CompositionTarget.TransformToDevice;
            Rect all = new Rect(e.RenderSize);
            RenderTargetBitmap b = new RenderTargetBitmap((int)Math.Ceiling(all.Width * m.M11), (int)Math.Ceiling(all.Height * m.M22), 96 * m.M11, 96 * m.M22, PixelFormats.Pbgra32);
            SolidColorBrush solid = Window.Background as SolidColorBrush;
            if (solid == null || solid.Color.A < 255) solid = (SolidColorBrush)Window.FindResource("SolidBackgroundFillColorBaseBrush");      // 窗口的背景是透明的（系统画的云母），补上底色
            DrawingVisual back = new DrawingVisual();
            using (DrawingContext c = back.RenderOpen()) c.DrawRectangle(solid, null, all);
            b.Render(back);
            b.Render(e);
            Image i = new Image();
            i.Source = b;
            i.Width = all.Width; i.Height = all.Height;
            i.Stretch = Stretch.Fill;
            i.HorizontalAlignment = HorizontalAlignment.Left;
            i.VerticalAlignment = VerticalAlignment.Top;
            i.IsHitTestVisible = false;
            return i;
        }

        // 屏幕小、缩放又大时（比如 1080p 的笔记本用 150%），默认的窗口比屏幕还高，标题栏会伸到屏幕外面。缩到放得下为止。
        void Fit(IntPtr h)
        {
            Native.MonitorInfo m = new Native.MonitorInfo();
            m.Size = Marshal.SizeOf(typeof(Native.MonitorInfo));
            if (!Native.GetMonitorInfoW(Native.MonitorFromWindow(h, 2), ref m)) return;
            DpiScale dpi = VisualTreeHelper.GetDpi(Window);
            double wide = (m.Work.Right - m.Work.Left) / dpi.DpiScaleX, high = (m.Work.Bottom - m.Work.Top) / dpi.DpiScaleY;
            double width = Math.Min(Window.Width, wide - 24), height = Math.Min(Window.Height, high - 24);
            if (width == Window.Width && height == Window.Height) return;
            Window.MinWidth = Math.Min(Window.MinWidth, width);
            Window.MinHeight = Math.Min(Window.MinHeight, height);
            Window.Width = width;
            Window.Height = height;
            Window.Left = m.Work.Left / dpi.DpiScaleX + (wide - width) / 2;
            Window.Top = m.Work.Top / dpi.DpiScaleY + (high - height) / 2;
        }

        IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            // 系统切换了亮色/暗色，或者换了主题色
            if (msg == 0x31A || msg == 0x320 || (msg == 0x1A && l != IntPtr.Zero && Marshal.PtrToStringUni(l) == "ImmersiveColorSet"))
                Window.Dispatcher.BeginInvoke(new Action(delegate { Look.Apply(Window); }));
            return IntPtr.Zero;
        }

        // ==================== 对话框与进度 ====================

        static readonly string[] panels = { "ModePanel", "WorkPanel", "PasswordPanel", "HintPanel", "ScenePanel" };

        // which：要显示的部分，用空格隔开。
        void OpenCard(string title, string text, string which)
        {
            SetText("CardTitle", title);
            SetText("CardText", text ?? "");
            Show("CardText", !string.IsNullOrEmpty(text));
            foreach (string p in panels) Show(p, (which ?? "").Split(' ').Contains(p));
            Get<ScrollViewer>("CardScroll").ScrollToTop();
            card.Open();
        }

        // 问用户一个问题，返回点了第几个按钮。第一个是主要按钮，最后一个对应 Esc。
        Task<int> Ask(string title, string text, params string[] buttons) { return AskWith(title, text, null, null, null, buttons); }

        // 第一个按钮是安全的选择，按 Esc 也算它。
        Task<int> AskSafe(string title, string text, params string[] buttons)
        {
            Task<int> t = Ask(title, text, buttons);
            card.Escape = 0;
            return t;
        }

        Task<int> AskWith(string title, string text, string which, Action focus, Func<Task<bool>> check, params string[] buttons)
        {
            OpenCard(title, text, which);
            return card.Ask(focus, check, buttons);
        }

        // 在后台做一件事，期间显示进度。不抛异常，出错时把异常返回。
        async Task<Exception> Work(string title, Action<Op> body)
        {
            Op op = new Op();
            op.Stage = "正在准备";
            DateTime began = DateTime.Now, moving = began;
            long lastTotal = 0;
            Ui.Button cancel = null;
            TaskbarItemInfo task = Window.TaskbarItemInfo;

            DispatcherTimer t = new DispatcherTimer();
            t.Interval = TimeSpan.FromMilliseconds(100);
            t.Tick += delegate
            {
                if (cancel == null)
                {
                    if ((DateTime.Now - began).TotalMilliseconds < 250) return;     // 一眨眼就做完的，不闪一下窗口
                    OpenCard(title, null, "WorkPanel");
                    SetText("WorkNote", "");
                    cancel = card.Add("取消", false, delegate { op.Cancel = true; });
                }
                long total = op.Total, done = Math.Min(op.Done, total);
                if (total != lastTotal) { lastTotal = total; moving = DateTime.Now; }
                ProgressBar bar = Get<ProgressBar>("WorkBar");
                bar.IsIndeterminate = total <= 0;
                double part = total > 0 ? (double)done / total : 0;
                bar.Value = part * bar.Maximum;
                task.ProgressState = total > 0 ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate;
                task.ProgressValue = part;
                double secs = (DateTime.Now - moving).TotalSeconds;
                SetText("WorkStage", op.Cancel && op.CanCancel ? "正在取消…" : op.Stage + "…");
                SetText("WorkRight", total <= 0 ? "" : (int)(part * 100) + "%" + (secs > 3 && part > 0.01 ? "  ·  还要" + Left(secs / part * (1 - part)) : ""));
                if (closeLater) SetText("WorkNote", "做完之后会自动退出。");
                cancel.IsEnabled = op.CanCancel && !op.Cancel;
            };
            t.Start();

            Native.SetThreadExecutionState(0x80000001);     // 处理期间不让电脑自动睡眠
            Exception error = null;
            working = op;
            job = Task.Run(delegate { body(op); });
            try { await job; }
            catch (Exception e) { error = e; }
            working = null;
            Native.SetThreadExecutionState(0x80000000);
            t.Stop();
            task.ProgressState = TaskbarItemProgressState.None;
            if (cancel != null) card.Close();
            if (op.Warnings.Count > 0) await Ask("请注意", string.Join("\n\n", op.Warnings.Distinct().ToArray()), "知道了");
            return error;
        }

        static string Left(double seconds)
        {
            if (seconds < 60) return "不到 1 分钟";
            int m = (int)Math.Ceiling(seconds / 60);
            return m < 60 ? "约 " + m + " 分钟" : "约 " + m / 60 + " 小时" + (m % 60 > 0 ? " " + m % 60 + " 分钟" : "");
        }

        // 做一件可能失败的事。文件被占用时告诉用户是谁，可以重试。成功返回 true。
        async Task<bool> Try(string title, Action<Op> body)
        {
            while (true)
            {
                Exception e = await Work(title, body);
                Refresh();
                if (e == null) return true;
                if (e is OperationCanceledException) return false;
                FsException f = e as FsException;
                if (f == null || !f.Busy) { await Ask("没能完成", Explain(e), "知道了"); return false; }

                List<string> who = null;
                await Task.Run(delegate { who = Shell.WhoUses(f.Target); });
                string text = who.Count > 0
                    ? Quote(Fs.NameOf(f.Target)) + "正在被 " + string.Join("、", who.ToArray()) + " 使用。\n\n请先关闭它，再点“重试”。"
                    : Quote(f.Target) + "现在动不了。\n\n可能有程序正停在里面（比如命令行窗口、播放器、编辑器），或者你没有它的访问权限。关闭相关程序后再点“重试”。";
                if (await Ask("文件正被占用", text, "重试", "取消") != 0) return false;
            }
        }

        // 界面上的每个动作都从这里走：一次只做一件；出了意外也能回到正常状态。
        async void Do(Func<Task> action)
        {
            if (busy) return;
            busy = true;
            Untoast();
            Exception bad = null;
            try { await action(); }
            catch (Exception e) { bad = e; }
            if (bad != null) await Ask("出了点问题", Explain(bad), "知道了");
            busy = false;
            if (leaving || closeLater) { closeLater = false; Window.Close(); return; }
            Refresh();
            Next();
        }

        void Toast(string text)
        {
            SetText("ToastText", text);
            UIElement t = Get<UIElement>("Toast");
            DoubleAnimationUsingKeyFrames a = new DoubleAnimationUsingKeyFrames();
            a.FillBehavior = FillBehavior.Stop;
            foreach (double[] k in new[] { new double[] { 0, 0 }, new double[] { 160, 1 }, new double[] { 4000, 1 }, new double[] { 4400, 0 } })
                a.KeyFrames.Add(new LinearDoubleKeyFrame(k[1], TimeSpan.FromMilliseconds(k[0])));
            t.BeginAnimation(UIElement.OpacityProperty, a);
            TranslateTransform up = new TranslateTransform();
            t.RenderTransform = up;
            if (!Motion.On) return;
            Motion.Run(up, TranslateTransform.YProperty, 36, 0, 380, 0, Motion.Spring, null);
            Motion.Scale(Get<UIElement>("ToastIcon"), 0.2, 1, 480, Motion.Spring, null);
        }

        // 接着做别的事了，上一条提示马上收起来：不能盖住对话框的按钮，更不能带着隐藏项目的名字留在锁定页上。
        void Untoast()
        {
            Get<UIElement>("Toast").BeginAnimation(UIElement.OpacityProperty, null);
            SetText("ToastText", "");
        }

        // ==================== 解锁 ====================

        // 一启动、解锁之后、改过密码之后都看一次。没有要密码的，“锁定”就没有意义，不显示。
        void SeeKinds()
        {
            Session.Kinds(out guarded, out free);
            Show("LockNowButton", guarded);
        }

        // 没有设置密码：窗口一出来就是列表，不经过锁定页。打不开的话留在锁定页，说明原因，可以再试。
        void Straight()
        {
            try { session = Session.Unlock("", 0); }
            catch (Exception e) { LockNote(Explain(e)); }
            if (session == null) return;
            Prepare(session);
            GoTo("MainView", 0, 14);
        }

        // fresh：不解锁原来的，另建一个新的保险箱。
        void ShowLock(bool fresh)
        {
            SeeKinds();
            creating = fresh || !(guarded || free);
            bool ask = creating || guarded;         // 要不要密码框
            pass1.Clear(); pass2.Clear();
            Get<TextBox>("HintBox").Text = "";
            SetText("LockTitle", creating ? "设置密码" : "已锁定");
            Get<ContentControl>("LockButton").Content = creating ? "开始使用" : free ? "打开" : "解锁";
            foreach (string n in new[] { "NewPanel", "MakeLink", "LockWarning" }) Show(n, creating);
            pass1.Label = creating ? "密码（至少 6 位，不想要就空着）" : free ? "密码（可以空着）" : "密码";
            Show("Pass1", ask);
            Show("HintLink", !creating && ask && Session.Hint().Length > 0);
            Show("ForgotLink", !creating);
            Show("BackLink", fresh);
            Show("LockLinks", fresh || (!creating && ask));
            Show("HintCard", false);
            LockHint();
            LockNote(null);
            Get<UIElement>("LockView").Opacity = 1;
            GoTo("LockView", 0, 14);
            lockLogo.Open(false);
            FocusLock();
        }

        void FocusLock()
        {
            if (Get<UIElement>("Pass1").Visibility == Visibility.Visible) pass1.Focus(); else Get<UIElement>("LockButton").Focus();
        }

        // 密码提示：点了才显示，输错一次之后自动显示。
        void ShowHint()
        {
            if (Get<UIElement>("HintCard").Visibility == Visibility.Visible) return;
            string hint = Session.Hint();
            if (hint.Length == 0) return;
            SetText("HintShown", "提示：" + hint);
            Show("HintCard", true);
            Show("HintLink", false);
            Motion.Enter(Get<UIElement>("HintCard"), 0, -8, 220, 0);
        }

        async Task Forgot()
        {
            string hint = Session.Hint();
            string text = "密码没有保存在任何地方，所以没有办法找回，重装隐匣也不行。\n\n" + (hint.Length > 0 ? "你留过提示：" + hint + "\n\n" : "")
                + "再想想：大小写对不对，中间有没有空格，是不是常用的另一个。打印过密码卡的话，找找它放在哪儿。\n\n"
                + "实在想不起来，可以另建一个新的保险箱，从头开始用。原来的不会动，以后想起了密码，照样能打开。";
            if (await AskSafe("忘了密码？", text, "再试试", "另建一个新的") == 1) ShowLock(true);
        }

        void LockHint()
        {
            string s = creating ? "以后用它打开隐藏的文件和文件夹" : !free ? "输入密码，查看并打开隐藏的项目" : guarded ? "空着，就打开没有密码的那个保险箱" : "没有设置密码，点“打开”就行";
            string first = free ? "点“打开”，" : "输入密码，", show = asks.LastOrDefault(a => a[0] == 'S');
            List<string> hide = asks.Where(a => a[0] == 'H').ToList();
            if (!creating && show != null) s = first + "打开" + Quote(show.Substring(1)) + "里隐藏的项目";
            else if (!creating && hide.Count > 0) s = first + "隐藏" + Quote(Fs.NameOf(hide[0].Substring(1).TrimEnd('\\'))) + (hide.Count > 1 ? "等 " + hide.Count + " 项" : "");
            SetText("LockHint", s);
        }

        // error 为 null 时显示平常的提示：密码强度、大写锁定。
        void LockNote(string error)
        {
            if (error != null) { Note("LockNote", error, true); return; }
            bool weak = false;
            string s = creating && pass1.Text.Length > 0 ? Strength(pass1.Text, out weak) : "";
            if (Keyboard.IsKeyToggled(Key.CapsLock)) s = "大写锁定已打开" + (s.Length > 0 ? "。" + s : "");
            Note("LockNote", s, false);
        }

        static string Strength(string pw, out bool weak)
        {
            weak = true;
            if (pw.Length < 6) return "至少 6 位";
            if (pw.All(char.IsDigit) && pw.Length < 12) return "纯数字比较容易被试出来，最好加上字母";
            int kinds = (pw.Any(char.IsLower) ? 1 : 0) + (pw.Any(char.IsUpper) ? 1 : 0) + (pw.Any(char.IsDigit) ? 1 : 0) + (pw.Any(c => !char.IsLetterOrDigit(c)) ? 1 : 0);
            if (pw.Distinct().Count() < 5 || (pw.Length < 9 && kinds < 3) || (pw.Length < 12 && kinds < 2)) return "强度一般，再长一点更安全";
            weak = false;
            return "强度不错";
        }

        async Task EnterPassword()
        {
            string pw = pass1.Text, hint = Get<TextBox>("HintBox").Text.Trim();
            bool none = pw.Length == 0 && pass2.Text.Length == 0;       // 不要密码
            if (creating && !none)
            {
                if (pw.Length < 6) { LockNote("密码至少要 6 位"); pass1.Focus(); return; }
                if (pw != pass2.Text) { LockNote("两次输入的密码不一样"); pass2.Focus(); return; }
                if (hint.IndexOf(pw, StringComparison.OrdinalIgnoreCase) >= 0) { LockNote("提示里写着密码。它谁都能看到，换个说法吧"); Get<UIElement>("HintBox").Focus(); return; }
            }
            if (creating && none && await AskSafe("不设密码？", noPassword + "以后想要密码，随时可以在“设置”里加上。", "回去设一个", "不设密码") != 1) return;
            if (!creating && none && !free) { LockNote("请输入密码"); pass1.Focus(); return; }

            Session s = null;
            if (creating)
            {
                Exception e = await Work("第一次使用，正在准备", delegate (Op op)
                {
                    op.Stage = "正在用临时文件做一遍安全自检";
                    SelfCheck.Run(new Volume(Volume.RootOf(Places.ProfileBase)));
                    op.Stage = "正在创建保险箱";
                    s = Session.Create(pw, hint);
                });
                if (e != null) { await Ask("没能开始", Explain(e), "知道了"); return; }
            }
            else
            {
                ButtonBase b = Get<ButtonBase>("LockButton");
                object was = b.Content;
                b.IsEnabled = false;
                b.Content = none ? "正在打开…" : "正在解锁…";
                Ring(true);
                Exception bad = null;
                int n = wrong + 1;
                try { s = await Task.Run(delegate { return Session.Unlock(pw, n); }); }
                catch (Exception e) { bad = e; }
                Ring(false);
                b.IsEnabled = true;
                b.Content = was;
                if (bad != null) { LockNote(Explain(bad)); return; }
                if (s == null)
                {
                    wrong = n;
                    LockNote("密码不对，请再试一次");
                    Motion.Shake(Get<UIElement>("Pass1"));
                    Motion.Shake(lockLogo);
                    ShowHint();
                    pass1.Focus();
                    return;
                }
            }

            wrong = 0;
            session = s;
            Prepare(s);
            SeeKinds();
            pass1.Clear(); pass2.Clear();
            lockLogo.Open(true);
            await Motion.Wait(300);
            Motion.Fade(Get<UIElement>("LockView"), 1, 0, 170, 0, null);
            Motion.Scale(Get<UIElement>("LockCard"), 1, 1.07, 170, Motion.In, null);
            await Motion.Wait(150);
            rows.Clear();
            GoTo("MainView", 0, 14);
            await Entered();
        }

        // 刚打开保险箱：哪些磁盘没能打开，伪装空间有没有人进去过，上次有没有没做完的。
        async Task Entered()
        {
            if (session.Problems.Count > 0) await Ask("有的磁盘没能打开", string.Join("\n\n", session.Problems.ToArray()), "知道了");
            await CheckVisits();
            await Finish();
        }

        // 不设密码、清除密码之前，都要先说清楚。
        const string noPassword = "谁在这台电脑上打开隐匣，都能看到里面有什么，也都能打开。\n\n东西照样会藏好：资源管理器、搜索和 WinRAR 还是看不到。";

        static void Prepare(Session s)
        {
            s.FirstUse = SelfCheck.Run;
            s.BeforeMove = Shell.LeaveFolder;
        }

        // 解锁时绕着标志转的圈。
        void Ring(bool on)
        {
            UIElement r = Get<UIElement>("LockRing");
            Motion.Fade(r, r.Opacity, on ? 1 : 0, 160, 0, null);
            Motion.Spin(Get<RotateTransform>("LockTurn"), on);
        }

        // 上次断电、死机或关机时没做完的，接着做完。
        async Task Finish()
        {
            foreach (Item it in session.Items.Where(Session.Unfinished).ToList())
            {
                Item i = it;
                bool cleaning = i.State == ItemState.Purging;       // 已经藏好了，只差清理，失败了下次再来
                Exception e = await Work("正在接着处理" + Quote(i.Name), delegate (Op op) { session.Recover(i, op); });
                Refresh();
                if (e != null && !cleaning && !(e is OperationCanceledException)) await Ask(Quote(i.Name) + "还没处理完", Explain(e), "知道了");
            }
        }

        // ==================== 列表 ====================

        // 让列表和实际情况一致。没变的行原样留着，只有变了的才动，所以焦点和动画都不会断。
        void Refresh()
        {
            if (session == null) return;
            if (view == "SettingsView") { Settings(); return; }
            List<Item> items = session.Items;
            bool any = items.Count > 0;
            Show("AddBar", any);
            Show("ListScroll", any);
            Show("CountChip", any);
            SetText("Count", items.Count.ToString());
            int open = items.Count(i => i.State == ItemState.Open);
            Show("OpenBar", open > 0);
            SetText("OpenText", "有 " + open + " 个项目打开着，现在任何人都能看到。用完记得藏回去，关闭窗口时也会自动藏好。");
            UIElement empty = Get<UIElement>("Empty");
            if (!any && empty.Visibility != Visibility.Visible) { Show("Empty", true); Motion.Enter(empty, 0, 10, 300, 60); }
            else if (any) Show("Empty", false);

            foreach (Row r in rows.Where(r => !r.Leaving && !items.Contains(r.Item)).ToList())
            {
                Row gone = r;
                FrameworkElement h = Holder(r);
                if (h == null || !Motion.On || !h.IsVisible || !any) { rows.Remove(r); continue; }
                r.Leaving = true;
                h.IsHitTestVisible = false;
                Motion.Fade(h, h.Opacity, 0, 180, 0, delegate { Flow(delegate { rows.Remove(gone); }); });
            }
            Flow(delegate
            {
                int at = 0;
                foreach (Item it in items)
                {
                    while (at < rows.Count && rows[at].Leaving) at++;
                    Row r = rows.FirstOrDefault(x => x.Item == it && !x.Leaving);
                    if (r == null) rows.Insert(at, new Row(it));
                    else
                    {
                        int i = rows.IndexOf(r);
                        if (i != at) rows.Move(i, at);
                        r.Update();
                    }
                    at++;
                }
            });
        }

        FrameworkElement Holder(Row r) { return Get<ItemsControl>("List").ItemContainerGenerator.ContainerFromItem(r) as FrameworkElement; }

        // 改动列表：原有的行滑到新位置，新来的行一个接一个出现。
        void Flow(Action change)
        {
            ItemsControl list = Get<ItemsControl>("List");
            Dictionary<Row, double[]> before = new Dictionary<Row, double[]>();      // 看上去在哪里、本来应该在哪里（可能正滑到一半）
            foreach (Row r in rows)
            {
                FrameworkElement h = Holder(r);
                if (h == null || !h.IsVisible) continue;
                double y = h.TranslatePoint(new Point(), list).Y;
                before[r] = new[] { y, y - Offset(h) };
            }
            change();
            if (!Motion.On || !list.IsVisible) return;
            list.UpdateLayout();
            int fresh = 0;
            foreach (Row r in rows)
            {
                FrameworkElement h = Holder(r);
                if (h == null || r.Leaving) continue;
                if (!before.ContainsKey(r)) { Motion.Enter(h, 0, 18, 260, Math.Min(fresh++, 10) * 38); continue; }
                double y = h.TranslatePoint(new Point(), list).Y - Offset(h);
                if (Math.Abs(y - before[r][1]) < 0.5) continue;
                TranslateTransform t = new TranslateTransform();
                h.RenderTransform = t;
                Motion.Run(t, TranslateTransform.YProperty, before[r][0] - y, 0, 260, 0, Motion.Out, null);
            }
        }

        static double Offset(FrameworkElement h) { TranslateTransform t = h.RenderTransform as TranslateTransform; return t == null ? 0 : t.Y; }

        void RowClick(object sender, RoutedEventArgs e)
        {
            FrameworkElement b = e.OriginalSource as FrameworkElement;
            Row r = b == null ? null : b.DataContext as Row;
            if (r == null) return;
            if ((string)b.Tag == "main") Do(delegate { return MainAction(r.Item); });
            if ((string)b.Tag == "more") More(b, r.Item);
        }

        async Task MainAction(Item it)
        {
            switch (it.State)
            {
                case ItemState.Open:
                    if (await Rehide(session, it)) { addLogo.Act(true); Toast(Quote(it.Name) + "藏好了，原位置看不到它了"); }
                    break;
                case ItemState.Hidden:
                case ItemState.Purging:
                    if (!await OpenItem(it)) break;
                    addLogo.Act(false);
                    Toast(Quote(it.Name) + "已回到原来的位置");
                    Shell.Launch(it.Path, it.IsDir);
                    break;
                default:
                    await Try("正在接着处理" + Quote(it.Name), delegate (Op op) { session.Recover(it, op); });
                    break;
            }
        }

        void More(FrameworkElement at, Item it)
        {
            ContextMenu m = new ContextMenu();
            if (it.State == ItemState.Open) AddMenu(m, "在资源管理器中显示", Ui.SymbolRegular.FolderOpen24, delegate { Shell.Select(it.Path); });
            else AddMenu(m, "打开它所在的文件夹", Ui.SymbolRegular.FolderOpen24, delegate { Shell.Launch(Fs.Parent(it.Path), true); });
            AddMenu(m, "永久放回原处", Ui.SymbolRegular.ArrowUndo24, delegate { Do(delegate { return Unhide(it); }); });
            m.PlacementTarget = at;
            m.Placement = PlacementMode.Custom;         // 右边和按钮对齐，不伸到窗口外面
            m.CustomPopupPlacementCallback = delegate (Size popup, Size target, Point offset)
            {
                double dpi = target.Width / at.ActualWidth, shadow = 30 * dpi;      // 菜单四周留了 30 的阴影，尺寸里没算
                return new[] { new CustomPopupPlacement(new Point(target.Width - popup.Width - shadow, target.Height + 4 * dpi - shadow), PopupPrimaryAxis.Horizontal) };
            };
            m.IsOpen = true;
        }

        static void AddMenu(ContextMenu m, string text, Ui.SymbolRegular symbol, Action click)
        {
            MenuItem i = new MenuItem();
            i.Header = text;
            Ui.SymbolIcon icon = new Ui.SymbolIcon();
            icon.Symbol = symbol;
            i.Icon = icon;
            i.Click += delegate { click(); };
            m.Items.Add(i);
        }

        // ==================== 打开、重新隐藏、取消隐藏 ====================

        Task<bool> OpenItem(Item it)
        {
            return SkipDamaged("正在打开" + Quote(it.Name), it, delegate (bool skip, Op op) { session.Open(it, skip, op); });
        }

        // 有文件损坏时，问用户要不要跳过它们、取回其余的。
        async Task<bool> SkipDamaged(string title, Item it, Action<bool, Op> body)
        {
            DamagedFilesException damaged = null;
            bool ok = await Try(title, delegate (Op op)
            {
                damaged = null;
                try { body(false, op); }
                catch (DamagedFilesException x) { damaged = x; }
            });
            if (damaged != null)
            {
                if (await Ask("有文件损坏了", damaged.Message + "\n\n损坏的没办法恢复，其余文件都完好。要跳过它们，取回其余的吗？", "跳过，取回其余的", "取消") != 0) return false;
                ok = await Try(title, delegate (Op op) { body(true, op); });
            }
            if (ok) Shell.Changed(it.Path);
            return ok;
        }

        async Task<bool> Rehide(Session s, Item it)
        {
            if (!await Try("正在隐藏" + Quote(it.Name), delegate (Op op) { s.Rehide(it, op); })) return false;
            Shell.Changed(it.Path);
            Shell.ForgetRecent(it.Path);
            return true;
        }

        // 把打开着的全部藏回去，从最里层开始。有一个没藏成就停下，返回 false。
        async Task<bool> HideOpen(Session s)
        {
            foreach (Item it in s.Items.Where(i => i.State == ItemState.Open).OrderByDescending(i => i.RelPath.Length).ToList())
                if (it.State == ItemState.Open && !await Rehide(s, it)) return false;
            return true;
        }

        async Task Unhide(Item it)
        {
            string text = "以后不再隐藏它：放回原来的位置，任何人都能看到，并从列表里去掉。\n\n位置：" + it.Path;
            if (await Ask("把" + Quote(it.Name) + "永久放回原处？", text, "放回原处", "取消") != 0) return;
            string path = it.Path, name = it.Name;
            if (await SkipDamaged("正在放回" + Quote(name), it, delegate (bool skip, Op op) { session.Unhide(it, skip, op); })
                && !session.Items.Contains(it)) Toast(Quote(name) + "已放回 " + Fs.Parent(path));
        }

        // ==================== 隐藏新的 ====================

        void Pick(bool folders)
        {
            if (busy) return;
            List<string> r;
            try { r = Shell.Pick(new WindowInteropHelper(Window).Handle, folders); }
            catch (COMException e) { Do(async delegate { await Ask("打不开选择窗口", "可以把文件直接拖到隐匣的窗口里。\n\n（" + e.Message + "）", "知道了"); }); return; }
            if (r.Count > 0) Do(delegate { return Hide(r); });
        }

        void DragOver(object sender, DragEventArgs e)
        {
            bool ok = !busy && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;       // 绝不能报“移动”，否则资源管理器会去删源文件
            DropHint(ok);
            e.Handled = true;
        }

        void DropHint(bool on)
        {
            UIElement h = Get<UIElement>("DropHint");
            if (on == (h.Visibility == Visibility.Visible)) return;
            Show("DropHint", on);
            dropLogo.Open(on);
            // 虚线沿着边框走
            Get<UIElement>("DropLine").BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, on && Motion.On ? new DoubleAnimation(0, -20, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever } : null);
            if (on) Motion.Fade(h, 0, 1, 140, 0, null);
        }

        void Drop(object sender, DragEventArgs e)
        {
            DropHint(false);
            e.Handled = true;
            e.Effects = DragDropEffects.Copy;
            string[] files = busy ? null : e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null) Receive(files.Select(f => "H" + f).ToList());    // 等拖放完全结束再动手
        }

        // 收到新的请求（拖放、右键菜单、第二次启动）。
        public void Receive(List<string> more)
        {
            asks.AddRange(more);
            if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
            Window.Activate();
            Native.SetForegroundWindow(new WindowInteropHelper(Window).Handle);
            if (session == null) LockHint();
            settle.Stop();
            settle.Start();
        }

        void Next()
        {
            if (busy || session == null || asks.Count == 0 || settle.IsEnabled) return;
            List<string> now = asks;
            asks = new List<string>();
            if (view != "MainView") GoTo("MainView", -28, 0);
            Do(async delegate
            {
                List<string> hide = now.Where(a => a[0] == 'H').Select(a => a.Substring(1)).ToList();
                if (hide.Count > 0) await Hide(hide);
                foreach (string a in now.Where(a => a[0] == 'S').Distinct().ToList()) await OpenHere(a.Substring(1));
            });
        }

        // 打开某个文件夹里隐藏的所有东西。
        async Task OpenHere(string folder)
        {
            string at = folder;
            try { at = Fs.FinalPath(folder); } catch (HbException) { }
            at = at.TrimEnd('\\');
            List<Item> here = session.Items.Where(i => (i.State == ItemState.Hidden || i.State == ItemState.Purging)
                && string.Equals(Fs.Parent(i.Path).TrimEnd('\\'), at, StringComparison.OrdinalIgnoreCase)).ToList();
            if (here.Count == 0) { await Ask("这里没有隐藏的项目", Quote(folder) + "里没有隐藏的东西。", "知道了"); return; }
            int ok = 0;
            foreach (Item i in here) if (await OpenItem(i)) ok++;
            if (ok > 0) addLogo.Act(false);
            if (ok > 0) Toast(ok == 1 ? Quote(here[0].Name) + "已回到原来的位置" : ok + " 个项目已回到原来的位置");
        }

        sealed class Target
        {
            public string Path;
            public Item Known;          // 已经在列表里、现在打开着的
            public Survey Survey;
            public Volume Volume;
        }

        async Task Hide(List<string> input)
        {
            List<Target> list = new List<Target>();
            List<string> bad = new List<string>();
            Exception e = await Work("正在清点文件", delegate (Op op)
            {
                op.Begin("正在清点文件", 0, true);
                foreach (string p in input)
                {
                    try
                    {
                        Target t = new Target();
                        t.Path = Guard.Normalize(p);
                        if (list.Any(x => string.Equals(x.Path, t.Path, StringComparison.OrdinalIgnoreCase))) continue;
                        Guard.Check(t.Path);
                        t.Known = session.Items.FirstOrDefault(i => string.Equals(i.Path, t.Path, StringComparison.OrdinalIgnoreCase));
                        if (t.Known != null && t.Known.State != ItemState.Open) throw Session.Taken(t.Known);
                        t.Survey = Survey.Of(t.Path, op);
                        t.Volume = new Volume(Volume.RootOf(t.Path));
                        list.Add(t);
                    }
                    catch (HbException x) { bad.Add(x.Message); }
                }
            });
            if (e is OperationCanceledException) return;
            if (e != null) { await Ask("没能完成", Explain(e), "知道了"); return; }

            // 同时选中了外层和它里面的：只处理外层
            List<Target> go = list.Where(t => !list.Any(o => o != t && Fs.Within(t.Path, o.Path))).ToList();
            if (bad.Count > 0)
            {
                string text = string.Join("\n\n", bad.Distinct().Take(3).ToArray()) + (bad.Count > 3 ? "\n\n……还有 " + (bad.Count - 3) + " 个" : "");
                if (go.Count == 0) { await Ask("不能隐藏", text, "知道了"); return; }
                if (await Ask("有的不能隐藏", text, "继续隐藏其余的", "取消") != 0) return;
            }

            List<Target> fresh = go.Where(t => t.Known == null).ToList();
            HideMode mode = HideMode.Full;
            if (fresh.Count > 0)
            {
                if (await AskMode(fresh) != 0) return;
                mode = Get<ToggleButton>("ModeFull").IsChecked == true ? HideMode.Full : HideMode.Quick;
            }

            int done = 0;
            foreach (Target t in go)
            {
                Target x = t;
                if (!await Try("正在隐藏" + Quote(Fs.NameOf(x.Path)), delegate (Op op) { session.Hide(x.Path, mode, op); })) break;
                Shell.Changed(x.Path);
                Shell.ForgetRecent(x.Path);
                done++;
            }
            if (done > 0) addLogo.Act(true);
            if (done > 0) Toast(done == 1 ? Quote(Fs.NameOf(go[0].Path)) + "藏好了，原位置看不到它了" : done + " 个项目都藏好了");
        }

        Task<int> AskMode(List<Target> list)
        {
            long bytes = list.Sum(t => t.Survey.Bytes);
            int files = list.Sum(t => t.Survey.Files);
            string size = Text.Size(bytes) + (files > 1 ? "，共 " + files.ToString("N0") + " 个文件" : "");
            string title = list.Count == 1 ? "隐藏" + Quote(Fs.NameOf(list[0].Path)) : "隐藏 " + list.Count + " 个项目";
            string text = (list.Count == 1 ? list[0].Path + "\n" : "") + size;

            // 一个一个处理，做完一个就清掉它的原件，所以要的空间取决于最大的那个
            string low = null;
            foreach (Target t in list)
            {
                long need = Session.SpaceFor(t.Survey.Bytes), free = t.Volume.Free;
                if (free < need) low = t.Volume.Root.TrimEnd('\\') + " 盘空间不够：需要 " + Text.Size(need) + "，只剩 " + Text.Size(free);
            }
            double seconds = list.Sum(t => t.Survey.Bytes / (t.Volume.Mechanical ? 35e6 : 250e6) + t.Survey.Files * (t.Volume.Mechanical ? 0.03 : 0.002));
            ToggleButton full = Get<ToggleButton>("ModeFull"), quick = Get<ToggleButton>("ModeQuick");
            full.IsEnabled = low == null;
            full.IsChecked = low == null;
            quick.IsChecked = low != null;
            SetText("ModeFullText", (session.NoPassword ? "内容和名字全部加密，普通软件找不到，也打不开。" : "内容和名字全部加密，拆下硬盘也读不出来。") + (low == null
                ? (seconds < 60 ? "不到 1 分钟就能完成" : "大概需要 " + Left(seconds).Replace("约 ", "")) + (list.Max(t => t.Survey.Bytes) < 1 << 20 ? "。" : "，期间要占用 " + Text.Size(list.Max(t => t.Survey.Bytes)) + " 空闲空间，完成后归还。")
                : low + "。"));
            SetText("ModeQuickText", "几乎马上完成，不占空间，适合特别大的文件夹。名字和每个文件的开头会加密，普通软件搜不到也打不开；但懂行的人用专业工具，有可能恢复出一部分内容。");
            string cloud = list.Any(t => Guard.InOneDrive(t.Path))
                ? "它在 OneDrive 同步文件夹里：隐藏后，云端的副本会被移到 OneDrive 网页版的回收站，保留大约 30 天。不想留痕迹的话，请到网页版清空回收站。" : "";
            SetText("ModeNote", cloud);
            Show("ModeNote", cloud.Length > 0);
            return AskWith(title, text, "ModePanel", delegate { (low == null ? full : quick).Focus(); }, null, "开始隐藏", "取消");
        }

        // ==================== 锁定与退出 ====================

        // 正在用的空间，布置伪装空间时还有等在外面的真实空间。
        List<Session> Live { get { return new[] { session, outer }.Where(s => s != null).ToList(); } }

        void Release()
        {
            foreach (Session s in Live) s.Dispose();
            session = outer = null;
        }

        async Task Lock()
        {
            if (!await HideOpen(session)) return;
            Release();
            ShowLock(false);
        }

        void Closing(object sender, CancelEventArgs e)
        {
            if (ending) return;
            if (busy)
            {
                e.Cancel = true;
                closeLater = true;
                if (sheet.Asking) sheet.Answer(sheet.Escape);       // 正在等用户回答：当作取消，然后退出
                if (card.Asking) card.Answer(card.Escape);
                return;
            }
            if (!leaving && Live.Any(s => s.Items.Any(i => i.State == ItemState.Open))) { e.Cancel = true; Do(Exit); return; }
            Release();
        }

        async Task Exit()
        {
            foreach (Session s in Live)
            {
                if (await HideOpen(s)) continue;
                int n = s.Items.Count(i => i.State == ItemState.Open);
                if (n == 0) continue;
                if (await AskSafe("还有 " + n + " 个项目没藏回去", "现在退出的话，它们会留在原来的位置，任何人都能看到。", "先不退出", "仍然退出") == 0) return;
            }
            leaving = true;
        }

        // 关机、注销：时间很紧，先把打开着的一次改名收进保险箱，下次解锁后再接着加密。之后 WPF 会自己退出程序。
        void Shutdown()
        {
            if (session == null) return;
            ending = true;
            if (working != null)
            {
                working.Halt = true;
                working.Cancel = true;
                if (!((IAsyncResult)job).AsyncWaitHandle.WaitOne(4000)) return;     // 没停下来，不能同时动别的
            }
            foreach (Session s in Live) { s.BeforeMove = null; s.Stash(); }
        }
    }
}
