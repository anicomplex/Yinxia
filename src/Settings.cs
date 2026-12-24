// 设置页，以及生成密码、密码提示、打印密码卡、伪装空间。MainWindow 的另一半。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ui = Wpf.Ui.Controls;

namespace HideBox
{
    internal sealed partial class MainWindow
    {
        // ==================== 设置页 ====================

        static TextBlock Label(string text, double size, string color)
        {
            TextBlock t = new TextBlock();
            t.Text = text;
            t.FontSize = size;
            t.TextWrapping = TextWrapping.Wrap;
            t.SetResourceReference(TextBlock.ForegroundProperty, color);
            return t;
        }

        static void Head(Panel p, string text)
        {
            TextBlock t = Label(text, 14, "TextFillColorPrimaryBrush");
            t.FontWeight = FontWeights.SemiBold;
            t.Margin = new Thickness(2, p.Children.Count == 0 ? 6 : 22, 0, 8);
            p.Children.Add(t);
        }

        // 设置页的一行：左边图标和说明，右边一个控件。below：控件太宽时放在下面。
        static Border Line(Panel p, Ui.SymbolRegular symbol, string title, string caption, FrameworkElement control, bool below)
        {
            Ui.SymbolIcon icon = new Ui.SymbolIcon();
            icon.Symbol = symbol;
            icon.FontSize = 20;
            icon.Margin = new Thickness(2, 0, 16, 0);
            icon.VerticalAlignment = below ? VerticalAlignment.Top : VerticalAlignment.Center;
            icon.SetResourceReference(Ui.IconElement.ForegroundProperty, "TextFillColorPrimaryBrush");
            StackPanel words = new StackPanel();
            words.VerticalAlignment = VerticalAlignment.Center;
            words.Children.Add(Label(title, 14, "TextFillColorPrimaryBrush"));
            TextBlock c = Label(caption, 12, "TextFillColorSecondaryBrush");
            c.LineHeight = 18;
            c.Margin = new Thickness(0, 2, 0, 0);
            words.Children.Add(c);
            DockPanel d = new DockPanel();
            DockPanel.SetDock(icon, Dock.Left);
            d.Children.Add(icon);
            if (below) words.Children.Add(control);
            else if (control != null)
            {
                DockPanel.SetDock(control, Dock.Right);
                control.VerticalAlignment = VerticalAlignment.Center;
                control.Margin = new Thickness(20, 0, 0, 0);
                d.Children.Add(control);
            }
            d.Children.Add(words);
            Border b = new Border();
            b.Child = d;
            b.CornerRadius = new CornerRadius(8);
            b.BorderThickness = new Thickness(1);
            b.Padding = new Thickness(16, 13, 16, 13);
            b.Margin = new Thickness(0, 0, 0, 4);
            b.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
            b.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
            p.Children.Add(b);
            return b;
        }

        Ui.Button Button(string text, string id, Func<Task> action)
        {
            Ui.Button b = new Ui.Button();
            b.Content = text;
            b.MinWidth = 76;
            AutomationProperties.SetAutomationId(b, id);
            b.Click += delegate { Do(action); };
            return b;
        }

        static Ui.ToggleSwitch Switch(string name, string id, bool on, Action<bool> change)
        {
            Ui.ToggleSwitch t = new Ui.ToggleSwitch();
            t.OnContent = "开"; t.OffContent = "关";
            t.IsChecked = on;
            AutomationProperties.SetName(t, name);
            AutomationProperties.SetAutomationId(t, id);
            t.Checked += delegate { change(true); };        // 不用 Click：读屏软件切换开关时没有点击
            t.Unchecked += delegate { change(false); };
            return t;
        }

