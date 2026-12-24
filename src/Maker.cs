// 生成密码：好记的词组，或者随机字符。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace HideBox
{
    internal sealed class Made
    {
        public string Text;
        public string Words = "";       // 词组的汉字写法
        public double Bits;             // 一共有 2 的多少次方种可能
    }

    internal static class Maker
    {
        public const int MinWords = 3, MaxWords = 7, MinLength = 8, MaxLength = 32;

        // 去掉了容易看错的 l I 1 o O 0
        static readonly string[] sets = { "abcdefghijkmnpqrstuvwxyz", "ABCDEFGHJKLMNPQRSTUVWXYZ", "23456789", "!@#$%&*+-=?" };
        static string[][] words;        // 每行：汉字 拼音

        public static void Load(string text)
        {
            words = text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim().Split(' ')).ToArray();
        }

        // 0 到 n-1，每个的机会完全相同。
        static int Below(int n)
        {
            uint limit = uint.MaxValue - uint.MaxValue % (uint)n;
            while (true)
            {
                uint x = BitConverter.ToUInt32(Rand.Bytes(4), 0);
                if (x < limit) return (int)(x % (uint)n);
            }
        }

        // 常见词语的拼音连起来，比如 xiaomao-huoche-xigua-taiyang-37。
        public static Made Phrase(int count, bool digits)
        {
            Made m = new Made();
            List<string[]> w = new List<string[]>();
            while (w.Count < count)
            {
                string[] one = words[Below(words.Length)];
                if (w.Contains(one)) continue;
                m.Bits += Math.Log(words.Length - w.Count, 2);
                w.Add(one);
            }
            m.Text = string.Join("-", w.Select(x => x[1]).ToArray());
            m.Words = string.Join(" ", w.Select(x => x[0]).ToArray());
            if (digits)
            {
                string d = (10 + Below(90)).ToString();
                m.Text += "-" + d;
                m.Words += " " + d;
                m.Bits += Math.Log(90, 2);
            }
            return m;
        }

        // 如果密码是用词组生成的，返回它的汉字写法，否则返回空的。
        public static string Explain(string password)
        {
            List<string> r = new List<string>();
            foreach (string p in password.Split('-'))
            {
                string[] w = words.FirstOrDefault(x => x[1] == p);
                if (w != null) r.Add(w[0]);
                else if (p.Length > 0 && p.All(c => c >= '0' && c <= '9')) r.Add(p);
                else return "";
            }
            return r[0][0] > '9' ? string.Join(" ", r.ToArray()) : "";
        }

        // 随机字符，每一类至少出现一次。
        public static Made Random(int length, bool symbols)
        {
            string[] use = symbols ? sets : sets.Take(3).ToArray();
            string all = string.Concat(use);
            while (true)
            {
                StringBuilder b = new StringBuilder();
                for (int i = 0; i < length; i++) b.Append(all[Below(all.Length)]);
                string s = b.ToString();
                if (use.All(set => s.Any(c => set.IndexOf(c) >= 0))) return new Made { Text = s, Bits = length * Math.Log(all.Length, 2) };
            }
        }

        // ---------- 有多强 ----------

        // 平均要试多少年。每试一次都要占 128 MB 内存算一遍（见 Crypto.cs 的 Scrypt），一张顶级显卡每秒只能试一千次左右。
        static double Years(double bits) { return Math.Pow(2, bits - 1) / 1000 / 31557600; }

        // 1 弱，2 一般，3 强，4 非常强
        public static int Level(double bits)
        {
            double y = Years(bits);
            return y < 1 ? 1 : y < 100 ? 2 : y < 100000 ? 3 : 4;
        }

        public static string Time(double bits)
        {
            double y = Years(bits), h = y * 8766;
            if (h < 1) return "平均不到 1 小时就能试出来";
            if (y > 1.4e10) return "花的时间比宇宙的年龄还长";
            return "平均要 " + (h < 24 ? Round(h) + " 小时" : y < 1 ? Round(h / 24) + " 天" : y < 1e4 ? Round(y) + " 年" : y < 1e8 ? Round(y / 1e4) + " 万年" : Round(y / 1e8) + " 亿年") + "左右";
        }

        // 留两位有效数字。
        static string Round(double x)
        {
            double unit = Math.Pow(10, Math.Max(0, Math.Floor(Math.Log10(x)) - 1));
            return (Math.Round(x / unit) * unit).ToString("0");
        }
    }
}
