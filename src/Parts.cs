// 界面用的几个零件：列表里的一行、密码框、对话框。
using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ui = Wpf.Ui.Controls;

namespace HideBox
{
    // 列表里的一行。
    internal sealed class Row : INotifyPropertyChanged
    {
        public readonly Item Item;
        public string Name { get; private set; }
        public string Path { get; private set; }
        public string Detail { get; private set; }
        public string Status { get; private set; }
        public string MainAction { get; private set; }
        public bool Attention { get; private set; }
        public Ui.SymbolRegular Icon { get; private set; }
        public Brush Tint { get; private set; }
        public Brush Tile { get; private set; }

        public bool Leaving;        // 已经从列表里去掉，正在淡出
        string seen;

        public event PropertyChangedEventHandler PropertyChanged;

        public Row(Item it) { Item = it; Update(); }

        // 项目变了就更新显示。
        public void Update()
        {
            Item it = Item;
            string now = it.State + "|" + it.Path + "|" + it.Files + "|" + it.Bytes + "|" + it.Mode;
            if (now == seen) return;
            seen = now;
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
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(""));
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
        readonly TextBlock plain = new TextBlock(), hint = new TextBlock();
        public event Action Changed, Enter;

        public string Text { get { return box.Password; } set { box.Password = value; } }

        // 占位文字，也是读屏软件念的名字。
        public string Label { set { hint.Text = value; System.Windows.Automation.AutomationProperties.SetName(box, value); } }

        public SecretBox(ContentControl slot, string label)
        {
            box.Height = 36;
            box.MaxLength = 200;
            box.PasswordChar = '●';
            box.Padding = new Thickness(11, 0, 42, 0);
            box.VerticalAlignment = VerticalAlignment.Stretch;      // 界面库的模板用它决定边框的高度
            box.VerticalContentAlignment = VerticalAlignment.Center;
            box.FocusVisualStyle = null;                            // 有底边的主题色就够了
            InputMethod.SetIsInputMethodEnabled(box, false);
            Label = label;
            System.Windows.Automation.AutomationProperties.SetAutomationId(box, slot.Name);
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextControlPlaceholderForeground");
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
            box.KeyUp += delegate (object s, KeyEventArgs e) { if (e.Key == Key.CapsLock && Changed != null) Changed(); };       // 说明文字里会提到大写锁定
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

    // 盖在窗口上的对话框：变暗的背景、中间一张卡片、底部一排按钮。里面放什么由调用的人决定。
    internal sealed class Dialog
    {
        readonly FrameworkElement overlay, card, buttons;
        readonly Action moved;                  // 打开或者关掉之后要做的事
        IInputElement from;                     // 打开之前焦点在哪儿，关掉之后还回去
        TaskCompletionSource<int> answer;       // 正在等用户回答
        Func<Task<bool>> accept;                // 点第一个按钮时先检查，返回 false 则不关闭

        public int Escape;                      // 按 Esc 相当于点哪个按钮
        public bool IsOpen { get; private set; }
        public bool Asking { get { return answer != null; } }

        public Dialog(FrameworkElement overlay, FrameworkElement card, FrameworkElement buttons, Action moved)
        {
            this.overlay = overlay; this.card = card; this.buttons = buttons; this.moved = moved;
            card.Focusable = true;
            card.FocusVisualStyle = null;
        }

        public void Open()
        {
            ((UniformGrid)buttons).Children.Clear();
            if (IsOpen) return;
            IsOpen = true;
            from = Keyboard.FocusedElement;
            overlay.IsHitTestVisible = true;
            bool still = overlay.Visibility == Visibility.Visible;      // 上一个还没完全消失，直接接上，免得闪一下
            overlay.Visibility = Visibility.Visible;
            card.Focus();       // 键盘也只管对话框里面
            moved();
            if (still)
            {
                overlay.BeginAnimation(UIElement.OpacityProperty, null);
                overlay.Opacity = 1;
                return;
            }
            Motion.Fade(overlay, 0, 1, 130, 0, null);
            Motion.Scale(card, 0.94, 1, 240, Motion.Out, delegate { Motion.Realign(card); });
        }

        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            overlay.IsHitTestVisible = false;
            if (from == null || !from.Focus()) Keyboard.ClearFocus();
            Motion.Fade(overlay, overlay.Opacity, 0, 110, 0, delegate { if (!IsOpen) overlay.Visibility = Visibility.Collapsed; });
            moved();
        }

        public Ui.Button Add(string text, bool primary, Action click)
        {
            Ui.Button b = new Ui.Button();
            b.Content = text;
            b.Appearance = primary ? Ui.ControlAppearance.Primary : Ui.ControlAppearance.Secondary;
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.Margin = new Thickness(4, 0, 4, 0);
            b.Click += delegate { click(); };
            ((UniformGrid)buttons).Children.Add(b);
            return b;
        }

        // 等用户点一个按钮，返回第几个。第一个是主要按钮，最后一个对应 Esc。focus 为空时焦点放在第一个按钮上。
        public Task<int> Ask(Action focus, Func<Task<bool>> check, params string[] choices)
        {
            answer = new TaskCompletionSource<int>();
            accept = check;
            Escape = choices.Length - 1;
            for (int i = 0; i < choices.Length; i++)
            {
                int n = i;
                Ui.Button b = Add(choices[i], i == 0, delegate { Answer(n); });
                System.Windows.Automation.AutomationProperties.SetAutomationId(b, card.Name + i);
                if (i == 0 && focus == null) b.Loaded += delegate { b.Focus(); };
            }
            if (focus != null) card.Dispatcher.BeginInvoke(DispatcherPriority.Input, focus);
            return answer.Task;
        }

        public async void Answer(int i)
        {
            TaskCompletionSource<int> a = answer;
            if (a == null || !buttons.IsEnabled) return;        // 正在检查、保存的时候，什么键都不理，免得以为取消了
            if (i == 0 && accept != null)
            {
                buttons.IsEnabled = false;
                bool ok;
                try { ok = await accept(); }
                finally { buttons.IsEnabled = true; }
                if (!ok || answer != a) return;
            }
            answer = null;
            accept = null;
            Close();
            a.SetResult(i);
        }

        // 返回这个按键是不是归对话框管。
        public bool Key(KeyEventArgs e)
        {
            if (!IsOpen) return false;
            object at = Keyboard.FocusedElement;
            if (answer == null || at is ComboBoxItem) return true;      // 下拉列表自己会处理
            if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Answer(Escape); }
            else if (e.Key == System.Windows.Input.Key.Enter && !(at is Button)) { e.Handled = true; Answer(0); }
            return true;
        }
    }
}