        // 按现在的情况把设置页重新摆一遍。
        void Settings()
        {
            StackPanel p = Get<StackPanel>("SettingsList");
            DependencyObject at = Keyboard.FocusedElement as DependencyObject;
            string id = at == null ? "" : AutomationProperties.GetAutomationId(at);
            p.Children.Clear();

            Head(p, "外观");
            WrapPanel colors = new WrapPanel();
            colors.Margin = new Thickness(-14, 8, -14, -6);
            foreach (Scheme x in Scheme.All.Concat(new[] { Scheme.FromWindows() }))
            {
                Scheme s = x;
                RadioButton b = new RadioButton();
                b.Style = (Style)Window.FindResource("Swatch");
                b.Content = s.Name;
                b.Background = Look.Gradient(new Point(1, 1), s.Brand);
                b.GroupName = "Scheme";
                b.IsChecked = Look.Now.Id == s.Id;
                AutomationProperties.SetAutomationId(b, "Scheme-" + s.Id);
                b.Checked += delegate { Restyle(b, delegate { Look.Id = s.Id; }); };
                colors.Children.Add(b);
            }
            Line(p, Ui.SymbolRegular.Color24, "配色", "按钮、标志和背景的颜色", colors, true);

            StackPanel modes = new StackPanel();
            modes.Orientation = Orientation.Horizontal;
            for (int i = 0; i < 3; i++)
            {
                int mode = i;
                RadioButton b = new RadioButton();
                b.Style = (Style)Window.FindResource("Segment");
                b.Content = new[] { "跟随系统", "浅色", "深色" }[i];
                b.GroupName = "Shade";
                b.IsChecked = Look.Mode == i;
                AutomationProperties.SetAutomationId(b, "Shade-" + i);
                b.Checked += delegate { Restyle(b, delegate { Look.Mode = mode; }); };
                modes.Children.Add(b);
            }
            Border groove = new Border();
            groove.CornerRadius = new CornerRadius(7);
            groove.Padding = new Thickness(3);
            groove.SetResourceReference(Border.BackgroundProperty, "ControlAltFillColorTertiaryBrush");
            groove.Child = modes;
            Line(p, Ui.SymbolRegular.DarkTheme24, "明暗", "跟着 Windows 变，或者固定用一种", groove, false);
            Line(p, Ui.SymbolRegular.PlayCircle24, "动效", SystemParameters.ClientAreaAnimation ? "开合、切换、换配色时的动画" : "Windows 里关掉了“动画效果”，所以现在没有动画",
                Switch("动效", "MotionSwitch", Look.Motion, delegate (bool on) { Look.Motion = on; Look.Save(); Drift(); }), false);

            string hint = Session.Hint();
            bool none = session.NoPassword;
            Head(p, "密码");
            Line(p, Ui.SymbolRegular.Key24, "密码", none ? "没有设置。谁打开隐匣，都能看到并打开里面的东西" : "很快就能改完，不需要重新加密文件。新密码留空，就是清除密码", Button(none ? "设置" : "修改", "ChangePassword", ChangePassword), false);
            if (!none)
            {
                Line(p, Ui.SymbolRegular.Lightbulb24, "密码提示", hint.Length > 0 ? hint : "没有设置。输错密码时显示，帮你想起来", Button(hint.Length > 0 ? "修改" : "设置", "EditHint", EditHint), false);
                Line(p, Ui.SymbolRegular.Print24, "密码卡", "把密码打印在纸上收好。忘了密码，没有别的办法找回", Button("打印", "PrintCard", Print), false);
            }

            Head(p, "伪装空间");
            if (!session.HasDecoy)
            {
                Ui.Button make = Button("设置", "MakeDecoy", MakeDecoy);
                make.IsEnabled = !none;
                Line(p, Ui.SymbolRegular.Incognito24, "伪装空间", (none ? "要先设置密码，才能用。" : "没有设置。") + "别人逼你说出密码时，告诉他另一个“警报密码”，打开的是一个假的保险箱", make, false);
            }
            else DecoyLines(p);

            Head(p, "其他");
            Line(p, Ui.SymbolRegular.CursorClick24, "资源管理器右键菜单", "右键文件：用隐匣隐藏；右键空白处：打开这里隐藏的项目。Windows 11 上在“显示更多选项”里",
                Switch("资源管理器右键菜单", "MenuSwitch", Shell.MenuInstalled, ToggleMenu), false);
            TextBlock paths = Label(string.Join("\n", session.Stores.Select(s => Fs.Parent(s.Dir)).Distinct().ToArray()), 12, "TextFillColorSecondaryBrush");
            paths.Margin = new Thickness(0, 6, 0, 0);
            Line(p, Ui.SymbolRegular.Storage24, "加密数据的位置", "千万不要删除或移动这里的东西，隐藏的文件都在里面", paths, true);
            bool any = session.Items.Count > 0, decoy = session.HasDecoy;
            Ui.Button remove = Button("移除", "RemoveAll", Remove);
            remove.IsEnabled = !any && !decoy;
            Line(p, Ui.SymbolRegular.Delete24, "不再使用隐匣", any ? "要先把列表里的项目都“永久放回原处”，才能移除" : decoy ? "要先关闭伪装空间，才能移除" : "删掉保险箱、密码信息和右键菜单。之后把 HideBox.exe 删掉就行了", remove, false);

            TextBlock about = Label("隐匣 1.1  ·  界面使用开源项目 WPF UI（MIT 许可）", 12, "TextFillColorTertiaryBrush");
            about.Margin = new Thickness(2, 18, 0, 0);
            p.Children.Add(about);

            // 焦点回到原来那个按钮，用键盘的人不用从头再来
            Control same = p.Children.OfType<Border>().SelectMany(b => ((Panel)b.Child).Children.OfType<Control>()).FirstOrDefault(c => id.Length > 0 && AutomationProperties.GetAutomationId(c) == id);
            if (same != null) same.Focus();
        }

