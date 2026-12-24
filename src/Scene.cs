// 伪装空间的预设内容：随机编出来的几份普通文件，每次都不一样。
// 只求看起来平常。要更像自己的，得由用户再改几笔，所以界面上会提醒。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;

namespace HideBox
{
    internal static class Scene
    {
        // 名字（也是文件夹的名字）、说明
        public static readonly string[][] All =
        {
            new[] { "家庭账本", "几个月的收支表和备忘" },
            new[] { "日记", "两本平常的日记" },
            new[] { "生日惊喜", "悄悄准备的计划和预算" }
        };

        static readonly Random r = new Random(BitConverter.ToInt32(Rand.Bytes(4), 0));

        // 在 parent 里建一个文件夹，装好内容，返回它的路径。
        public static string Build(int kind, string parent)
        {
            string dir = Path.Combine(parent, All[kind][0]);
            for (int i = 2; Fs.Exists(dir); i++) dir = Path.Combine(parent, All[kind][0] + " " + i);
            Directory.CreateDirectory(dir);
            DateTime today = DateTime.Today;
            if (kind == 0) Ledger(dir, today); else if (kind == 1) Diary(dir, today); else Birthday(dir, today);
            DateTime made = Directory.GetFiles(dir).Min(f => File.GetCreationTime(f)), last = Directory.GetFiles(dir).Max(f => File.GetLastWriteTime(f));
            Directory.SetCreationTime(dir, made.AddMinutes(-r.Next(1, 9)));
            Directory.SetLastWriteTime(dir, last);
            return dir;
        }

        static T Any<T>(params T[] list) { return list[r.Next(list.Length)]; }

        // 不重复地挑几个，保持随机的顺序。
        static List<T> Some<T>(IEnumerable<T> list, int n) { return list.OrderBy(x => r.Next()).Take(n).ToList(); }

        static double Money(double low, double high, bool whole) { return Math.Round(low + r.NextDouble() * (high - low), whole ? 0 : 1); }

        static DateTime Evening(DateTime day) { return day.Date.AddHours(19).AddSeconds(r.Next(4 * 3600)); }

        static void Dates(string file, DateTime made, DateTime changed)
        {
            File.SetCreationTime(file, made);
            File.SetLastWriteTime(file, changed);
            File.SetLastAccessTime(file, changed);
        }

        // ==================== 家庭账本 ====================

        static readonly object[][] spend =
        {
            // 类别、说明、最少、最多、整数
            new object[] { "吃饭", "买菜", 28, 145, false }, new object[] { "吃饭", "买菜", 28, 145, false }, new object[] { "吃饭", "水果", 18, 76, false },
            new object[] { "吃饭", "外卖", 19, 58, false }, new object[] { "吃饭", "外卖", 19, 58, false }, new object[] { "吃饭", "早餐", 6, 18, false },
            new object[] { "吃饭", "和朋友聚餐", 96, 420, true }, new object[] { "吃饭", "米和油", 85, 190, false }, new object[] { "交通", "地铁卡充值", 50, 100, true },
            new object[] { "交通", "打车", 14, 62, false }, new object[] { "日用", "超市", 46, 268, false }, new object[] { "日用", "洗衣液、纸巾", 39, 118, false },
            new object[] { "日用", "换灯泡", 15, 45, false }, new object[] { "衣服", "鞋子", 169, 459, true }, new object[] { "衣服", "换季衣服", 129, 520, true },
            new object[] { "医药", "感冒药", 22, 68, false }, new object[] { "人情", "随礼", 200, 600, true }, new object[] { "娱乐", "电影票", 39, 98, false },
            new object[] { "学习", "买书", 32, 126, false }, new object[] { "其他", "理发", 30, 88, true }, new object[] { "其他", "快递", 8, 24, true }
        };

