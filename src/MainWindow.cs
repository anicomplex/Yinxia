// 主窗口的全部逻辑。外观在 ui.xaml，真正动文件的代码在 Engine.cs。
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Ui = Wpf.Ui.Controls;

namespace HideBox
{
    // 列表里的一行。
    internal sealed class Row
    {
        public Item Item { get; private set; }
        public string Name { get; private set; }
        public string Path { get; private set; }
        public string Detail { get; private set; }
        public string Status { get; private set; }
        public string MainAction { get; private set; }
        public bool Attention { get; private set; }
        public Ui.SymbolRegular Icon { get; private set; }
        public Brush Tint { get; private set; }
        public Brush Tile { get; private set; }

        public Row(Item it)
        {
            Item = it;
            Name = it.Name;
            Path = it.Path;
            bool open = it.State == ItemState.Open;
            bool hidden = it.State == ItemState.Hidden || it.State == ItemState.Purging;
            Detail = Fs.Parent(it.Path) + "  ·  " + (it.IsDir ? it.Files.ToString("N0") + " 个文件  ·  " : "") + Text.Size(it.Bytes)
                + "  ·  " + (it.Mode == HideMode.Full ? "完整加密" : "快速隐藏");
            Status = open ? "已打开，别人能看到" : "上次没做完";
            MainAction = open ? "重新隐藏" : hidden ? "打开" : "继续";
            Attention = !hidden;
            object[] kind = KindOf(it, open);
            Icon = (Ui.SymbolRegular)kind[0];
            Tint = Paint((int)kind[1], 255);
            Tile = Paint((int)kind[1], 34);
        }

        // 按类型区分图标和颜色，一眼能认出来。
        static readonly object[][] kinds =
        {
            new object[] { Ui.SymbolRegular.Image24, 0x0E9F8E, " .jpg .jpeg .png .gif .bmp .webp .heic .tif .tiff .raw .psd .svg " },
            new object[] { Ui.SymbolRegular.Video24, 0x8B5CF6, " .mp4 .mkv .avi .mov .wmv .flv .m4v .webm .ts .rmvb .rm .vob " },
            new object[] { Ui.SymbolRegular.MusicNote224, 0xEC4899, " .mp3 .flac .wav .m4a .aac .ogg .wma .ape " },
            new object[] { Ui.SymbolRegular.FolderZip24, 0xA9731B, " .zip .rar .7z .tar .gz .iso " },
            new object[] { Ui.SymbolRegular.DocumentPdf24, 0xE5484D, " .pdf " },
            new object[] { Ui.SymbolRegular.DocumentTable24, 0x1E9E54, " .xls .xlsx .csv .et " },
            new object[] { Ui.SymbolRegular.SlideText24, 0xEA6A1F, " .ppt .pptx .dps " },
            new object[] { Ui.SymbolRegular.DocumentText24, 0x3B82F6, " .doc .docx .txt .md .rtf .wps " },
            new object[] { Ui.SymbolRegular.AppGeneric24, 0x64748B, " .exe .msi .lnk " }
        };

        static object[] KindOf(Item it, bool open)
        {
            if (it.IsDir) return new object[] { open ? Ui.SymbolRegular.FolderOpen24 : Ui.SymbolRegular.Folder24, 0xDB9A0B };
            string ext = " " + System.IO.Path.GetExtension(it.Name).ToLowerInvariant() + " ";
            return kinds.FirstOrDefault(k => ext.Length > 2 && ((string)k[2]).Contains(ext)) ?? new object[] { Ui.SymbolRegular.Document24, 0x64748B };
        }

        static Brush Paint(int rgb, byte alpha)
        {
            SolidColorBrush b = new SolidColorBrush(Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            b.Freeze();
            return b;
        }
    }

    // 密码输入框。用 Windows 原生密码框：不经过输入法，不能复制，没有撤销记录。加上占位文字和“按住显示”。
    internal sealed class SecretBox
    {
        readonly PasswordBox box = new PasswordBox();
        readonly TextBlock plain = new TextBlock();
        public event Action Changed, Enter;