        void DecoyLines(Panel p)
        {
            int count, tries;
            try { using (Session d = session.OpenDecoy()) { count = d.Items.Count; tries = d.Stores[0].Key.Tries; } }
            catch (HbException e)
            {
                Line(p, Ui.SymbolRegular.Incognito24, "伪装空间", "现在打不开：" + e.Message, null, false);
                return;
            }
            Line(p, Ui.SymbolRegular.Incognito24, "警报密码", "输入它，打开的是伪装空间。有人进去过，下次解锁时会告诉你", Button("修改", "ChangeAlarm", ChangeAlarm), false);
            ComboBox box = new ComboBox();
            box.MinWidth = 236;
            foreach (string t in tryNames) box.Items.Add(t);
            box.SelectedIndex = Math.Max(0, Array.IndexOf(tryCounts, tries));
            AutomationProperties.SetName(box, "输错密码时");
            AutomationProperties.SetAutomationId(box, "ChangeTries");
            box.SelectionChanged += delegate { int n = tryCounts[box.SelectedIndex]; Do(async delegate { await Try("正在保存", delegate (Op op) { session.DecoyTries = n; }); }); };
            Line(p, Ui.SymbolRegular.QuestionCircle24, "输错密码时", "让乱试密码的人也进到伪装空间里", box, false);
            Line(p, Ui.SymbolRegular.FolderOpen24, "里面的东西", count == 0 ? "现在是空的，最好放几样普通的文件，看起来才像真的" : "现在有 " + count + " 个项目", Button("进去布置", "Arrange", Arrange), false);
            Line(p, Ui.SymbolRegular.DismissCircle24, "关闭伪装空间", "警报密码以后不再有用", Button("关闭", "CloseDecoy", CloseDecoy), false);
        }

        void ToggleMenu(bool on)
        {
            if (on == Shell.MenuInstalled) return;
            try { Shell.SetMenu(on); }
            catch (Exception) { Settings(); }
        }

        async Task Remove()
        {
            if (await Ask("不再使用隐匣？", "会删掉空的保险箱、密码信息和右键菜单。以后想再用，重新打开 HideBox.exe 就行。", "移除", "取消") != 0) return;
            Exception e = await Work("正在移除", delegate (Op op) { session.Destroy(); Shell.SetMenu(false); Look.Forget(); });
            if (e != null) { await Ask("没能完成", Explain(e), "知道了"); return; }
            await Ask("已经移除", "现在可以把 HideBox.exe 删掉了。", "退出");
            leaving = true;
        }

        // ==================== 密码、提示、密码卡 ====================

        // 准备好对话框里的密码框。old：要输入当前密码；name1、name2：两个新密码框的名字，null 表示不需要。
        void Fields(bool old, string name1, string name2)
        {
            foreach (SecretBox b in new[] { oldPass, newPass1, newPass2 }) b.Clear();
            Note("PasswordNote", "", false);
            Show("OldPass", old);
            Show("NewPasses", name1 != null);
            Show("MakeLink2", name1 != null);
            if (name1 != null) { newPass1.Label = name1; newPass2.Label = name2; }
        }