        static void Ledger(string dir, DateTime today)
        {
            double salary = Math.Round(Money(5800, 11800, true) / 100) * 100, power = Money(95, 210, false);
            DateTime end = today.AddDays(-r.Next(1, 4));        // 最后一次记账那天
            DateTime first = new DateTime(end.Year, end.Month, 1).AddMonths(-r.Next(3, 6));
            List<object> sheets = new List<object>();
            for (DateTime m = first; m <= end; m = m.AddMonths(1))
            {
                int days = m.Month == end.Month && m.Year == end.Year ? end.Day : DateTime.DaysInMonth(m.Year, m.Month);
                List<object[]> rows = new List<object[]>();
                if (days >= 10) rows.Add(new object[] { m.AddDays(9), "收入", "工资", null, salary + Math.Round(r.NextDouble() * 300) });
                if (days >= 5) rows.Add(new object[] { m.AddDays(4), "居家", "话费和宽带", Any(118.0, 128.0, 138.0), null });
                if (days >= 16) rows.Add(new object[] { m.AddDays(15), "居家", "电费", Math.Round(power * (0.8 + r.NextDouble() * 0.5), 2), null });
                if (days >= 18) rows.Add(new object[] { m.AddDays(17), "居家", "水费、燃气费", Money(66, 148, false), null });
                for (int i = 0; i < days * 2 / 3 + 1; i++)
                {
                    object[] s = Any(spend);
                    rows.Add(new object[] { m.AddDays(r.Next(days)), s[0], s[1], Money((int)s[2], (int)s[3], (bool)s[4]), null });
                }
                rows = rows.OrderBy(x => (DateTime)x[0]).ToList();
                double cost = rows.Sum(x => (double?)x[3] ?? 0), income = rows.Sum(x => (double?)x[4] ?? 0);
                int bottom = rows.Count + 1;
                rows.Insert(0, new object[] { "日期", "类别", "说明", "支出", "收入" });
                rows.Add(new object[] { "合计", null, null, new Formula("SUM(D2:D" + bottom + ")", cost), new Formula("SUM(E2:E" + bottom + ")", income) });
                sheets.Add((m.Year == first.Year ? "" : m.Year + "年") + m.Month + "月");
                sheets.Add(rows);
            }
            DateTime made = Evening(first.AddDays(r.Next(1, 5)));
            Table(Path.Combine(dir, first.Year + "年收支.xlsx"), made, Evening(end), new[] { 12, 9, 18, 11, 11 }, sheets);

            List<object[]> fixedCost = new List<object[]> { new object[] { "项目", "每月", "哪天扣", "备注" } };
            foreach (object[] x in Some(new[]
            {
                new object[] { "手机话费", Any(39.0, 59.0, 79.0), "5 号", "自动扣" }, new object[] { "宽带", Any(59.0, 69.0, 79.0), "5 号", "明年 3 月到期" },
                new object[] { "视频会员", Any(15.0, 25.0, 30.0), "12 号", "不看了记得取消自动续费" }, new object[] { "电费", Math.Round(power), "16 号左右", "夏天和冬天多一些" },
                new object[] { "水费、燃气费", 100.0, "18 号左右", null }, new object[] { "云盘", Any(6.0, 12.0, 21.0), "20 号", null }
            }, 5)) fixedCost.Add(x);
            fixedCost.Add(new object[] { "合计", new Formula("SUM(B2:B6)", fixedCost.Skip(1).Sum(x => (double)x[1])), null, null });
            Table(Path.Combine(dir, "每月固定开销.xlsx"), made.AddMinutes(25), Evening(first.AddDays(r.Next(20, 50))), new[] { 16, 10, 12, 26 }, new List<object> { "固定开销", fixedCost });

            Note(Path.Combine(dir, "备忘.txt"), made.AddDays(2), Evening(today.AddDays(-r.Next(5, 20))), Some(new[]
            {
                "吃饭一个月控制在 " + Any(1500, 1800, 2000, 2400) + " 以内", "每个月发工资先存 " + Any(1000, 1500, 2000, 3000), "打车太多了，能坐地铁就坐地铁", "买超过 300 的东西先放三天再说",
                "年底看看能不能换个便宜的宽带", "借给老同学的 " + Any(500, 800, 1000) + " 还没还，过完年提一下", "旧手机可以卖掉", "发票都放在抽屉第二格"
            }, 6));
        }

        // ==================== 日记 ====================