        public string Text { get { return box.Password; } }

        public SecretBox(ContentControl slot, string placeholder)
        {
            box.Height = 36;
            box.MaxLength = 200;
            box.PasswordChar = '●';
            box.Padding = new Thickness(11, 0, 42, 0);
            box.VerticalAlignment = VerticalAlignment.Stretch;      // 界面库的模板用它决定边框的高度
            box.VerticalContentAlignment = VerticalAlignment.Center;
            box.FocusVisualStyle = null;                            // 有底边的主题色就够了
            InputMethod.SetIsInputMethodEnabled(box, false);
            System.Windows.Automation.AutomationProperties.SetName(box, placeholder);

            TextBlock hint = new TextBlock();
            hint.Text = placeholder;
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            plain.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            plain.TextTrimming = TextTrimming.CharacterEllipsis;
            plain.Visibility = Visibility.Collapsed;
            foreach (TextBlock t in new[] { hint, plain })
            {
                t.Margin = new Thickness(13, 0, 44, 0);
                t.VerticalAlignment = VerticalAlignment.Center;
                t.IsHitTestVisible = false;
            }

            Ui.SymbolIcon icon = new Ui.SymbolIcon();
            icon.Symbol = Ui.SymbolRegular.Eye24;
            icon.FontSize = 16;
            icon.SetResourceReference(Ui.IconElement.ForegroundProperty, "TextFillColorSecondaryBrush");
            Border eye = new Border();
            eye.Child = icon;
            eye.Width = 32; eye.Height = 28;
            eye.Margin = new Thickness(0, 0, 4, 0);
            eye.HorizontalAlignment = HorizontalAlignment.Right;
            eye.Background = Brushes.Transparent;
            eye.Cursor = Cursors.Hand;
            eye.ToolTip = "按住显示密码";
            eye.Visibility = Visibility.Collapsed;
            eye.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; if (eye.CaptureMouse()) Reveal(true); };
            eye.MouseLeftButtonUp += delegate { eye.ReleaseMouseCapture(); };
            eye.LostMouseCapture += delegate { Reveal(false); };

            box.PasswordChanged += delegate
            {
                bool any = box.Password.Length > 0;
                hint.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
                eye.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
                if (Changed != null) Changed();
            };
            box.KeyUp += delegate { if (Changed != null) Changed(); };       // 大写锁定可能变了
            box.KeyDown += delegate (object s, KeyEventArgs e) { if (e.Key == Key.Enter && Enter != null) { e.Handled = true; Enter(); } };

            Grid g = new Grid();
            g.Children.Add(box); g.Children.Add(hint); g.Children.Add(plain); g.Children.Add(eye);
            slot.Content = g;
        }

        void Reveal(bool on)
        {
            plain.Text = on ? box.Password : "";
            plain.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on) { box.Foreground = Brushes.Transparent; box.CaretBrush = Brushes.Transparent; }
            else { box.ClearValue(Control.ForegroundProperty); box.ClearValue(PasswordBox.CaretBrushProperty); }
        }