        bool Wrong(string note, SecretBox at)
        {
            Note("PasswordNote", note, true);
            Motion.Shake(Get<UIElement>("PasswordNote"));
            if (at != null) at.Focus();
            return false;
        }

        // 新密码填好了没有。blank：两个都空着时怎么说，null 表示可以空着。
        bool NewIsGood(string blank)
        {
            string a = newPass1.Text, b = newPass2.Text;
            if (a.Length + b.Length == 0) return blank == null || Wrong(blank, newPass1);
            if (a.Length < 6) return Wrong("密码至少要 6 位", newPass1);
            return a == b || Wrong("两次输入的密码不一样", newPass2);
        }

        // 修改密码；还没有密码的话，设一个；新密码留空，就是清除密码。
        async Task ChangePassword()
        {
            bool first = session.NoPassword, clear = false;
            if (first) Fields(false, "密码（至少 6 位）", "再输入一次");
            else Fields(true, "新密码（至少 6 位，留空就清除密码）", "再输入一次新密码");
            List<string> failed = null;
            int r = await AskWith(first ? "设置密码" : "修改密码", first ? "忘了密码，没有任何找回办法，请务必记牢。" : "新密码同样没有找回办法，请务必记牢。", "PasswordPanel", first ? (Action)newPass1.Focus : oldPass.Focus, async delegate
            {
                string a = oldPass.Text, b = newPass1.Text;
                if (!first && a.Length == 0) return Wrong("请输入当前密码", oldPass);
                if (!NewIsGood(first ? "请输入密码" : null)) return false;
                clear = b.Length == 0;
                if (clear && session.HasDecoy) return Wrong("有伪装空间时不能没有密码。请先关闭伪装空间，再来清除", null);
                if (!clear && Session.Hint().IndexOf(b, StringComparison.OrdinalIgnoreCase) >= 0) return Wrong("密码提示里就写着它。换一个密码，或者先去改提示", newPass1);
                Note("PasswordNote", clear ? "正在核对当前密码…" : first ? "正在设置…" : "正在修改…", false);
                bool right = first;
                Exception bad = null;
                try { await Task.Run(delegate { right = right || session.CheckPassword(a); if (right && !clear) failed = session.ChangePassword(b); }); }
                catch (Exception x) { bad = x; }
                if (bad != null) return Wrong((first ? "没有设成。" : "没有改成，旧密码照旧。") + Explain(bad), null);
                return right || Wrong("当前密码不对", oldPass);
            }, first ? "设置" : "修改", "取消");
            Fields(true, null, null);
            if (r != 0) return;
            if (clear)
            {
                if (await AskSafe("清除密码？", "以后打开隐匣不用再输入密码。" + noPassword + "\n\n" + (Session.Hint().Length > 0 ? "密码提示会一起去掉。" : "") + "以后想要密码，随时可以再设。", "保留密码", "清除密码") != 1) return;
                if (!await Try("正在清除密码", delegate (Op op) { failed = session.ChangePassword(""); })) return;
            }
            SeeKinds();
            string done = clear ? "密码清除了" : first ? "密码设好了" : "密码改好了", disks = string.Join("、", failed.ToArray());
            if (failed.Count > 0) await Ask(done + "，但有的磁盘没改成", disks + " 上的保险箱还是老样子。下次" + (clear ? "打开隐匣" : "用新密码解锁") + "时会自动改" + (first ? "。" : "；如果到时看不到上面的项目，请用旧密码再试。"), "知道了");
            else Toast(done + (clear ? "，以后打开隐匣不用再输入" : first ? "。最好打印一张密码卡收好" : Session.Hint().Length > 0 ? "。密码提示要不要也改一下？" : ""));
        }

        async Task EditHint()
        {
            TextBox t = Get<TextBox>("HintEdit");
            t.Text = Session.Hint();
            Note("HintNote", "留空就是不要提示", false);
            string hint = "";
            int r = await AskWith("密码提示", "输错密码时会显示出来，帮你想起密码。坐在这台电脑前的人都能看到，所以别把密码写进去。", "HintPanel", delegate { t.Focus(); t.SelectAll(); }, async delegate
            {
                hint = t.Text.Trim();
                bool given = false;
                Exception bad = null;
                try { await Task.Run(delegate { given = session.GivesAway(hint); if (!given) session.SetHint(hint); }); }
                catch (Exception x) { bad = x; }
                if (bad != null || given) { Note("HintNote", given ? "这里面写着密码，换个说法吧" : Explain(bad), true); t.Focus(); return false; }
                return true;
            }, "保存", "取消");
            if (r == 0) Toast(hint.Length > 0 ? "密码提示改好了" : "密码提示去掉了");
        }