        static readonly string[] entries =
        {
            "今天忙到八点多，回来的路上买了碗馄饨。最近总觉得时间不够用，明明每天都很忙，回头一想又说不出做了什么。明天开始把要做的事写下来，一件一件划掉。",
            "晚上一个人沿着河边走了一个小时，风很舒服，走着走着就不烦了。以后吃完饭尽量都出来走走，别老躺着看手机。",
            "把柜子里的旧衣服清了两大袋，好几件连吊牌都没剪。以后买东西先放三天，三天后还想买再买。",
            "和家里通了电话，聊了快一个小时，还是那几句：别老熬夜，按时吃饭。以前嫌啰嗦，现在觉得有人惦记着挺好的。",
            "试着做了一次红烧排骨，糖色炒过头了，有点苦，不过还是吃完了。下次火小一点，水要一次加够。",
            "昨晚又没睡好，脑子里一直在想白天的事。其实想来想去也没什么用，该来的总会来。睡前不看手机，先坚持一个星期试试。",
            "今天被说了几句，心里不太舒服。冷静下来想想，对方说得也有道理，是我没有提前确认清楚。记住这次，下回先问一句。",
            "看完了那本放了大半年的书。最后一章写得真好，合上以后发了一会儿呆。年底前争取再看三本。",
            "把拖了两个月的牙看了，其实一点都不疼，白害怕那么久。很多事情都是这样，真去做了就好了。",
            "算了一下这几个月的开销，吃饭和打车占了一大半。下个月打车控制在两百以内。",
            "老同学突然发来消息，约着吃了顿饭。大家都变了不少，又好像一点没变。说好以后每年至少聚一次。",
            "开始跑步的第三天，腿酸得下楼梯都费劲。跑了两公里多，比第一天强一点。慢慢来，不跟别人比。",
            "今天什么都没干，睡到十点，洗了衣服，把地拖了，下午看了部电影。这样的一天其实也挺好。",
            "有件事一直没跟别人说，怕说出来又做不到，先写在这里：想换个城市住一段时间，攒够半年的生活费就动身。",
            "学了两节课的吉他，手指头疼得按不住弦。老师说每个人都是这样过来的，每天练二十分钟就行。",
            "楼下那家开了很多年的小店要关门了，今天特意去吃了最后一次。老板多给了一勺辣椒，说以后有机会再见。",
            "体检报告出来了，大毛病没有，就是让多运动、少熬夜、少喝甜的。先从不买可乐开始。",
            "今天心情很好，也说不上为什么。路上的树、路边的猫、便利店的热咖啡，都觉得顺眼。记一笔，以后不开心的时候翻出来看看。"
        };

        static void Diary(string dir, DateTime today)
        {
            List<string> all = Some(entries, 14);
            DateTime start = new DateTime(today.Year - 1, 1, 1).AddDays(r.Next(20, 90));
            DateTime begin = new DateTime(today.Year, 1, 3);
            bool both = today > begin.AddDays(30);      // 刚过完年的话，今年的本子还没开始写
            Book(dir, today.Year - 1, all.Take(both ? 6 : 12).ToList(), start, new DateTime(today.Year - 1, 12, 20));
            if (both) Book(dir, today.Year, all.Skip(6).ToList(), begin, today.AddDays(-2));
            Note(Path.Combine(dir, "想做的事.txt"), Evening(start), Evening(today.AddDays(-r.Next(15, 40))), Some(new[]
            {
                "学会一首完整的吉他曲", "去看一次海上日出", "每个月看一本书", "拔掉那颗智齿 ✓", "学做五道拿手菜（现在会三道）", "一年不买新衣服，试试看", "把老照片扫描存起来", "每周跑三次步"
            }, 6));
        }

        static void Book(string dir, int year, List<string> texts, DateTime from, DateTime to)
        {
            List<DateTime> days = new List<DateTime>();
            int span = Math.Max(texts.Count, (to - from).Days);
            while (days.Count < texts.Count) { DateTime d = from.AddDays(r.Next(span)); if (!days.Contains(d)) days.Add(d); }
            days.Sort();
            List<string> lines = new List<string>();
            CultureInfo cn = new CultureInfo("zh-CN");
            for (int i = 0; i < texts.Count; i++)
            {
                lines.Add("#" + days[i].ToString("M月d日 dddd", cn) + "　" + Any("晴", "晴", "多云", "阴", "小雨"));
                lines.Add(texts[i]);
                lines.Add("");
            }
            Letter(Path.Combine(dir, "日记 " + year + ".docx"), Evening(days[0]), Evening(days[days.Count - 1]), lines);
        }

