// 外观：配色、明暗、动效，以及会开合的盒子标志。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Ui = Wpf.Ui.Controls;

namespace HideBox
{
    // 一套配色。
    internal sealed class Scheme
    {
        public string Id, Name;
        public Color Light, Dark;       // 浅色、深色界面的主色。浅色的配白字，深色的配黑字
        public Color From, To;          // 横幅的渐变，上面是白字
        public Color[] Brand, Glow;     // 标志的渐变；锁定页背景上的三团光

        // 编号、名字、浅主色、深主色、横幅两端、标志三段、三团光。文字的对比度都在 4.5 以上，改颜色时要重新算。
        static readonly string[] table =
        {
            "indigo 靛蓝 3D5AE0 8FA6FF 3D5AE0 6A3FCF 5B8DFF 3355E0 4A3FD0 6C8CFF 9B6CFF 5AC8FA",
            "ocean 海盐 0B7F9B 5CCFE6 0A7A95 1F5FB0 2BC0E4 0E8FA8 0A6C9E 2BC0E4 5AE0C8 6CA8FF",
            "forest 森林 1A7F5A 6ADBA8 187A56 0F6E78 3CCB8F 1F9D6B 157A63 3CCB8F B5E655 35C2C2",
            "sunset 落日 C4501B FFA37A BF4D1A B02E5E FFB04D F0703A D9407A FFB04D FF6B6B C36CFF",
            "sakura 樱花 BE3C76 FF9EC4 BE3C76 8443B8 FF9EC4 E0568F A94BC4 FF9EC4 FFC98F B79CFF",
            "violet 紫藤 6F45C9 C2A5FF 6F45C9 4349C4 A77BFF 7C4DDB 5436B8 A77BFF FF8FD2 6C8CFF",
            "gold 鎏金 8F5F10 F2C45C 8F5F10 A34A1C FFD36B D69A2A A9701B FFD36B FFA25C E8E07A",
            "graphite 石墨 4B5563 C2CBD8 566272 333C49 8A94A3 566070 3A4250 9AA4B2 C2CAD6 7C8796"
        };

        public static readonly Scheme[] All = table.Select(Parse).ToArray();

        static Scheme Parse(string line)
        {
            string[] p = line.Split(' ');
            Color[] c = p.Skip(2).Select(x => (Color)ColorConverter.ConvertFromString("#" + x)).ToArray();
            return new Scheme { Id = p[0], Name = p[1], Light = c[0], Dark = c[1], From = c[2], To = c[3], Brand = c.Skip(4).Take(3).ToArray(), Glow = c.Skip(7).ToArray() };
        }

        // 由 Windows 的主题色推出一整套。
        public static Scheme FromWindows()
        {
            Color c = ApplicationAccentColorManager.GetColorizationColor();
            c.A = 255;
            Color light = Until(c, Colors.Black, Colors.White, 4.6), soft = Tone.Mix(c, Colors.White, 0.25);
            return new Scheme
            {
                Id = "windows", Name = "跟随 Windows", Light = light, Dark = Until(c, Colors.White, Color.FromRgb(0x2B, 0x2B, 0x2B), 6),
                From = light, To = Until(Tone.Turn(light, 28), Colors.Black, Colors.White, 5.5),
                Brand = new[] { soft, c, Tone.Mix(Tone.Turn(c, 20), Colors.Black, 0.2) }, Glow = new[] { soft, Tone.Turn(soft, 45), Tone.Turn(soft, -45) }
            };
        }

        // 往 toward 的方向调，直到和 against 的对比度够为止。
        static Color Until(Color c, Color toward, Color against, double contrast)
        {
            for (int i = 0; i < 60 && Tone.Contrast(c, against) < contrast; i++) c = Tone.Mix(c, toward, 0.04);
            return c;
        }
    }

    internal static class Tone
    {
        public static Color Mix(Color a, Color b, double part)
        {
            return Color.FromArgb(a.A, (byte)(a.R + (b.R - a.R) * part), (byte)(a.G + (b.G - a.G) * part), (byte)(a.B + (b.B - a.B) * part));
        }

        public static Color Fade(Color c, byte alpha) { return Color.FromArgb(alpha, c.R, c.G, c.B); }

        static double Linear(byte v)
        {
            double x = v / 255.0;
            return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color c) { return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B); }