        async Task Print()
        {
            Fields(true, null, null);
            string pw = null;
            int r = await AskWith("打印密码卡", "隐匣不保存密码，所以要请你再输入一次。", "PasswordPanel", oldPass.Focus, async delegate
            {
                string a = oldPass.Text;
                if (a.Length == 0) return Wrong("请输入当前密码", oldPass);
                if (!await Task.Run(delegate { return session.CheckPassword(a); })) return Wrong("密码不对", oldPass);
                pw = a;
                return true;
            }, "下一步", "取消");
            oldPass.Clear();
            if (r == 0) await PrintCard(pw, Session.Hint());
        }

        // 打开生成密码（MakerPanel）或者打印预览（PrintPanel）。
        void OpenSheet(string panel)
        {
            foreach (string p in new[] { "MakerPanel", "PrintPanel" }) Show(p, p == panel);
            Get<ScrollViewer>("SheetScroll").ScrollToTop();
            sheet.Open();
        }

        // 显示密码卡的样子，确认后打印。
        async Task PrintCard(string password, string hint)
        {
            string words = Maker.Explain(password);
            CheckBox named = Get<CheckBox>("PrintName");
            Viewbox paper = Get<Viewbox>("Paper");
            RoutedEventHandler draw = delegate { paper.Child = PasswordCard.Build(password, words, hint, named.IsChecked == true); };
            named.Checked += draw;
            named.Unchecked += draw;
            draw(null, null);
            Note("PrintNote", "", false);
            OpenSheet("PrintPanel");
            int r = await sheet.Ask(null, delegate
            {
                bool done = false;
                try { done = PasswordCard.Print(PasswordCard.Build(password, words, hint, named.IsChecked == true)); }
                catch (Exception e) { Note("PrintNote", "没能打印：" + e.Message + " 请检查有没有装好打印机，也可以把密码抄在纸上。", true); }
                return Task.FromResult(done);
            }, "打印", "取消");
            named.Checked -= draw;
            named.Unchecked -= draw;
            paper.Child = null;
            if (r == 0) Toast("已经交给打印机了。拿到以后核对一遍，再把纸收好");
        }

        // ==================== 生成密码 ====================

        Made made;
        int wordCount = 4, charCount = 16;
        bool digits = true, symbols = true, setting;
        readonly DispatcherTimer scramble = new DispatcherTimer();
        int scrambled;
        DataObject copied;