        // ==================== 生日惊喜 ====================

        static void Birthday(string dir, DateTime today)
        {
            DateTime party = today.AddDays(r.Next(18, 40));
            while (party.DayOfWeek != DayOfWeek.Saturday) party = party.AddDays(1);
            DateTime made = Evening(today.AddDays(-r.Next(12, 20)));
            int people = r.Next(6, 11);
            double table = Math.Round(Money(98, 168, true)) * people, cake = Any(198.0, 238.0, 268.0, 298.0), gift = Any(399.0, 499.0, 599.0, 799.0);
            Letter(Path.Combine(dir, "计划.docx"), made, Evening(today.AddDays(-r.Next(1, 4))), new List<string>
            {
                "#生日惊喜计划", "时间：" + party.ToString("M月d日") + "（星期六）晚上六点，提前半小时到", "人数：" + people + " 个人左右", "地点：" + Any("上次路过的那家私房菜，要小包间", "楼下新开的那家餐厅，二楼靠窗的包间", "在家里，自己做饭，再点两个大菜"), "",
                "#要准备的", "1. 蛋糕提前三天订，不要太甜，写上名字", "2. 礼物提前寄到公司，别寄到家里", "3. 找几张老照片，洗出来贴成一本小相册", "4. 气球和彩灯，当天下午提前去布置", "5. 让大家各录一段十几秒的祝福，剪到一起放", "",
                "#当天", "借口：说是去给手机换个屏幕，顺便吃饭", "进门的时候先关灯，再推蛋糕出来", "千万别说漏嘴！微信消息记得及时删"
            });
            List<object[]> rows = new List<object[]>
            {
                new object[] { "项目", "预算", "实际", "备注" }, new object[] { "吃饭", table, null, people + " 个人" }, new object[] { "蛋糕", cake, cake, "已经付了定金" },
                new object[] { "礼物", gift, null, null }, new object[] { "照片、相册", 86.0, 79.5, null }, new object[] { "气球、彩灯", 60.0, null, null }, new object[] { "花", Any(99.0, 129.0, 159.0), null, null }
            };
            rows.Add(new object[] { "合计", new Formula("SUM(B2:B7)", rows.Skip(1).Sum(x => (double)x[1])), new Formula("SUM(C2:C7)", cake + 79.5), null });
            Table(Path.Combine(dir, "预算.xlsx"), made.AddMinutes(40), Evening(today.AddDays(-r.Next(2, 6))), new[] { 14, 10, 10, 22 }, new List<object> { "预算", rows });
            Note(Path.Combine(dir, "礼物备选.txt"), made.AddDays(1), Evening(today.AddDays(-r.Next(4, 9))), Some(new[]
            {
                "降噪耳机（上次在店里试了很久）", "一双好走的鞋，尺码再确认一下", "手冲咖啡套装", "一直想要的那个包，看看有没有打折", "双人演唱会门票，要提前抢", "泡脚桶，实用", "手写一封信，这个一定要有"
            }, 5));
        }

        // ==================== 写文件 ====================

        static void Note(string path, DateTime made, DateTime changed, List<string> lines)
        {
            File.WriteAllText(path, string.Join("\r\n", lines.ToArray()) + "\r\n", new UTF8Encoding(false));
            Dates(path, made, changed < made ? made : changed);
        }

        sealed class Formula
        {
            public readonly string Text;
            public readonly double Value;
            public Formula(string text, double value) { Text = text; Value = Math.Round(value, 2); }
        }

        const string Head = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n", Schema = "http://schemas.openxmlformats.org/";
        const string Main = Schema + "spreadsheetml/2006/main", Rel = Schema + "officeDocument/2006/relationships";