        public static double Contrast(Color a, Color b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        // 色相转过几度，深浅和浓淡不变。
        public static Color Turn(Color c, double degrees)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            if (d < 0.001) return c;
            double h = max == r ? (g - b) / d : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h = ((h * 60 + degrees) % 360 + 360) % 360 / 60;
            double x = min + d * (1 - Math.Abs(h % 2 - 1));
            double[][] parts = { new[] { max, x, min }, new[] { x, max, min }, new[] { min, max, x }, new[] { min, x, max }, new[] { x, min, max }, new[] { max, min, x } };
            double[] p = parts[(int)h % 6];
            return Color.FromRgb((byte)Math.Round(p[0] * 255), (byte)Math.Round(p[1] * 255), (byte)Math.Round(p[2] * 255));
        }
    }

    // 用户选的外观。存在注册表里（解锁之前就要用到），只有改过才写，移除隐匣时一起删掉。
    internal static class Look
    {
        const string Key = @"Software\HideBox";

        public static string Id = "indigo";     // 哪套配色
        public static int Mode = 0;             // 0 跟随系统，1 浅色，2 深色
        public static bool Motion = true;

        public static Scheme Now { get { return Scheme.All.FirstOrDefault(s => s.Id == Id) ?? Scheme.FromWindows(); } }

        public static void Load()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Key))
                {
                    if (k == null) return;
                    Id = k.GetValue("Scheme", Id) as string ?? Id;
                    Mode = Convert.ToInt32(k.GetValue("Mode", Mode));
                    Motion = Convert.ToInt32(k.GetValue("Motion", 1)) != 0;
                }
            }
            catch (Exception) { }       // 读不出来就用默认的
        }

        public static void Save()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key))
                {
                    k.SetValue("Scheme", Id);
                    k.SetValue("Mode", Mode);
                    k.SetValue("Motion", Motion ? 1 : 0);
                }
            }
            catch (Exception) { }
        }

        public static void Forget()
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(Key, false); }
            catch (Exception) { }
        }

        public static ApplicationTheme Theme()
        {
            if (SystemParameters.HighContrast) return ApplicationTheme.HighContrast;
            if (Mode != 0) return Mode == 2 ? ApplicationTheme.Dark : ApplicationTheme.Light;
            object light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            return object.Equals(light, 0) ? ApplicationTheme.Dark : ApplicationTheme.Light;
        }

        public static void Apply(Window w)
        {
            ApplicationTheme theme = Theme();
            Scheme s = Now;
            bool dark = theme == ApplicationTheme.Dark, high = theme == ApplicationTheme.HighContrast;
            if (ApplicationThemeManager.GetAppTheme() != theme) ApplicationThemeManager.Apply(theme, Ui.WindowBackdropType.Mica, false);      // 下面设主色时要看现在是哪个主题
            Color main = dark ? s.Dark : s.Light;
            if (high)
            {
                main = SystemColors.HighlightColor;
                Color text = SystemColors.WindowTextColor, back = SystemColors.WindowColor;
                s = new Scheme { From = back, To = back, Brand = new[] { main, main, main }, Glow = new[] { back, back, back } };
                Set(w, "Glass", back); Set(w, "GlassStroke", text); Set(w, "OnBanner", text); Set(w, "BannerButton", back); Set(w, "BannerButtonText", text); Set(w, "BannerStroke", text); Set(w, "BannerArt", back);
            }
            else
            {
                Color end = dark ? Colors.White : Colors.Black;
                // 四个参数：系统主题色、主色的三个深浅。浅色界面的按钮用第二个、文字用第三个；深色界面都用第三个
                ApplicationAccentColorManager.Apply(main, dark ? Tone.Mix(main, Colors.Black, 0.12) : main, dark ? main : Tone.Mix(main, end, 0.2), Tone.Mix(main, end, 0.38));
                Set(w, "Glass", dark ? Color.FromArgb(0xC4, 0x27, 0x27, 0x27) : Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF));
                Set(w, "GlassStroke", dark ? Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0, 0, 0));
                Set(w, "OnBanner", Colors.White); Set(w, "BannerButton", Colors.White); Set(w, "BannerButtonText", s.From); Set(w, "BannerStroke", Colors.Transparent); Set(w, "BannerArt", Colors.White);
            }
            ApplicationThemeManager.Apply(theme, Ui.WindowBackdropType.Mica, high);     // 主题里的画刷只在载入时取一次主色，所以放在最后。高对比度一律听系统的
            Set(w, "Soft", Tone.Fade(main, (byte)(dark ? 0x30 : 0x1C)));
            w.Resources["Brand"] = Gradient(new Point(1, 1), s.Brand[0], s.Brand[1], s.Brand[2]);
            w.Resources["Banner"] = Gradient(new Point(1, 0.7), s.From, s.To);
            for (int i = 0; i < 3; i++)
            {
                RadialGradientBrush g = new RadialGradientBrush(Tone.Fade(s.Glow[i], (byte)(high ? 0 : dark ? 0x6E : 0x8C)), Tone.Fade(s.Glow[i], 0));
                g.Freeze();
                w.Resources["Glow" + i] = g;
            }
        }

        static void Set(Window w, string name, Color c)
        {
            SolidColorBrush b = new SolidColorBrush(c);
            b.Freeze();
            w.Resources[name] = b;
        }

        public static Brush Gradient(Point end, params Color[] colors)
        {
            LinearGradientBrush b = new LinearGradientBrush();
            b.EndPoint = end;
            for (int i = 0; i < colors.Length; i++) b.GradientStops.Add(new GradientStop(colors[i], colors.Length == 3 && i == 1 ? 0.6 : (double)i / (colors.Length - 1)));
            b.Freeze();
            return b;
        }
    }

    // 所有动效都从这里走。关掉动效（或者 Windows 里关了“动画效果”）时直接到位。
    internal static class Motion
    {
        public static readonly IEasingFunction Out = Ease(new CubicEase(), EasingMode.EaseOut), Slow = Ease(new CubicEase(), EasingMode.EaseInOut),
            In = Ease(new CubicEase(), EasingMode.EaseIn), Spring = Ease(new BackEase { Amplitude = 0.45 }, EasingMode.EaseOut);

        static IEasingFunction Ease(EasingFunctionBase e, EasingMode m) { e.EasingMode = m; e.Freeze(); return e; }

        public static bool On { get { return Look.Motion && SystemParameters.ClientAreaAnimation; } }

        // 一直动着的背景只在有显卡加速时才有，免得远程桌面和虚拟机里白白占用处理器。
        public static bool Endless { get { return On && RenderCapability.Tier >> 16 >= 1; } }

        // 从 from 变到 to。先把终点设好，动画结束后自然停在那里，不会挡住以后的修改。
        public static void Run(IAnimatable t, DependencyProperty p, double from, double to, int ms, int delay, IEasingFunction ease, Action done)
        {
            ((DependencyObject)t).SetValue(p, to);
            if (!On)
            {
                t.BeginAnimation(p, null);
                if (done != null) done();
                return;
            }
            DoubleAnimationUsingKeyFrames a = new DoubleAnimationUsingKeyFrames();
            a.FillBehavior = FillBehavior.Stop;
            a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, TimeSpan.Zero));
            if (delay > 0) a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, TimeSpan.FromMilliseconds(delay)));
            a.KeyFrames.Add(new EasingDoubleKeyFrame(to, TimeSpan.FromMilliseconds(delay + ms), ease));
            if (done != null) a.Completed += delegate { done(); };
            t.BeginAnimation(p, a);
        }

        public static void Fade(UIElement e, double from, double to, int ms, int delay, Action done) { Run(e, UIElement.OpacityProperty, from, to, ms, delay, Out, done); }

        public static Task Wait(int ms) { return On ? Task.Delay(ms) : Task.FromResult(0); }

        // 键盘焦点框是动画途中定的位，停下来后重新对齐。
        public static void Realign(UIElement e)
        {
            AdornerLayer l = AdornerLayer.GetAdornerLayer(e);
            if (l != null) l.Update();
        }

        // 移动着出现。
        public static void Enter(UIElement e, double dx, double dy, int ms, int delay)
        {
            TranslateTransform t = new TranslateTransform();
            e.RenderTransform = t;
            Fade(e, 0, 1, ms, delay, delegate { Realign(e); });
            if (dx != 0) Run(t, TranslateTransform.XProperty, dx, 0, ms, delay, Out, null);
            if (dy != 0) Run(t, TranslateTransform.YProperty, dy, 0, ms, delay, Out, null);
        }

        // 放大着出现，或者缩小着消失。
        public static void Scale(UIElement e, double from, double to, int ms, IEasingFunction ease, Action done)
        {
            ScaleTransform s = new ScaleTransform();
            e.RenderTransformOrigin = new Point(0.5, 0.5);
            e.RenderTransform = s;
            Run(s, ScaleTransform.ScaleXProperty, from, to, ms, 0, ease, null);
            Run(s, ScaleTransform.ScaleYProperty, from, to, ms, 0, ease, done);
        }

        // 摇头：密码不对。
        public static void Shake(UIElement e)
        {
            if (!On) return;
            TranslateTransform t = new TranslateTransform();
            e.RenderTransform = t;
            DoubleAnimationUsingKeyFrames a = new DoubleAnimationUsingKeyFrames();
            a.FillBehavior = FillBehavior.Stop;
            double[] x = { 0, -10, 9, -7, 5, -2, 0 };
            for (int i = 0; i < x.Length; i++) a.KeyFrames.Add(new EasingDoubleKeyFrame(x[i], TimeSpan.FromMilliseconds(i * 60), Slow));
            t.BeginAnimation(TranslateTransform.XProperty, a);
        }

        // 不停地转，或者停下。
        public static void Spin(RotateTransform t, bool on)
        {
            t.BeginAnimation(RotateTransform.AngleProperty, on && On ? new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900)) { RepeatBehavior = RepeatBehavior.Forever } : null);
        }
    }

    // 盒子标志：和程序图标一样，只是盖子能开合，还能放东西进去、拿东西出来。
    internal sealed class BoxLogo : Viewbox
    {
        readonly RotateTransform lid = new RotateTransform(0, 0.5, 7.5);     // 绕左下角转
        readonly TranslateTransform move = new TranslateTransform(), sink = new TranslateTransform();     // 纸；整个盒子
        readonly System.Windows.Shapes.Rectangle sheet;
        readonly UIElement light;
        readonly double wide, low;      // 盖子打开的角度；盒子往下沉多少，给盖子让出地方
        int turn;

        // tile：带渐变色的圆角底板。不带底板时盖子可以开得更大。
        public BoxLogo(double size, bool tile)
        {
            Width = Height = size;
            wide = tile ? -36 : -50;
            low = tile ? 4 : 8.75;
            Canvas c = new Canvas(), box = new Canvas();
            c.Width = c.Height = 64;
            if (tile)
            {
                System.Windows.Shapes.Rectangle back = Block(c, 0, 0, 64, 64, 14.7, null);
                back.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Brand");
            }
            c.Children.Add(box);
            box.RenderTransform = sink;
            RadialGradientBrush glow = new RadialGradientBrush(Color.FromArgb(0xD0, 255, 255, 255), Color.FromArgb(0, 255, 255, 255));
            glow.Freeze();
            light = Block(box, 17, 12, 30, 26, 0, glow);
            light.Opacity = 0;
            SolidColorBrush paper = new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255));      // 半透明，经过盖子时才分得清
            paper.Freeze();
            sheet = Block(box, 25.5, 28.5, 13, 15, 1.6, paper);
            sheet.RenderTransform = move;
            sheet.Opacity = 0;
            System.Windows.Shapes.Path body = new System.Windows.Shapes.Path();
            body.Data = Geometry.Parse("M19.2,26.8 H45 V40.2 A6,6 0 0 1 39,46.2 H25.2 A6,6 0 0 1 19.2,40.2 Z M29.15,30.2 A1.15,1.15 0 0 0 29.15,32.5 H34.85 A1.15,1.15 0 0 0 34.85,30.2 Z");
            body.Fill = Brushes.White;
            box.Children.Add(body);
            Block(box, 17.5, 17.2, 29, 7.5, 2.6, Brushes.White).RenderTransform = lid;
            Child = c;
        }

        static System.Windows.Shapes.Rectangle Block(Canvas c, double x, double y, double w, double h, double r, Brush fill)
        {
            System.Windows.Shapes.Rectangle b = new System.Windows.Shapes.Rectangle();
            b.Width = w; b.Height = h; b.RadiusX = b.RadiusY = r;
            b.Fill = fill;
            Canvas.SetLeft(b, x); Canvas.SetTop(b, y);
            c.Children.Add(b);
            return b;
        }

        public bool IsOpen { get; private set; }

        public void Open(bool on)
        {
            turn++;
            IsOpen = on;
            Lid(on, 0);
        }

        void Lid(bool on, int delay)
        {
            Motion.Run(lid, RotateTransform.AngleProperty, lid.Angle, on ? wide : 0, on ? 340 : 260, delay, on ? Motion.Spring : Motion.Out, null);
            Motion.Run(sink, TranslateTransform.YProperty, sink.Y, on ? low : 0, on ? 340 : 260, delay, on ? Motion.Spring : Motion.Out, null);
            Motion.Run(light, UIElement.OpacityProperty, light.Opacity, on ? 0.75 : 0, 260, delay, Motion.Out, null);
        }

        // 演一遍：东西落进盒子，盖上（put）；或者从盒子里升起来（!put）。
        public void Act(bool put)
        {
            if (!Motion.On || !IsVisible) return;
            int me = ++turn;
            Lid(true, 0);
            Motion.Run(move, TranslateTransform.YProperty, put ? -44 : 0, put ? 0 : -44, 420, 200, put ? Motion.In : Motion.Out, delegate
            {
                sheet.Opacity = 0;
                if (me == turn) Lid(false, 0);
            });
            Motion.Run(sheet, UIElement.OpacityProperty, put ? 0 : 1, put ? 1 : 0, put ? 160 : 420, 200, Motion.In, null);
        }
    }
}