        void SetUpDialogs()
        {
            UniformGrid scenes = Get<UniformGrid>("Scenes");
            Ui.SymbolRegular[] icons = { Ui.SymbolRegular.Money24, Ui.SymbolRegular.Notebook24, Ui.SymbolRegular.Gift24, Ui.SymbolRegular.FolderAdd24 };
            for (int i = 0; i <= Scene.All.Length; i++)
            {
                string[] s = i < Scene.All.Length ? Scene.All[i] : new[] { "先空着", "建好以后自己进去放" };
                RadioButton b = new RadioButton();
                b.Style = (Style)Window.FindResource("Choice");
                b.GroupName = "Scene";
                b.Margin = new Thickness(4, 0, 4, 8);
                AutomationProperties.SetName(b, s[0]);
                StackPanel t = new StackPanel(), head = new StackPanel();
                head.Orientation = Orientation.Horizontal;
                Ui.SymbolIcon icon = new Ui.SymbolIcon();
                icon.Symbol = icons[i];
                icon.FontSize = 17;
                icon.Margin = new Thickness(0, 0, 7, 0);
                icon.SetResourceReference(Ui.IconElement.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
                TextBlock name = Label(s[0], 14, "TextFillColorPrimaryBrush");
                name.FontWeight = FontWeights.SemiBold;
                head.Children.Add(icon);
                head.Children.Add(name);
                t.Children.Add(head);
                TextBlock about = Label(s[1], 12, "TextFillColorSecondaryBrush");
                about.Margin = new Thickness(0, 4, 0, 0);
                t.Children.Add(about);
                b.Content = t;
                scenes.Children.Add(b);
            }
            foreach (string t in tryNames) Get<ComboBox>("Tries").Items.Add(t);

            Get<ToggleButton>("KindPhrase").Checked += delegate { MakeKind(); };
            Get<ToggleButton>("KindRandom").Checked += delegate { MakeKind(); };
            Get<Slider>("Length").ValueChanged += delegate { MakeNew(); };
            Get<ToggleButton>("More").Checked += delegate { MakeNew(); };
            Get<ToggleButton>("More").Unchecked += delegate { MakeNew(); };
            OnClick("MakeAgain", MakeNew);
            OnClick("MakeCopy", CopyMade);
            scramble.Interval = TimeSpan.FromMilliseconds(32);
            scramble.Tick += delegate { Scramble(); };
        }

        // 帮用户想一个密码，填进两个密码框。note 是显示说明的地方。
        async void UseMade(SecretBox a, SecretBox b, string note)
        {
            if (sheet.IsOpen) return;
            try
            {
                string p = await Make();
                if (p == null) return;
                a.Text = p;
                b.Text = p;
                Note(note, "填好了。确定已经抄下来或打印出来了吗？", false);
                b.Focus();
            }
            catch (Exception e) { Note(note, Explain(e), true); }
        }

        async Task<string> Make()
        {
            if (Get<ToggleButton>("KindPhrase").IsChecked != true && Get<ToggleButton>("KindRandom").IsChecked != true) Get<ToggleButton>("KindPhrase").IsChecked = true;
            else MakeNew();
            while (true)
            {
                OpenSheet("MakerPanel");
                int r = await sheet.Ask(null, null, "使用这个密码", "打印密码卡", "取消");
                string p = made.Text;
                if (r == 1) { await PrintCard(p, view == "LockView" ? Get<TextBox>("HintBox").Text.Trim() : ""); continue; }
                scramble.Stop();
                made = null;
                foreach (string t in new[] { "MadeText", "MadeWords" }) SetText(t, "");
                return r == 0 ? p : null;
            }
        }

        // 换了种类：滑块的范围和开关的意思跟着变。
        void MakeKind()
        {
            bool phrase = Get<ToggleButton>("KindPhrase").IsChecked == true;
            Slider s = Get<Slider>("Length");
            setting = true;
            s.Minimum = 1;
            s.Maximum = phrase ? Maker.MaxWords : Maker.MaxLength;
            s.Value = phrase ? wordCount : charCount;
            s.Minimum = phrase ? Maker.MinWords : Maker.MinLength;
            Get<ToggleButton>("More").IsChecked = phrase ? digits : symbols;
            SetText("MoreText", phrase ? "加两位数字" : "加符号");
            setting = false;
            MakeNew();
        }

        void MakeNew()
        {
            if (setting) return;
            bool phrase = Get<ToggleButton>("KindPhrase").IsChecked == true, more = Get<ToggleButton>("More").IsChecked == true;
            int n = (int)Math.Round(Get<Slider>("Length").Value);
            if (phrase) { wordCount = n; digits = more; } else { charCount = n; symbols = more; }
            made = phrase ? Maker.Phrase(n, more) : Maker.Random(n, more);
            SetText("LengthText", n + (phrase ? " 个词" : " 个字符"));
            SetText("MadeWords", made.Words);
            Show("MadeWords", phrase);
            int level = Maker.Level(made.Bits), i = 0;
            foreach (Border b in Get<UniformGrid>("Meter").Children.OfType<Border>())
                b.SetResourceReference(Border.BackgroundProperty, i++ >= level ? "ControlStrongFillColorDisabledBrush" : level == 1 ? "SystemFillColorCriticalBrush" : level == 2 ? "SystemFillColorCautionBrush" : "SystemFillColorSuccessBrush");
            SetText("MeterText", new[] { "弱", "一般", "强", "非常强" }[level - 1] + "。用一张顶级显卡不停地试，" + Maker.Time(made.Bits));
            scrambled = 0;
            scramble.Start();
            Scramble();
        }

        // 新密码从左到右一个一个字符地定下来。
        void Scramble()
        {
            const int steps = 9;
            const string noise = "abcdefghjkmnpqrstuvwxyz23456789";
            string s = made.Text;
            scrambled++;
            if (!Motion.On || scrambled >= steps) { scramble.Stop(); SetText("MadeText", s); return; }
            int done = s.Length * scrambled / steps, seed = Environment.TickCount;
            SetText("MadeText", s.Substring(0, done) + new string(s.Skip(done).Select((c, i) => c == '-' ? c : noise[Math.Abs(seed * 31 + i * 7919 + i * i) % noise.Length]).ToArray()));
        }

        // 复制，但不进剪贴板历史、不同步到别的设备，一分钟后（或者退出时）清掉。
        void CopyMade()
        {
            DataObject d = new DataObject(DataFormats.UnicodeText, made.Text);
            foreach (string f in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" }) d.SetData(f, new MemoryStream(new byte[4]));
            try { Clipboard.SetDataObject(d, false); }
            catch (ExternalException) { Toast("剪贴板正被别的程序占用，请再试一次"); return; }
            copied = d;
            DispatcherTimer t = new DispatcherTimer();
            t.Interval = TimeSpan.FromMinutes(1);
            t.Tick += delegate
            {
                t.Stop();
                try { if (copied == d && Clipboard.IsCurrent(d)) Clipboard.Clear(); }
                catch (ExternalException) { }
            };
            t.Start();
            Toast("复制好了，一分钟后会自动从剪贴板里清掉");
        }

        // ==================== 伪装空间 ====================

        static readonly string[] tryNames = { "只提示密码不对", "连续输错 3 次，打开伪装空间", "输错 1 次，就打开伪装空间" };
        static readonly int[] tryCounts = { 0, 3, 1 };

        async Task MakeDecoy()
        {
            Fields(false, "警报密码（至少 6 位）", "再输入一次警报密码");
            List<ToggleButton> scenes = Get<UniformGrid>("Scenes").Children.OfType<ToggleButton>().ToList();
            scenes[0].IsChecked = true;
            ComboBox box = Get<ComboBox>("Tries");
            box.SelectedIndex = 1;
            int r = await AskWith("设置伪装空间", "别人逼你说出密码时，告诉他警报密码。打开的是另一个保险箱，样子和平时一模一样，里面只有你准备的这些，真正隐藏的东西不会出现。", "PasswordPanel ScenePanel", newPass1.Focus, async delegate
            {
                if (!NewIsGood("请输入警报密码")) return false;
                string pw = newPass1.Text;
                int tries = tryCounts[box.SelectedIndex];
                Note("PasswordNote", "正在建立…", false);
                Exception bad = null;
                try { await Task.Run(delegate { session.MakeDecoy(pw, tries); }); }
                catch (Exception x) { bad = x; }
                return bad == null || Wrong(Explain(bad), newPass1);
            }, "建立", "取消");
            Fields(false, null, null);
            if (r != 0) return;

            int kind = scenes.FindIndex(b => b.IsChecked == true);
            string text = "锁定以后，在解锁界面输入警报密码，打开的就是它。先自己试一次吧。\n\n";
            if (kind < Scene.All.Length)
            {
                Exception e = await Work("正在布置", delegate (Op op) { Furnish(kind, op); });
                text += e == null ? "里面放好了“" + Scene.All[kind][0] + "”，都是随机编的。进去改几笔，再放点自己的东西，会更像真的。" : "里面的东西没放成，现在是空的：" + Explain(e);
            }
            else text += "里面现在是空的，最好进去放几样普通的文件，看起来才像真的。";
            text += "\n\n有人进去过的话，下次你用真正的密码解锁时，隐匣会告诉你。";
            if (await Ask("伪装空间建好了", text, "进去布置", "以后再说") == 0) await Arrange();
        }

        // 编几份普通文件，藏进伪装空间。
        void Furnish(int kind, Op op)
        {
            string parent = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            try { Guard.Check(System.IO.Path.Combine(parent, Scene.All[kind][0])); }
            catch (HbException) { parent = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }      // 文档文件夹在网络盘上之类的
            string dir = Scene.Build(kind, parent);
            try { using (Session d = session.OpenDecoy()) { Prepare(d); d.Hide(dir, HideMode.Full, op); } }
            catch { if (Directory.Exists(dir)) Directory.Delete(dir, true); throw; }
        }

        async Task ChangeAlarm()
        {
            Fields(false, "新的警报密码（至少 6 位）", "再输入一次");
            int r = await AskWith("修改警报密码", null, "PasswordPanel", newPass1.Focus, async delegate
            {
                if (!NewIsGood("警报密码不能空着。不想要它了，就关闭伪装空间")) return false;
                string pw = newPass1.Text;
                Exception bad = null;
                try { await Task.Run(delegate { session.SetDecoyPassword(pw); }); }
                catch (Exception x) { bad = x; }
                return bad == null || Wrong(Explain(bad), newPass1);
            }, "修改", "取消");
            Fields(false, null, null);
            if (r == 0) Toast("警报密码改好了");
        }

        // 从真实空间直接进到伪装空间里，看看、改改里面的东西。
        async Task Arrange()
        {
            Session d = null;
            Exception e = await Work("正在打开伪装空间", delegate (Op op) { d = session.OpenDecoy(); });
            if (e != null) { await Ask("没能打开", Explain(e), "知道了"); return; }
            Prepare(d);
            outer = session;
            session = d;
            Swap();
            GoTo("MainView", 28, 0);
            await Finish();
        }

        async Task Arranged()
        {
            if (!await HideOpen(session)) return;
            session.Dispose();
            session = outer;
            outer = null;
            Swap();
            Settings();
            GoTo("SettingsView", -28, 0);
        }

        void Swap()
        {
            rows.Clear();
            Show("ArrangeBar", outer != null);
            Show("MainButtons", outer == null);
            SetText("MainTitle", outer != null ? "伪装空间里的项目" : "隐藏的项目");
            ShowVisits();
        }

        async Task CloseDecoy()
        {
            int n;
            using (Session d = session.OpenDecoy()) n = d.Items.Count;
            bool back = false;
            if (n == 0)
            {
                if (await Ask("关闭伪装空间？", "以后警报密码不再有用，输错密码也进不去了。", "关闭", "取消") != 0) return;
            }
            else
            {
                int r = await Ask("关闭伪装空间？", "以后警报密码不再有用，输错密码也进不去了。\n\n里面还有 " + n + " 个项目，怎么处理？", "放回原来的位置", "一起删掉", "取消");
                if (r == 2) return;
                back = r == 0;
                if (!back && await AskSafe("真的删掉里面的 " + n + " 个项目？", "删掉之后找不回来。", "先不删", "删掉") != 1) return;
            }
            if (await Try("正在关闭伪装空间", delegate (Op op) { session.CloseDecoy(back, op); })) Toast(back ? "伪装空间关掉了，里面的东西放回了原来的位置" : "伪装空间关掉了");
        }

        // ---------- 有没有人进去过 ----------

        List<Visit> visits = new List<Visit>();

        async Task CheckVisits()
        {
            visits = new List<Visit>();
            Session s = session;
            try { visits = await Task.Run(delegate { return s.NewVisits(); }); }
            catch (HbException) { }
            ShowVisits();
        }

        static string When(Visit v) { return DateTime.FromFileTimeUtc(v.Time).ToLocalTime().ToString("M月d日 HH:mm") + (v.Alarm ? "（警报密码）" : "（输错密码）"); }

        void ShowVisits()
        {
            bool any = visits.Count > 0 && outer == null, was = Get<UIElement>("VisitBar").Visibility == Visibility.Visible;
            if (any) SetText("VisitText", "伪装空间被打开过" + (visits.Count > 1 ? " " + visits.Count + " 次" : "") + "：" + string.Join("、", visits.Skip(Math.Max(0, visits.Count - 4)).Select(v => When(v)).ToArray())
                + (visits.Count > 4 ? "，这是最近 4 次" : ""));
            Show("VisitBar", any);
            if (any && !was) Motion.Enter(Get<UIElement>("VisitBar"), 0, -10, 320, 160);
        }

        async Task VisitSeen()
        {
            List<Visit> seen = visits;
            Exception e = await Work("正在保存", delegate (Op op) { session.VisitsTold(seen); });
            if (e != null) { await Ask("没能保存", Explain(e), "知道了"); return; }
            visits = new List<Visit>();
            ShowVisits();
        }
    }
}