        // Office 文件就是一个压缩包。里面的时间和 Office 自己写的一样，都是 1980 年。
        static void Pack(string path, DateTime made, DateTime changed, string main, List<string[]> parts, string relations)
        {
            StringBuilder types = new StringBuilder(Head + "<Types xmlns=\"" + Schema + "package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            foreach (string[] p in parts) types.Append("<Override PartName=\"/" + p[0] + "\" ContentType=\"application/vnd.openxmlformats-officedocument." + p[1] + "+xml\"/>");
            types.Append("<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/></Types>");
            string folder = main.Substring(0, main.IndexOf('/'));
            List<string[]> all = new List<string[]>
            {
                new[] { "[Content_Types].xml", null, types.ToString() },
                new[] { "_rels/.rels", null, Head + "<Relationships xmlns=\"" + Schema + "package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"" + Rel + "/officeDocument\" Target=\"" + main + "\"/><Relationship Id=\"rId2\" Type=\"" + Schema + "package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/></Relationships>" },
                new[] { folder + "/_rels/" + main.Substring(folder.Length + 1) + ".rels", null, Head + "<Relationships xmlns=\"" + Schema + "package/2006/relationships\">" + relations + "</Relationships>" }
            };
            all.AddRange(parts);
            all.Add(new[] { "docProps/core.xml", null, Head + "<cp:coreProperties xmlns:cp=\"" + Schema + "package/2006/metadata/core-properties\" xmlns:dcterms=\"http://purl.org/dc/terms/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><dcterms:created xsi:type=\"dcterms:W3CDTF\">" + made.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) + "</dcterms:created><dcterms:modified xsi:type=\"dcterms:W3CDTF\">" + changed.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) + "</dcterms:modified></cp:coreProperties>" });
            using (FileStream f = new FileStream(path, FileMode.CreateNew))
            using (ZipArchive z = new ZipArchive(f, ZipArchiveMode.Create))
                foreach (string[] p in all)
                {
                    ZipArchiveEntry e = z.CreateEntry(p[0], CompressionLevel.Optimal);
                    e.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using (StreamWriter w = new StreamWriter(e.Open(), new UTF8Encoding(false))) w.Write(p[2]);
                }
            Dates(path, made, changed);
        }

        static string N(double x) { return x.ToString(CultureInfo.InvariantCulture); }

        // sheets：表名、内容、表名、内容……  内容的第一行是表头，最后一行是合计。
        static void Table(string path, DateTime made, DateTime changed, int[] widths, List<object> sheets)
        {
            if (changed < made) changed = made;
            List<string[]> parts = new List<string[]>();
            StringBuilder list = new StringBuilder(), rels = new StringBuilder();
            for (int n = 1; n * 2 <= sheets.Count; n++)
            {
                List<object[]> rows = (List<object[]>)sheets[n * 2 - 1];
                StringBuilder b = new StringBuilder(Head + "<worksheet xmlns=\"" + Main + "\"><sheetViews><sheetView " + (n * 2 == sheets.Count ? "tabSelected=\"1\" " : "") + "workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><cols>");
                for (int i = 0; i < widths.Length; i++) b.Append("<col min=\"" + (i + 1) + "\" max=\"" + (i + 1) + "\" width=\"" + widths[i] + "\" customWidth=\"1\"/>");
                b.Append("</cols><sheetData>");
                for (int y = 0; y < rows.Count; y++)
                {
                    bool strong = y == 0 || y == rows.Count - 1;
                    b.Append("<row r=\"" + (y + 1) + "\">");
                    for (int x = 0; x < rows[y].Length; x++)
                    {
                        object v = rows[y][x];
                        string at = " r=\"" + (char)('A' + x) + (y + 1) + "\"";
                        if (v is string) b.Append("<c" + at + " s=\"" + (strong ? 1 : 0) + "\" t=\"inlineStr\"><is><t>" + SecurityElement.Escape((string)v) + "</t></is></c>");
                        else if (v is DateTime) b.Append("<c" + at + " s=\"3\"><v>" + N(((DateTime)v).ToOADate()) + "</v></c>");
                        else if (v is double) b.Append("<c" + at + " s=\"2\"><v>" + N((double)v) + "</v></c>");
                        else if (v is Formula) b.Append("<c" + at + " s=\"4\"><f>" + ((Formula)v).Text + "</f><v>" + N(((Formula)v).Value) + "</v></c>");
                        else if (strong) b.Append("<c" + at + " s=\"1\"/>");
                    }
                    b.Append("</row>");
                }
                b.Append("</sheetData></worksheet>");
                parts.Add(new[] { "xl/worksheets/sheet" + n + ".xml", "spreadsheetml.worksheet", b.ToString() });
                list.Append("<sheet name=\"" + sheets[n * 2 - 2] + "\" sheetId=\"" + n + "\" r:id=\"rId" + n + "\"/>");
                rels.Append("<Relationship Id=\"rId" + n + "\" Type=\"" + Rel + "/worksheet\" Target=\"worksheets/sheet" + n + ".xml\"/>");
            }
            rels.Append("<Relationship Id=\"rIdS\" Type=\"" + Rel + "/styles\" Target=\"styles.xml\"/>");
            parts.Insert(0, new[] { "xl/workbook.xml", "spreadsheetml.sheet.main", Head + "<workbook xmlns=\"" + Main + "\" xmlns:r=\"" + Rel + "\"><bookViews><workbookView activeTab=\"" + (sheets.Count / 2 - 1) + "\"/></bookViews><sheets>" + list + "</sheets></workbook>" });
            string font = "<name val=\"等线\"/><family val=\"2\"/>";
            parts.Add(new[] { "xl/styles.xml", "spreadsheetml.styles", Head + "<styleSheet xmlns=\"" + Main + "\"><numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"m&quot;月&quot;d&quot;日&quot;\"/></numFmts><fonts count=\"2\"><font><sz val=\"11\"/>" + font + "</font><font><b/><sz val=\"11\"/>" + font + "</font></fonts>"
                + "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF" + Any("DDEBF7", "E2EFDA", "FFF2CC", "EDEDED") + "\"/></patternFill></fill></fills><borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count=\"1\"><xf/></cellStyleXfs>"
                + "<cellXfs count=\"5\"><xf xfId=\"0\"/><xf fontId=\"1\" fillId=\"2\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/><xf numFmtId=\"4\" xfId=\"0\" applyNumberFormat=\"1\"/><xf numFmtId=\"164\" xfId=\"0\" applyNumberFormat=\"1\" applyAlignment=\"1\"><alignment horizontal=\"left\"/></xf><xf numFmtId=\"4\" fontId=\"1\" fillId=\"2\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\"/></cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>" });
            Pack(path, made, changed, "xl/workbook.xml", parts, rels.ToString());
        }

        // 每行一段，# 开头的是标题。
        static void Letter(string path, DateTime made, DateTime changed, List<string> lines)
        {
            if (changed < made) changed = made;
            StringBuilder b = new StringBuilder(Head + "<w:document xmlns:w=\"" + Schema + "wordprocessingml/2006/main\"><w:body>");
            foreach (string l in lines)
            {
                bool title = l.StartsWith("#");
                b.Append("<w:p>" + (title ? "<w:pPr><w:spacing w:before=\"160\" w:after=\"80\"/></w:pPr>" : ""));
                if (l.Length > 0) b.Append("<w:r>" + (title ? "<w:rPr><w:b/><w:sz w:val=\"26\"/></w:rPr>" : "") + "<w:t xml:space=\"preserve\">" + SecurityElement.Escape(title ? l.Substring(1) : l) + "</w:t></w:r>");
                b.Append("</w:p>");
            }
            b.Append("<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1440\" w:right=\"1800\" w:bottom=\"1440\" w:left=\"1800\" w:header=\"851\" w:footer=\"992\" w:gutter=\"0\"/></w:sectPr></w:body></w:document>");
            List<string[]> parts = new List<string[]>
            {
                new[] { "word/document.xml", "wordprocessingml.document.main", b.ToString() },
                new[] { "word/styles.xml", "wordprocessingml.styles", Head + "<w:styles xmlns:w=\"" + Schema + "wordprocessingml/2006/main\"><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"等线\" w:hAnsi=\"等线\" w:eastAsia=\"等线\"/><w:sz w:val=\"21\"/><w:lang w:val=\"en-US\" w:eastAsia=\"zh-CN\"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:line=\"320\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults></w:styles>" }
            };
            Pack(path, made, changed, "word/document.xml", parts, "<Relationship Id=\"rId1\" Type=\"" + Rel + "/styles\" Target=\"styles.xml\"/>");
        }
    }
}