        public void Clear() { box.Clear(); }
        public void Focus() { box.Focus(); box.SelectAll(); }
    }

    internal sealed class MainWindow
    {
        public readonly Window Window;

        readonly SecretBox pass1, pass2, oldPass, newPass1, newPass2;
        readonly DispatcherTimer settle = new DispatcherTimer();
        Session session;                    // null 表示锁着
        List<string> asks;                  // 右键菜单、拖放、命令行传来的请求，格式见 Program.Parse
        bool creating, busy, leaving, ending, closeLater;
        Op working;                         // 正在后台做的操作
        Task job;

        public MainWindow(Application app, List<string> asks)
        {
            this.asks = asks;
            Wpf.Ui.Markup.ThemesDictionary theme = new Wpf.Ui.Markup.ThemesDictionary();
            theme.Theme = SystemTheme();
            app.Resources.MergedDictionaries.Add(theme);
            app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
            using (MemoryStream m = new MemoryStream(Program.Resource("ui.xaml"))) Window = (Window)XamlReader.Load(m);
            app.MainWindow = Window;

            BitmapFrame icon = BitmapFrame.Create(new MemoryStream(Program.Resource("icon.ico")), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Window.Icon = icon;
            Ui.ImageIcon small = new Ui.ImageIcon();
            small.Source = icon.Decoder.Frames.FirstOrDefault(f => f.PixelWidth == 32) ?? icon;
            Get<Ui.TitleBar>("Bar").Icon = small;
            Window.TaskbarItemInfo = new TaskbarItemInfo();

            pass1 = new SecretBox(Get<ContentControl>("Pass1"), "密码");
            pass2 = new SecretBox(Get<ContentControl>("Pass2"), "再输入一次");
            oldPass = new SecretBox(Get<ContentControl>("OldPass"), "当前密码");
            newPass1 = new SecretBox(Get<ContentControl>("NewPass1"), "新密码（至少 6 位）");
            newPass2 = new SecretBox(Get<ContentControl>("NewPass2"), "再输入一次新密码");
            pass1.Changed += delegate { LockNote(null); };
            pass1.Enter += delegate { if (creating && pass2.Text.Length == 0) pass2.Focus(); else Do(EnterPassword); };
            pass2.Enter += delegate { Do(EnterPassword); };
            newPass1.Changed += delegate { bool weak; Note("PasswordNote", newPass1.Text.Length == 0 ? "" : Strength(newPass1.Text, out weak), false); };

            OnClick("LockButton", delegate { Do(EnterPassword); });
            OnClick("LockNowButton", delegate { Do(Lock); });
            OnClick("SettingsButton", delegate { Do(Settings); });
            OnClick("HideAll", delegate { Do(async delegate { if (await HideOpen()) Toast("都藏好了，原位置看不到它们了"); }); });
            foreach (string b in new[] { "AddFolder", "AddFolder2" }) OnClick(b, delegate { Pick(true); });
            foreach (string b in new[] { "AddFile", "AddFile2" }) OnClick(b, delegate { Pick(false); });
            OnClick("ChangePassword", delegate { next = ChangePassword; Answer(0); });
            OnClick("RemoveAll", delegate { next = Remove; Answer(0); });
            Get<ToggleButton>("MenuSwitch").Click += delegate { ToggleMenu(); };
            Get<ItemsControl>("List").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(RowClick));

            settle.Interval = TimeSpan.FromMilliseconds(400);       // 一次选中多个文件时，请求是一个一个到的，等齐了再处理
            settle.Tick += delegate { settle.Stop(); Next(); };

            Window.PreviewKeyDown += KeyDown;
            Window.DragEnter += DragOver;
            Window.DragOver += DragOver;
            Window.DragLeave += delegate (object s, DragEventArgs e)
            {
                Point p = e.GetPosition(Window);
                if (p.X <= 0 || p.Y <= 0 || p.X >= Window.ActualWidth || p.Y >= Window.ActualHeight) Show("DropHint", false);
            };
            Window.Drop += Drop;
            Window.Closing += Closing;
            Window.SourceInitialized += delegate
            {
                HwndSource.FromHwnd(new WindowInteropHelper(Window).Handle).AddHook(Hook);
                ApplyTheme();
            };
            Window.Loaded += delegate { Shell.RepairMenu(); pass1.Focus(); };
            app.SessionEnding += delegate { Shutdown(); };

            ShowLock();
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

        // 淡入，稍微往上移。
        static void FadeIn(UIElement e, double rise)
        {
            Duration d = new Duration(TimeSpan.FromMilliseconds(180));
            e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d));
            TranslateTransform t = new TranslateTransform();
            e.RenderTransform = t;
            DoubleAnimation up = new DoubleAnimation(rise, 0, d);
            up.EasingFunction = new CubicEase();
            up.Completed += delegate
            {
                AdornerLayer l = AdornerLayer.GetAdornerLayer(e);       // 键盘焦点框是动画途中定的位，停下来后重新对齐
                if (l != null) l.Update();
            };
            t.BeginAnimation(TranslateTransform.YProperty, up);
        }

        // ==================== 主题 ====================

        static ApplicationTheme SystemTheme()
        {
            if (SystemParameters.HighContrast) return ApplicationTheme.HighContrast;
            object light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            return object.Equals(light, 0) ? ApplicationTheme.Dark : ApplicationTheme.Light;
        }

        static void ApplyTheme() { ApplicationThemeManager.Apply(SystemTheme(), Ui.WindowBackdropType.Mica, true); }

        IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            // 系统切换了亮色/暗色，或者换了主题色
            if (msg == 0x31A || msg == 0x320 || (msg == 0x1A && l != IntPtr.Zero && Marshal.PtrToStringUni(l) == "ImmersiveColorSet"))
                Window.Dispatcher.BeginInvoke(new Action(ApplyTheme));
            return IntPtr.Zero;
        }

        // ==================== 对话框与进度 ====================

        TaskCompletionSource<int> answer;       // 正在等用户回答
        Func<Task<bool>> accept;                // 点第一个按钮时先检查，返回 false 则不关闭
        int escape;                             // 按 Esc 相当于点哪个按钮
        Func<Task> next;                        // 设置窗口关掉之后接着做什么

        static readonly string[] panels = { "ModePanel", "WorkPanel", "PasswordPanel", "SettingsPanel" };

        void OpenCard(string title, string text, string panel)
        {
            SetText("CardTitle", title);
            SetText("CardText", text ?? "");
            Show("CardText", !string.IsNullOrEmpty(text));
            foreach (string p in panels) Show(p, p == panel);
            Get<UniformGrid>("CardButtons").Children.Clear();
            if (Get<UIElement>("Overlay").Visibility == Visibility.Visible) return;
            Show("Overlay", true);
            Get<UIElement>("Overlay").BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(120))));
            FadeIn(Get<UIElement>("Card"), 12);
        }

        void CloseCard()
        {
            Show("Overlay", false);
            if (session == null) pass1.Focus();
        }

        Ui.Button AddButton(string text, bool primary, Action click)
        {
            Ui.Button b = new Ui.Button();
            b.Content = text;
            b.Appearance = primary ? Ui.ControlAppearance.Primary : Ui.ControlAppearance.Secondary;
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.Margin = new Thickness(4, 0, 4, 0);
            b.Click += delegate { click(); };
            Get<UniformGrid>("CardButtons").Children.Add(b);
            return b;
        }

        // 问用户一个问题，返回点了第几个按钮。第一个是主要按钮，最后一个对应 Esc。
        Task<int> Ask(string title, string text, params string[] buttons) { return AskWith(title, text, null, null, buttons); }

        Task<int> AskWith(string title, string text, string panel, Func<Task<bool>> check, params string[] buttons)
        {
            OpenCard(title, text, panel);
            answer = new TaskCompletionSource<int>();
            accept = check;
            escape = buttons.Length - 1;
            for (int i = 0; i < buttons.Length; i++)
            {
                int n = i;
                Ui.Button b = AddButton(buttons[i], i == 0, delegate { Answer(n); });
                if (i == 0 && panel == null) b.Loaded += delegate { b.Focus(); };
            }
            if (panel != null) Window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
            {
                if (panel == "PasswordPanel") oldPass.Focus(); else Get<FrameworkElement>(panel).MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }));
            return answer.Task;
        }

        async void Answer(int i)
        {
            TaskCompletionSource<int> a = answer;
            if (a == null) return;
            if (i == 0 && accept != null)
            {
                UIElement buttons = Get<UIElement>("CardButtons");
                if (!buttons.IsEnabled) return;
                buttons.IsEnabled = false;
                bool ok;
                try { ok = await accept(); }
                finally { buttons.IsEnabled = true; }
                if (!ok || answer != a) return;
            }
            answer = null;
            accept = null;
            CloseCard();
            a.SetResult(i);
        }

        void KeyDown(object sender, KeyEventArgs e)
        {
            if (answer == null || Get<UIElement>("Overlay").Visibility != Visibility.Visible) return;
            if (e.Key == Key.Escape) { e.Handled = true; Answer(escape); }
            else if (e.Key == Key.Enter && !(Keyboard.FocusedElement is Ui.Button)) { e.Handled = true; Answer(0); }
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
                    cancel = AddButton("取消", false, delegate { op.Cancel = true; });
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
            if (cancel != null) CloseCard();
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
            t.Visibility = Visibility.Visible;
            DoubleAnimationUsingKeyFrames a = new DoubleAnimationUsingKeyFrames();
            a.KeyFrames.Add(new LinearDoubleKeyFrame(0, TimeSpan.Zero));
            a.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromMilliseconds(150)));
            a.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromMilliseconds(4000)));
            a.KeyFrames.Add(new LinearDoubleKeyFrame(0, TimeSpan.FromMilliseconds(4400)));
            t.BeginAnimation(UIElement.OpacityProperty, a);
        }

        // ==================== 解锁 ====================

        void ShowLock()
        {
            creating = !Session.AnyVault();
            pass1.Clear(); pass2.Clear();
            SetText("LockTitle", creating ? "设置密码" : "已锁定");
            Get<ContentControl>("LockButton").Content = creating ? "开始使用" : "解锁";
            Show("Pass2", creating);
            Show("LockWarning", creating);
            LockHint();
            LockNote(null);
            Show("MainView", false);
            Show("LockView", true);
            FadeIn(Get<UIElement>("LockView"), 8);
            pass1.Focus();
        }

        void LockHint()
        {
            string s = creating ? "以后用它打开隐藏的文件和文件夹" : "输入密码，查看并打开隐藏的项目";
            string show = asks.LastOrDefault(a => a[0] == 'S');
            List<string> hide = asks.Where(a => a[0] == 'H').ToList();
            if (!creating && show != null) s = "输入密码，打开" + Quote(show.Substring(1)) + "里隐藏的项目";
            else if (!creating && hide.Count > 0) s = "输入密码，隐藏" + Quote(Fs.NameOf(hide[0].Substring(1).TrimEnd('\\'))) + (hide.Count > 1 ? "等 " + hide.Count + " 项" : "");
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
            string pw = pass1.Text;
            if (creating && pw.Length < 6) { LockNote("密码至少要 6 位"); pass1.Focus(); return; }
            if (creating && pw != pass2.Text) { LockNote("两次输入的密码不一样"); pass2.Focus(); return; }
            if (pw.Length == 0) { LockNote("请输入密码"); pass1.Focus(); return; }

            Session s = null;
            if (creating)
            {
                Exception e = await Work("第一次使用，正在准备", delegate (Op op)
                {
                    op.Stage = "正在用临时文件做一遍安全自检";
                    SelfCheck.Run(new Volume(Volume.RootOf(Places.ProfileBase)));
                    op.Stage = "正在创建保险箱";
                    s = Session.Create(pw);
                });
                if (e != null) { await Ask("没能开始", Explain(e), "知道了"); return; }
            }
            else
            {
                ButtonBase b = Get<ButtonBase>("LockButton");
                b.IsEnabled = false;
                b.Content = "正在解锁…";
                Exception bad = null;
                try { s = await Task.Run(delegate { return Session.Unlock(pw); }); }
                catch (Exception e) { bad = e; }
                b.IsEnabled = true;
                b.Content = "解锁";
                if (bad != null) { LockNote(Explain(bad)); return; }
                if (s == null) { LockNote("密码不对，请再试一次"); Shake(); pass1.Focus(); return; }
            }

            session = s;
            session.FirstUse = SelfCheck.Run;
            session.BeforeMove = Shell.LeaveFolder;
            pass1.Clear(); pass2.Clear();
            Show("LockView", false);
            Show("MainView", true);
            Refresh();
            FadeIn(Get<UIElement>("MainView"), 8);
            if (session.Problems.Count > 0) await Ask("有的磁盘没能打开", string.Join("\n\n", session.Problems.ToArray()), "知道了");
            await Finish();
        }

        void Shake()
        {
            DoubleAnimationUsingKeyFrames a = new DoubleAnimationUsingKeyFrames();
            double[] x = { 0, -8, 8, -5, 5, 0 };
            for (int i = 0; i < x.Length; i++) a.KeyFrames.Add(new LinearDoubleKeyFrame(x[i], TimeSpan.FromMilliseconds(i * 55)));
            TranslateTransform t = new TranslateTransform();
            Get<UIElement>("Pass1").RenderTransform = t;
            t.BeginAnimation(TranslateTransform.XProperty, a);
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

        void Refresh()
        {
            if (session == null) return;
            List<Item> items = session.Items;
            Get<ItemsControl>("List").ItemsSource = items.Select(i => new Row(i)).ToList();
            bool any = items.Count > 0;
            Show("Empty", !any);
            Show("AddBar", any);
            Show("ListScroll", any);
            SetText("Count", any ? items.Count.ToString() : "");
            int open = items.Count(i => i.State == ItemState.Open);
            Show("OpenBar", open > 0);
            SetText("OpenText", "有 " + open + " 个项目打开着，现在任何人都能看到。用完记得藏回去，关闭窗口时也会自动藏好。");
        }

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
                    if (await Rehide(it)) Toast(Quote(it.Name) + "藏好了，原位置看不到它了");
                    break;
                case ItemState.Hidden:
                case ItemState.Purging:
                    if (!await OpenItem(it)) break;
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

        async Task<bool> Rehide(Item it)
        {
            if (!await Try("正在隐藏" + Quote(it.Name), delegate (Op op) { session.Rehide(it, op); })) return false;
            Shell.Changed(it.Path);
            Shell.ForgetRecent(it.Path);
            return true;
        }

        // 把打开着的全部藏回去，从最里层开始。有一个没藏成就停下，返回 false。
        async Task<bool> HideOpen()
        {
            foreach (Item it in session.Items.Where(i => i.State == ItemState.Open).OrderByDescending(i => i.RelPath.Length).ToList())
                if (it.State == ItemState.Open && !await Rehide(it)) return false;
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
            Show("DropHint", ok);
            e.Handled = true;
        }

        void Drop(object sender, DragEventArgs e)
        {
            Show("DropHint", false);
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
            SetText("ModeFullText", "内容和名字全部加密，拆下硬盘也读不出来。" + (low == null
                ? (seconds < 60 ? "不到 1 分钟就能完成" : "大概需要 " + Left(seconds).Replace("约 ", "")) + "，期间要占用 " + Text.Size(list.Max(t => t.Survey.Bytes)) + " 空闲空间，完成后归还。"
                : low + "。"));
            SetText("ModeQuickText", "几乎马上完成，不占空间，适合特别大的文件夹。名字和每个文件的开头会加密，普通软件搜不到也打不开；但懂行的人用专业工具，有可能恢复出一部分内容。");
            string cloud = list.Any(t => Guard.InOneDrive(t.Path))
                ? "它在 OneDrive 同步文件夹里：隐藏后，云端的副本会被移到 OneDrive 网页版的回收站，保留大约 30 天。不想留痕迹的话，请到网页版清空回收站。" : "";
            SetText("ModeNote", cloud);
            Show("ModeNote", cloud.Length > 0);
            return AskWith(title, text, "ModePanel", null, "开始隐藏", "取消");
        }

        // ==================== 设置 ====================

        async Task Settings()
        {
            Get<ToggleButton>("MenuSwitch").IsChecked = Shell.MenuInstalled;
            SetText("VaultPaths", string.Join("\n", session.Stores.Select(s => Fs.Parent(s.Dir)).Distinct().ToArray()));
            bool any = session.Items.Count > 0;
            Get<UIElement>("RemoveAll").IsEnabled = !any;
            SetText("RemoveHint", any ? "要先把列表里的项目都“永久放回原处”，才能移除" : "删掉保险箱和右键菜单，不留痕迹。之后把 HideBox.exe 删掉就行了");
            SetText("About", "隐匣 1.0  ·  界面使用开源项目 WPF UI（MIT 许可）");
            next = null;
            await AskWith("设置", null, "SettingsPanel", null, "完成");
            if (next != null) await next();
        }

        void ToggleMenu()
        {
            ToggleButton t = Get<ToggleButton>("MenuSwitch");
            try { Shell.SetMenu(t.IsChecked == true); }
            catch (Exception) { t.IsChecked = Shell.MenuInstalled; }
        }

        async Task ChangePassword()
        {
            oldPass.Clear(); newPass1.Clear(); newPass2.Clear();
            Note("PasswordNote", "", false);
            List<string> failed = null;
            int r = await AskWith("修改密码", "新密码同样没有找回办法，请务必记牢。", "PasswordPanel", async delegate
            {
                string a = oldPass.Text, b = newPass1.Text;
                if (a.Length == 0) { Note("PasswordNote", "请输入当前密码", true); oldPass.Focus(); return false; }
                if (b.Length < 6) { Note("PasswordNote", "新密码至少要 6 位", true); newPass1.Focus(); return false; }
                if (b != newPass2.Text) { Note("PasswordNote", "两次输入的新密码不一样", true); newPass2.Focus(); return false; }
                Note("PasswordNote", "正在修改…", false);
                bool right = false;
                Exception bad = null;
                try { await Task.Run(delegate { right = session.CheckPassword(a); if (right) failed = session.ChangePassword(b); }); }
                catch (Exception x) { bad = x; }
                if (bad != null) { Note("PasswordNote", "没有改成，旧密码照旧。" + Explain(bad), true); return false; }
                if (!right) { Note("PasswordNote", "当前密码不对", true); oldPass.Focus(); return false; }
                return true;
            }, "修改", "取消");
            oldPass.Clear(); newPass1.Clear(); newPass2.Clear();
            if (r != 0) return;
            if (failed.Count > 0) await Ask("密码改好了，但有的磁盘没改成", string.Join("、", failed.ToArray()) + " 上的保险箱还没换成新密码。下次用新密码解锁时会自动换；如果到时看不到上面的项目，请用旧密码再试。", "知道了");
            else Toast("密码改好了");
        }

        async Task Remove()
        {
            if (await Ask("不再使用隐匣？", "会删掉空的保险箱、密码信息和右键菜单。以后想再用，重新打开 HideBox.exe 设置密码就行。", "移除", "取消") != 0) return;
            Exception e = await Work("正在移除", delegate (Op op) { session.Destroy(); Shell.SetMenu(false); });
            if (e != null) { await Ask("没能完成", Explain(e), "知道了"); return; }
            await Ask("已经移除", "现在可以把 HideBox.exe 删掉了。", "退出");
            leaving = true;
        }

        // ==================== 锁定与退出 ====================

        async Task Lock()
        {
            if (!await HideOpen()) return;
            session.Dispose();
            session = null;
            ShowLock();
        }

        void Closing(object sender, CancelEventArgs e)
        {
            if (ending) return;
            if (busy)
            {
                e.Cancel = true;
                closeLater = true;
                if (answer != null) Answer(escape);     // 正在等用户回答：当作取消，然后退出
                return;
            }
            if (!leaving && session != null && session.Items.Any(i => i.State == ItemState.Open)) { e.Cancel = true; Do(Exit); return; }
            if (session != null) { session.Dispose(); session = null; }
        }

        async Task Exit()
        {
            if (!await HideOpen())
            {
                int n = session.Items.Count(i => i.State == ItemState.Open);
                if (n > 0)
                {
                    Task<int> t = Ask("还有 " + n + " 个项目没藏回去", "现在退出的话，它们会留在原来的位置，任何人都能看到。", "先不退出", "仍然退出");
                    escape = 0;
                    if (await t == 0) return;
                }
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
            session.BeforeMove = null;
            session.Stash();
        }
    }
}
