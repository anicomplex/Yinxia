// 打印用的密码卡。固定白底黑字，和界面的配色无关。
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace HideBox
{
    internal static class PasswordCard
    {
        const double Wide = 620;        // 1/96 英寸为单位，约 16.4 厘米，A4 纸放得下

        static readonly Brush ink = Brushes.Black, gray = Solid(0x60), line = Solid(0xB0);

        static Brush Solid(byte v)
        {
            SolidColorBrush b = new SolidColorBrush(Color.FromRgb(v, v, v));
            b.Freeze();
            return b;
        }

        static TextBlock Line(string s, double size, Brush color, double top)
        {
            TextBlock t = new TextBlock();
            t.Text = s; t.FontSize = size; t.Foreground = color;
            t.TextWrapping = TextWrapping.Wrap;
            t.LineHeight = size * 1.5;
            t.Margin = new Thickness(0, top, 0, 0);
            return t;
        }

        static void Center(TextBlock t) { t.TextAlignment = TextAlignment.Center; t.HorizontalAlignment = HorizontalAlignment.Center; }

        // words：词组的汉字写法，没有就是空的。named：写不写明是隐匣的密码。
        public static FrameworkElement Build(string password, string words, string hint, bool named)
        {
            StackPanel p = new StackPanel();
            DockPanel head = new DockPanel();
            TextBlock date = Line(DateTime.Now.ToString("yyyy年M月d日"), 13, gray, 6);
            DockPanel.SetDock(date, Dock.Right);
            head.Children.Add(date);
            TextBlock title = Line("密码卡", 22, ink, 0);
            title.FontWeight = FontWeights.SemiBold;
            head.Children.Add(title);
            p.Children.Add(head);
            if (named) p.Children.Add(Line("隐匣（HideBox）的密码。运行 HideBox.exe，输入它，就能打开隐藏的文件。", 13, gray, 2));

            int n = new StringInfo(password).LengthInTextElements;
            TextBlock big = Line(password.Replace(' ', '␣'), n <= 18 ? 36 : n <= 26 ? 29 : n <= 40 ? 24 : 17, ink, 0);
            big.FontFamily = new FontFamily("Consolas, Courier New, Microsoft YaHei UI");
            Center(big);
            StackPanel middle = new StackPanel();
            middle.Children.Add(big);
            if (words.Length > 0) { TextBlock w = Line(words, 16, ink, 8); Center(w); middle.Children.Add(w); }
            Border box = new Border();
            box.BorderBrush = ink; box.BorderThickness = new Thickness(1.2); box.CornerRadius = new CornerRadius(8);
            box.Padding = new Thickness(16, 18, 16, 18); box.Margin = new Thickness(0, 14, 0, 16);
            box.Child = middle;
            p.Children.Add(box);

            // 一个一个字符列出来，写明是大写、小写还是数字，免得把 0 和 O、1 和 l 看错
            UniformGrid cells = new UniformGrid();
            cells.Columns = 14;
            for (TextElementEnumerator e = StringInfo.GetTextElementEnumerator(password); e.MoveNext();)
            {
                string c = e.GetTextElement();
                StackPanel cell = new StackPanel();
                TextBlock a = Line(c == " " ? "␣" : c, 20, ink, 1), b = Line(Kind(c), 9.5, gray, -2);
                a.FontFamily = big.FontFamily;
                Center(a); Center(b);
                cell.Children.Add(a); cell.Children.Add(b);
                Border f = new Border();
                f.BorderBrush = line; f.BorderThickness = new Thickness(0.6); f.Margin = new Thickness(0, 0, -0.6, 4); f.Padding = new Thickness(0, 0, 0, 2);
                f.Child = cell;
                cells.Children.Add(f);
            }
            p.Children.Add(cells);

            if (hint.Length > 0) p.Children.Add(Line("密码提示：" + hint, 13, ink, 10));
            p.Children.Add(Line("大小写和符号都要一模一样。" + (password.IndexOf(' ') >= 0 ? "␣ 代表一个空格。" : "") + "忘了密码，任何人都没有办法找回。", 12, gray, 8));
            p.Children.Add(Line("备注：", 13, ink, 14));

            Grid g = new Grid();
            g.Width = Wide;
            g.Background = Brushes.White;
            Rectangle cut = new Rectangle();
            cut.Stroke = line; cut.StrokeThickness = 1; cut.StrokeDashArray = new DoubleCollection(new double[] { 6, 5 });
            g.Children.Add(cut);
            p.Margin = new Thickness(28, 22, 28, 34);
            g.Children.Add(p);
            // 纸上的字体不跟着窗口走
            TextOptions.SetTextFormattingMode(g, TextFormattingMode.Ideal);
            g.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI"));
            return g;
        }

        static string Kind(string s)
        {
            char c = s[0];
            if (c >= 'a' && c <= 'z') return "小写";
            if (c >= 'A' && c <= 'Z') return "大写";
            if (c >= '0' && c <= '9') return "数字";
            int i = " -_.,:;'\"`|~!?/\\*+=@#$%&^()[]{}<>".IndexOf(c);
            if (i < 0) return c > 0x2E7F ? "汉字" : "符号";
            return "空格,减号,下划线,句点,逗号,冒号,分号,单引号,双引号,反引号,竖线,波浪线,叹号,问号,斜杠,反斜杠,星号,加号,等号,at 号,井号,美元,百分号,和号,尖角,圆括号,圆括号,方括号,方括号,花括号,花括号,小于号,大于号".Split(',')[i];
        }

        // 选打印机，然后打印。用户取消返回 false。
        public static bool Print(FrameworkElement card)
        {
            PrintDialog d = new PrintDialog();
            if (d.ShowDialog() != true) return false;
            double w = d.PrintableAreaWidth, h = d.PrintableAreaHeight, margin = 50;
            double scale = Math.Min(1, (w - 2 * margin) / Wide);
            card.LayoutTransform = new ScaleTransform(scale, scale);
            card.HorizontalAlignment = HorizontalAlignment.Center;
            card.VerticalAlignment = VerticalAlignment.Top;
            card.Margin = new Thickness(0, margin, 0, 0);
            Grid page = new Grid();
            page.Width = w; page.Height = h;
            page.Children.Add(card);
            page.Measure(new Size(w, h));
            page.Arrange(new Rect(0, 0, w, h));
            page.UpdateLayout();
            d.PrintVisual(page, "文档");       // 任务名会留在打印记录里，所以不写“密码”
            return true;
        }
    }
}
