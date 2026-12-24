// 引擎测试。用法：EngineTests.exe <工作目录> <测试名> [参数]
//   basic      往返、改动、密码、损坏、占用等功能测试
//   crash      <操作> <模式>：在每一次改动磁盘之前断电，再恢复，检查内容
//   fail       <操作> <模式>：在每一次改动磁盘时返回错误，检查能否正常撤回
//   scrypt / blob：给外部程序交叉核对用
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace HideBox
{
    sealed class PowerCut : Exception { public PowerCut() : base("断电") { } }

    static class EngineTests
    {
        static string work, area;
        static int checks;

        static void True(bool ok, string what)
        {
            checks++;
            if (!ok) throw new Exception("不符合预期：" + what);
        }

        static void Throws<T>(Action a, string what) where T : Exception
        {
            checks++;
            try { a(); }
            catch (T) { return; }
            throw new Exception("应该报错却没有：" + what);
        }

        static byte[] Data(int seed, int n) { byte[] b = new byte[n]; new Random(seed).NextBytes(b); return b; }

        static void Put(string p, byte[] b)
        {
            Fs.EnsureDir(Fs.Parent(p));
            using (FileStream f = Fs.CreateNew(p, true)) f.Write(b, 0, b.Length);
        }

        // 造一个包含各种特殊情况的文件夹。
        static void Sample(string root, bool small)
        {
            Fs.EnsureDir(root);
            Put(root + "\\私密照片.jpg", Data(1, 200000));
            Put(root + "\\readme.txt", Encoding.UTF8.GetBytes("MARKER-PLAINTEXT 只有我能看"));
            Put(root + "\\空文件.dat", new byte[0]);
            Fs.EnsureDir(root + "\\空文件夹");
            Put(root + "\\子 目录\\更深\\表格.xlsx", Data(2, 70000));
            Put(root + "\\只读.txt", Data(3, 500));
            Put(root + "\\隐藏的.ini", Data(4, 65536));
            if (!small)
            {
                Put(root + "\\刚好一块.bin", Data(5, Blob.Chunk));
                Put(root + "\\一块多一字节.bin", Data(6, Blob.Chunk + 1));
                Put(root + "\\一块少一字节.bin", Data(7, Blob.Chunk - 1));
                Put(root + "\\大文件.mp4", Data(8, 3 * Blob.Chunk + 12345));
                Put(root + "\\emoji 😀 名字.txt", Data(9, 10));
                string deep = root;
                for (int i = 0; i < 12; i++) deep += "\\很长的目录名字_abcdefghijklmnop_" + i;
                Put(deep + "\\深处.txt", Data(10, 100));
                for (int i = 0; i < 40; i++) Put(root + "\\许多小文件\\" + i + ".txt", Data(100 + i, i * 37));
            }
            Fs.SetBasic(root + "\\只读.txt", 0, 0, DateTime.Parse("2019-05-04").ToFileTime(), Native.ATTR_READONLY);
            Fs.SetBasic(root + "\\隐藏的.ini", 0, 0, DateTime.Parse("2020-01-02 03:04:05").ToFileTime(), Native.ATTR_HIDDEN | Native.ATTR_SYSTEM);
            Fs.SetBasic(root + "\\私密照片.jpg", 0, 0, DateTime.Parse("2015-06-07 08:09:10").ToFileTime(), Native.ATTR_ARCHIVE);
            Fs.SetBasic(root + "\\子 目录", 0, 0, DateTime.Parse("2016-01-01").ToFileTime(), Native.ATTR_DIRECTORY);
            Fs.SetBasic(root, 0, 0, DateTime.Parse("2017-01-01").ToFileTime(), Native.ATTR_DIRECTORY);
        }

        // 整棵目录的指纹：名字、大小、内容、属性、修改时间。
        static SortedDictionary<string, string> Print(string root)
        {
            SortedDictionary<string, string> r = new SortedDictionary<string, string>(StringComparer.Ordinal);
            Action<string, string> walk = null;
            walk = delegate (string p, string rel)
            {
                Stamp s = Fs.StampOf(p);
                uint a = s.Attr & (exact ? 0x27u : 0x07u);
                if (Fs.IsDir(p))
                {
                    r[rel + "\\"] = "dir " + (a & 7) + " " + s.MTime;
                    foreach (FindEntry f in Fs.List(p)) walk(p + "\\" + f.Name, rel + "\\" + f.Name);
                }
                else
                {
                    using (FileStream f = Fs.OpenRead(p))
                    using (SHA256 h = SHA256.Create())
                        r[rel] = s.Size + " " + BitConverter.ToString(h.ComputeHash(f)) + " " + a + " " + s.MTime;
                    if (withStreams)
                        foreach (KeyValuePair<string, long> x in Fs.Streams(p))
                            using (FileStream f = Fs.OpenRead(p + x.Key))
                            using (SHA256 h = SHA256.Create())
                                r[rel + x.Key] = x.Value + " " + BitConverter.ToString(h.ComputeHash(f));
                }
            };
            walk(root, "");
            return r;
        }

        // 逐个搬动的中途断电，文件夹自己的修改时间会变；这种场景只比较文件夹在不在，不比较它的时间。
        static bool ignoreDirTimes;

        // 是否连附加数据流一起比较。
        static bool withStreams;

        // 是否比较“存档”属性。NTFS 给文件改名时会顺手加上它，引擎随后改回去；断电正好在这中间时它会留下，没有影响。
        static bool exact = true;

        static void Same(SortedDictionary<string, string> a, SortedDictionary<string, string> b, string what)
        {
            checks++;
            foreach (string k in a.Keys.Union(b.Keys))
            {
                string x, y;
                a.TryGetValue(k, out x); b.TryGetValue(k, out y);
                if (ignoreDirTimes && k.EndsWith("\\") && x != null && y != null) continue;
                if (x != y) throw new Exception(what + "：“" + k + "” 前后不一致\n   原来 " + (x ?? "没有") + "\n   现在 " + (y ?? "没有"));
            }
        }

        static void Fresh(string name)
        {
            Fault.Hook = null; Fault.FakeLink = null; Fault.RefuseMove = null;
            area = work + "\\" + name;
            Wipe(area);
            Fs.EnsureDir(area + "\\profile");
            Places.ProfileBase = area + "\\profile";
            Places.Drives = delegate { return new List<string> { "C:\\" }; };
        }

        static void Wipe(string p)
        {
            // 保险箱不让列目录，先恢复成普通权限才删得掉
            foreach (string v in new[] { p, p + "\\profile\\.hbx", p + "\\profile2\\.hbx" })
                if (v.EndsWith("\\.hbx") && Fs.Exists(v)) Places.AllowListing(v, v != p);
            if (Fs.Exists(p)) Fs.Purge(p, false, null);
        }

        // 测试结束时清理。清不掉也不报错，免得盖住真正的错误。
        static void Tidy(params string[] list)
        {
            foreach (string p in list) try { Wipe(p); } catch (Exception) { }
        }

        static Op New() { return new Op(); }

        static Session Reopen(Session s, string pw)
        {
            if (s != null) s.Dispose();
            Session n = Session.Unlock(pw, 0);
            if (n == null) throw new Exception("解锁失败");
            return n;
        }

        static void RecoverAll(Session s)
        {
            foreach (Item i in s.Items) if (Session.Unfinished(i)) s.Recover(i, New());
            foreach (Item i in s.Items) True(!Session.Unfinished(i), "恢复后仍有未完成的项目 " + i.State);
        }

        // 保险箱目录里不应该出现任何原文件名或明文内容。
        static void NoLeak(string dir, params string[] words)
        {
            foreach (FindEntry f in Fs.List(dir))
            {
                string p = dir + "\\" + f.Name;
                foreach (string w in words) True(f.Name.IndexOf(w, StringComparison.OrdinalIgnoreCase) < 0, "文件名泄露 " + f.Name);
                if (f.IsDir) { NoLeak(p, words); continue; }
                if (f.Name == "lock") continue;
                string text = Encoding.GetEncoding(28591).GetString(Fs.ReadAll(p));
                foreach (string w in words)
                    foreach (Encoding e in new[] { Encoding.UTF8, Encoding.Unicode })
                        True(text.IndexOf(Encoding.GetEncoding(28591).GetString(e.GetBytes(w)), StringComparison.Ordinal) < 0, "内容泄露 " + w + " 在 " + p);
            }
        }

        static readonly string[] secrets = { "MARKER-PLAINTEXT", "私密照片", "表格.xlsx", "空文件夹", "子 目录", "秘密文件夹" };

        // ==================== 功能测试 ====================

        static void RoundTrip(HideMode mode)
        {
            Fresh("round-" + mode);
            string p = area + "\\秘密文件夹";
            Sample(p, false);
            SortedDictionary<string, string> before = Print(p);
            Session s = Session.Create("密码123", "");
            Item it = s.Hide(p, mode, New());
            True(!Fs.Exists(p), "隐藏后原位置应该消失");
            True(Fs.List(area).Count == 1, "原位置旁边不应留下任何东西");
            True(it.State == ItemState.Hidden, "状态");
            NoLeak(Places.RootFor("C:\\") + "\\0", secrets);

            True(Session.Unlock("错误的密码", 0) == null, "错误密码应该打不开");
            s = Reopen(s, "密码123");
            it = s.Items[0];
            True(it.State == ItemState.Hidden && it.Name == "秘密文件夹" && it.Path == p, "重启后索引应该一致");
            s.Open(it, false, New());
            Same(before, Print(p), mode + " 打开后");
            True(Fs.List(area).Count == 2, "不应留下临时目录");

            // 原样重新隐藏：完整模式下应该沿用原来的加密结果
            string vault = s.Stores[0].ItemDir(it);
            HashSet<string> blobs = new HashSet<string>(Fs.List(vault).Select(f => f.Name).Where(n => n[0] == 'e'));
            s.Rehide(it, New());
            True(!Fs.Exists(p), "重新隐藏后应该消失");
            if (mode == HideMode.Full)
                True(blobs.SetEquals(Fs.List(vault).Select(f => f.Name).Where(n => n[0] == 'e')), "没改过的文件不应该重新加密");
            s.Open(it, false, New());
            Same(before, Print(p), mode + " 第二次打开后");

            // 打开之后增、删、改，再隐藏再打开，改动都要保留
            Put(p + "\\新增.txt", Data(50, 5000));
            Put(p + "\\readme.txt", Encoding.UTF8.GetBytes("改过的内容"));
            Fs.Delete(p + "\\空文件.dat");
            Wipe(p + "\\子 目录\\更深");
            Fs.Move(p + "\\一块多一字节.bin", p + "\\改名了.bin");
            // 保留修改时间的改动也必须发现
            Stamp keep = Fs.StampOf(p + "\\大文件.mp4");
            using (FileStream f = Fs.OpenWrite(p + "\\大文件.mp4")) { f.Position = Blob.Chunk + 5; f.WriteByte(0xAB); f.WriteByte(0xCD); }
            Fs.SetBasic(p + "\\大文件.mp4", 0, 0, keep.MTime, keep.Attr);
            SortedDictionary<string, string> changed = Print(p);
            s.Rehide(it, New());
            NoLeak(Places.RootFor("C:\\") + "\\0", secrets.Concat(new[] { "改过的内容", "新增.txt" }).ToArray());
            s = Reopen(s, "密码123"); it = s.Items[0];
            s.Open(it, false, New());
            Same(changed, Print(p), mode + " 改动后");

            // 取消隐藏
            s.Rehide(it, New());
            s.Unhide(it, false, New());
            Same(changed, Print(p), mode + " 取消隐藏后");
            True(s.Items.Count == 0, "取消隐藏后列表应为空");
            True(Fs.List(Places.RootFor("C:\\") + "\\0").Count == 5, "取消隐藏后保险箱应清空");
            s.Dispose();
        }

        static void SingleFile(HideMode mode)
        {
            Fresh("single-" + mode);
            string p = area + "\\秘密文件夹.zip";
            foreach (int size in new[] { 0, 1, 65535, 65536, 65537, Blob.Chunk, 2 * Blob.Chunk + 7 })
            {
                Put(p, Data(size, size));
                SortedDictionary<string, string> before = Print(p);
                Session s = Kinds() != "" ? Reopen(null, "pw") : Session.Create("pw", "");
                Item it = s.Hide(p, mode, New());
                True(!Fs.Exists(p), "单文件隐藏");
                s.Open(it, false, New());
                Same(before, Print(p), "单文件 " + size);
                string vault = s.Stores[0].ItemDir(it);
                string blob = string.Join(",", Fs.List(vault).Select(f => f.Name).Where(n => n[0] == 'e').ToArray());
                s.Rehide(it, New());
                if (mode == HideMode.Full) True(blob == string.Join(",", Fs.List(vault).Select(f => f.Name).Where(n => n[0] == 'e').ToArray()), "单文件没改过不应重新加密");
                s.Open(it, false, New());
                Same(before, Print(p), "单文件第二次 " + size);
                Put(p, Data(size + 1, size + 10));
                before = Print(p);
                s.Rehide(it, New());
                s.Unhide(it, false, New());
                Same(before, Print(p), "单文件改动后 " + size);
                Wipe(p);
                s.Dispose();
            }
        }

        static void Passwords()
        {
            Fresh("password");
            string d = Path.GetPathRoot(work) == "C:\\" ? "D:\\" : "C:\\";
            Places.Drives = delegate { return new List<string> { "C:\\", "D:\\" }; };
            string dwork = "D:\\pw-" + Rand.Hex(3);
            try
            {
                Wipe("D:\\.hbx");
                Sample(area + "\\甲", true); Sample(dwork + "\\乙", true);
                SortedDictionary<string, string> a = Print(area + "\\甲"), b = Print(dwork + "\\乙");
                Session s = Session.Create("旧密码", "");
                s.Hide(area + "\\甲", HideMode.Full, New());
                s.Hide(dwork + "\\乙", HideMode.Quick, New());
                True(s.Stores.Count == 2 && Fs.IsDir("D:\\.hbx\\0"), "D 盘的内容应放在 D 盘自己的保险箱里");
                True(s.CheckPassword("旧密码") && !s.CheckPassword("x"), "核对密码");

                // 模拟改密码时 D 盘没插上
                s.Dispose();
                Places.Drives = delegate { return new List<string> { "C:\\" }; };
                s = Reopen(null, "旧密码");
                True(s.Items.Count == 1, "只看到 C 盘的项目");
                s.ChangePassword("新密码");
                s.Dispose();
                Places.Drives = delegate { return new List<string> { "C:\\", "D:\\" }; };
                True(Session.Unlock("旧密码", 0) == null, "改密码后旧密码应失效，即使 D 盘还是旧的");
                s = Reopen(null, "新密码");
                True(s.Items.Count == 2, "D 盘应自动跟上新密码");
                s.Dispose();

                // 重装系统：C 盘的保险箱没了，D 盘的凭密码仍能打开
                Places.Drives = delegate { return new List<string> { "D:\\" }; };
                Places.ProfileBase = area + "\\profile2"; Fs.EnsureDir(Places.ProfileBase);
                s = Reopen(null, "新密码");
                True(s.Items.Count == 1, "重装后");
                s.Unhide(s.Items[0], false, New());
                Same(b, Print(dwork + "\\乙"), "重装后打开 D 盘");
                s.Dispose();

                Places.ProfileBase = area + "\\profile";
                Places.Drives = delegate { return new List<string> { "C:\\" }; };
                s = Reopen(null, "新密码");
                Session other = null;
                Throws<HbException>(delegate { other = Session.Unlock("新密码", 0); }, "同时打开两个应被拒绝");
                s.Open(s.Items[0], false, New());
                Same(a, Print(area + "\\甲"), "C 盘");
                // 密码信息主文件损坏时用备份
                s.Dispose();
                Put(Places.RootFor("C:\\") + "\\0\\k", Data(1, 120));
                s = Reopen(null, "新密码");
                s.Dispose();
            }
            finally { Fault.Hook = null; Tidy(dwork, "D:\\.hbx"); }
        }

        static void Damage()
        {
            Fresh("damage");
            string p = area + "\\文件夹";
            Sample(p, false);
            SortedDictionary<string, string> before = Print(p);
            Session s = Session.Create("pw", "");
            Item it = s.Hide(p, HideMode.Full, New());
            string dir = s.Stores[0].ItemDir(it);

            // 改动任何一个字节都必须被发现；其余文件不受影响
            FindEntry victim = Fs.List(dir).Where(f => f.Name[0] == 'e').OrderByDescending(f => f.Size).First();
            using (FileStream f = Fs.OpenWrite(dir + "\\" + victim.Name)) { f.Position = Blob.Chunk + 100; int b = f.ReadByte(); f.Position--; f.WriteByte((byte)(b ^ 1)); }
            Throws<DamagedFilesException>(delegate { s.Open(it, false, New()); }, "损坏应报告");
            True(it.State == ItemState.Hidden && !Fs.Exists(p) && Fs.List(area).Count == 1, "报告损坏后应干净地撤回");
            Op op = New();
            s.Open(it, true, op);
            True(op.Warnings.Count == 1 && op.Warnings[0].Contains("大文件.mp4"), "应说明跳过了哪个文件");
            SortedDictionary<string, string> now = Print(p);
            True(!now.ContainsKey("\\大文件.mp4") && now.Count == before.Count - 1, "其余文件应完整");
            before.Remove("\\大文件.mp4");
            foreach (string k in new[] { "\\" }) { before.Remove(k); now.Remove(k); }
            Same(before, now, "跳过损坏文件后");
            s.Rehide(it, New());

            // 截断
            victim = Fs.List(dir).Where(f => f.Name[0] == 'e').OrderByDescending(f => f.Size).First();
            using (FileStream f = Fs.OpenWrite(dir + "\\" + victim.Name)) f.SetLength(f.Length - Blob.Chunk);
            Throws<DamagedFilesException>(delegate { s.Open(it, false, New()); }, "截断应报告");
            s.Dispose();

            // 索引一份坏了用另一份，两份都坏了用清单重建
            string v = Places.RootFor("C:\\") + "\\0";
            Put(v + "\\x", Data(1, 300));
            s = Reopen(null, "pw");
            True(s.Items.Count == 1 && s.Items[0].Path == p, "索引备份");
            s.Dispose();
            Put(v + "\\x", Data(1, 300)); Put(v + "\\x2", Data(2, 300));
            s = Reopen(null, "pw");
            True(s.Items.Count == 1 && s.Items[0].Path == p && s.Items[0].State == ItemState.Hidden, "索引重建");
            // 清单一份坏了用另一份
            foreach (FindEntry f in Fs.List(dir)) if (f.Name[0] == 'm' && !f.Name.EndsWith("b")) Put(dir + "\\" + f.Name, Data(3, 99));
            s.Open(s.Items[0], true, New());
            s.Dispose();

            // 快速模式：开头部分损坏时，其余文件仍可取回
            Fresh("damage-quick");
            p = area + "\\文件夹"; Sample(p, false);
            s = Session.Create("pw", ""); it = s.Hide(p, HideMode.Quick, New());
            dir = s.Stores[0].ItemDir(it);
            using (FileStream f = Fs.OpenWrite(dir + "\\h1")) { f.Position = 5; f.WriteByte(1); f.WriteByte(2); f.WriteByte(3); }
            Throws<DamagedFilesException>(delegate { s.Open(it, false, New()); }, "开头损坏应报告");
            True(it.State == ItemState.Hidden && Fs.List(area).Count == 1, "应撤回");
            s.Open(it, true, New());
            True(Fs.Exists(p + "\\大文件.mp4"), "跳过后应能取回");
            s.Dispose();
        }

        static void Links()
        {
            foreach (HideMode mode in new[] { HideMode.Full, HideMode.Quick })
            {
                Fresh("links-" + mode);
                string p = area + "\\文件夹";
                Sample(p, true);
                // Wine 不支持真正的目录联接，用挂钩让一个普通目录看起来像联接，检查程序绝不走进去。
                Put(p + "\\联接\\别处的文件.txt", Data(1, 1000));
                Fault.FakeLink = delegate (string x) { return x.EndsWith("\\联接") || System.Text.RegularExpressions.Regex.IsMatch(x, @"\\l\d+$"); };
                Fs.SetBasic(p, 0, 0, 131000000000000000, Native.ATTR_DIRECTORY);
                SortedDictionary<string, string> before = Print(p);
                Session s = Session.Create("pw", "");
                Item it = s.Hide(p, mode, New());
                string dir = s.Stores[0].ItemDir(it);
                FindEntry link = Fs.List(dir).Single(f => f.Name[0] == 'l');
                True(Fs.List(dir + "\\" + link.Name).Single().Name == "别处的文件.txt", "联接应整体保存，里面的东西原封不动");
                s.Open(it, false, New());
                Same(before, Print(p), "联接 " + mode);
                s.Rehide(it, New()); s.Unhide(it, false, New());
                Same(before, Print(p), "联接第二次 " + mode);
                s.Dispose();
                Throws<HbException>(delegate { Survey.Of(p + "\\联接", New()); }, "不允许直接隐藏联接");
                Fault.FakeLink = null;

                // 硬链接：文件夹外的另一个名字指向同一份内容，隐藏绝不能破坏它
                Fresh("hard-" + mode);
                p = area + "\\文件夹"; Sample(p, true);
                byte[] shared = Data(77, 300000);
                Put(area + "\\外面的.bin", shared);
                True(Native.CreateHardLinkW(p + "\\里面的.bin", area + "\\外面的.bin", IntPtr.Zero), "建立硬链接");
                before = Print(p);
                s = Session.Create("pw", "");
                it = s.Hide(p, mode, New());
                True(Fs.ReadAll(area + "\\外面的.bin").SequenceEqual(shared), "外面的硬链接内容必须完好 " + mode);
                s.Unhide(it, false, New());
                Same(before.Where(k => k.Key != "\\").ToSorted(), Print(p).Where(k => k.Key != "\\").ToSorted(), "硬链接 " + mode);
                s.Dispose();
            }
        }

        static SortedDictionary<string, string> ToSorted(this IEnumerable<KeyValuePair<string, string>> x)
        {
            SortedDictionary<string, string> r = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> k in x) r[k.Key] = k.Value;
            return r;
        }

        static void Busy()
        {
            Fs.RetryDelay = 1;
            foreach (HideMode mode in new[] { HideMode.Full, HideMode.Quick })
            {
                Fresh("busy-" + mode);
                string p = area + "\\文件夹";
                Sample(p, true);
                SortedDictionary<string, string> before = Print(p);
                Session s = Session.Create("pw", "");

                // 有程序停在子目录里：整体改名被拒绝，改为逐个搬，结果应一样
                Fault.Hook = delegate (string step) { };
                // 资源管理器：那个子目录自己还能改名，但它的所有上级都不行。命令行窗口：连它自己也不行。
                string sub = p + "\\子 目录\\更深";
                Fault.RefuseMove = x => Fs.Within(sub, x) && x != sub;
                Item it = s.Hide(p, mode, New());
                Fault.RefuseMove = null;
                True(!Fs.Exists(p), "逐个搬也要搬干净");
                s.Open(it, false, New());
                Same(before, Print(p), "逐个搬 " + mode);
                Fault.RefuseMove = x => Fs.Within(sub, x);
                s.Rehide(it, New());
                Fault.RefuseMove = null;
                True(!Fs.Exists(p), "逐个搬也要搬干净（二）");
                s.Open(it, false, New());
                Same(before, Print(p), "逐个搬 " + mode);

                // 清除原件时改不了名：按原名删除，不能卡住
                Fault.RefuseMove = x => x.Contains("\\s\\") && !x.EndsWith(".jpg") && !x.EndsWith(".xlsx") && mode == HideMode.Full;
                s.Rehide(it, New());
                Fault.RefuseMove = null;
                True(it.State == ItemState.Hidden && Fs.List(s.Stores[0].ItemDir(it)).All(f => f.Name != "s"), "改不了名也要清除干净");
                s.Open(it, false, New());
                Same(before, Print(p), "清除时改不了名 " + mode);

                // 某个文件正被占用：重新隐藏失败，一切照旧
                Fault.RefuseMove = x => Fs.Within(sub + "\\表格.xlsx", x);
                Throws<FsException>(delegate { s.Rehide(it, New()); }, "占用时应失败");
                Fault.RefuseMove = null;
                True(it.State == ItemState.Open, "占用失败后应仍是打开状态");
                Same(before.Where(k => !k.Key.EndsWith("\\")).ToSorted(), Print(p).Where(k => !k.Key.EndsWith("\\")).ToSorted(), "占用失败后内容应不变 " + mode);
                True(Fs.List(s.Stores[0].ItemDir(it)).All(f => f.Name != "s"), "占用失败后保险箱里不应留东西");
                s.Rehide(it, New());

                // 初次隐藏时占用
                Sample(area + "\\另一个", true);
                SortedDictionary<string, string> b2 = Print(area + "\\另一个");
                Fault.RefuseMove = x => Fs.Within(area + "\\另一个\\readme.txt", x);
                Throws<FsException>(delegate { s.Hide(area + "\\另一个", mode, New()); }, "占用时应失败");
                Fault.RefuseMove = null;
                Same(b2.Where(k => !k.Key.EndsWith("\\")).ToSorted(), Print(area + "\\另一个").Where(k => !k.Key.EndsWith("\\")).ToSorted(), "初次隐藏失败后应不变");
                True(s.Items.Count == 1, "失败的项目不应留在列表里");
                s.Dispose();

                // 真的有程序开着文件（独占写入）
                Fresh("busy2-" + mode);
                p = area + "\\文件夹"; Sample(p, true); before = Print(p);
                s = Session.Create("pw", "");
                using (FileStream f = new FileStream(p + "\\readme.txt", FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                    Throws<FsException>(delegate { s.Hide(p, mode, New()); }, "文件正在编辑时应失败");
                Same(before, Print(p), "编辑中失败后应不变");
                s.Dispose();
            }
            Fs.RetryDelay = 150;
        }

        static void Misc()
        {
            Fresh("misc");
            string p = area + "\\外层\\里层";
            Sample(p, true); Put(area + "\\外层\\别的.txt", Data(1, 10));
            SortedDictionary<string, string> outer, inner = Print(p);
            Session s = Session.Create("pw", "");
            Item i = s.Hide(p, HideMode.Full, New());
            outer = Print(area + "\\外层");
            Item o = s.Hide(area + "\\外层", HideMode.Quick, New());
            // 里层先打开：会重建外层的空壳
            s.Open(i, false, New());
            Same(inner, Print(p), "上级目录不存在时应重建");
            Throws<HbException>(delegate { s.Open(o, false, New()); }, "原位置有同名文件夹时应拒绝");
            True(Fs.Exists(p + "\\readme.txt"), "拒绝时不能动现有内容");
            s.Rehide(i, New());
            s.Open(o, false, New());
            Same(outer, Print(area + "\\外层"), "空壳应自动让位");
            // 内外都打开时隐藏外层：里层要先各自藏好，不能被卷走
            s.Open(i, false, New());
            Put(p + "\\后加的.txt", Data(5, 50));
            SortedDictionary<string, string> inner2 = Print(p);
            True(s.Hide(area + "\\外层", HideMode.Full, New()) == o, "同一位置应该是重新隐藏");
            True(o.State == ItemState.Hidden && i.State == ItemState.Hidden && s.Items.Count == 2, "内外都应隐藏");
            s.Open(o, false, New());
            Same(outer.Where(k => k.Key != "\\").ToSorted(), Print(area + "\\外层").Where(k => k.Key != "\\").ToSorted(), "外层不应混入里层的内容");
            s.Open(i, false, New());
            Same(inner2, Print(p), "里层的改动应保留");
            Fs.Delete(p + "\\后加的.txt");
            Fs.SetBasic(p, 0, 0, DateTime.Parse("2017-01-01").ToFileTime(), Native.ATTR_DIRECTORY);

            // 打开后被用户删掉
            s.Rehide(i, New());
            s.Open(i, false, New());
            Wipe(p);
            Op op = New(); s.Rehide(i, op);
            True(op.Warnings.Count == 1 && i.State == ItemState.Hidden, "被删掉后应保留上次内容并提醒");
            s.Open(i, false, New());
            Same(inner, Print(p), "找回上次内容");
            Wipe(area + "\\外层");
            op = New(); s.Rehide(o, op);
            True(op.Warnings.Count == 1 && s.Items.Count == 1, "快速模式被删掉后应移出列表");
            op = New(); s.Unhide(i, false, op);
            True(op.Warnings.Count == 1 && i.State == ItemState.Hidden, "取消隐藏时若原件不见了，不能删掉唯一的副本");
            s.Unhide(i, false, New());
            Same(inner, Print(p), "再次取消隐藏");

            // 取消
            Sample(area + "\\可取消", false);
            SortedDictionary<string, string> c = Print(area + "\\可取消");
            foreach (HideMode mode in new[] { HideMode.Full, HideMode.Quick })
            {
                op = New(); op.Cancel = true;
                Throws<OperationCanceledException>(delegate { s.Hide(area + "\\可取消", mode, op); }, "取消隐藏操作");
                Same(c, Print(area + "\\可取消"), "取消后应不变 " + mode);
                True(s.Items.Count == 0, "取消后不留项目");
                Item x = s.Hide(area + "\\可取消", mode, New());
                op = New(); op.Cancel = true;
                Throws<OperationCanceledException>(delegate { s.Open(x, false, op); }, "取消打开操作");
                True(!Fs.Exists(area + "\\可取消") && x.State == ItemState.Hidden, "取消打开后应仍隐藏");
                s.Unhide(x, false, New());
                Same(c, Print(area + "\\可取消"), "取消后再打开 " + mode);
            }

            // 关机收纳
            Item q = s.Hide(area + "\\可取消", HideMode.Quick, New()); s.Open(q, false, New());
            Item f = s.Hide(p, HideMode.Full, New()); s.Open(f, false, New());
            s.Stash();
            True(!Fs.Exists(area + "\\可取消") && !Fs.Exists(p), "关机收纳后原位置应立即消失");
            s = Reopen(s, "pw");
            RecoverAll(s);
            True(s.Items.All(z => z.State == ItemState.Hidden), "下次解锁后应完成加密");
            NoLeak(Places.RootFor("C:\\") + "\\0", secrets);
            foreach (Item z in s.Items) s.Open(z, false, New());
            Same(c, Print(area + "\\可取消"), "收纳后打开（快速）"); Same(inner, Print(p), "收纳后打开（完整）");

            // 关机时正好在藏另一个：它停在保险箱里，别的打开着的也都收进去
            string now = area + "\\正在藏";
            Sample(now, true);
            foreach (HideMode mode in new[] { HideMode.Full, HideMode.Quick })
                foreach (bool again in new[] { false, true })
                    foreach (int at in new[] { 1, 4, 9, 15 })
                    {
                        Item b = null;
                        if (again)
                        {
                            b = s.Hide(now, mode, New()); s.Open(b, false, New());
                            Put(now + "\\readme.txt", Data(100 + at, 40000));
                        }
                        SortedDictionary<string, string> want = Print(now);
                        Op halt = New();
                        int n = 0;
                        Fault.Hook = delegate { if (++n == at) { halt.Halt = true; halt.Cancel = true; } };
                        bool stopped = false;
                        try { if (again) s.Rehide(b, halt); else s.Hide(now, mode, halt); }
                        catch (OperationCanceledException) { stopped = true; }
                        finally { Fault.Hook = null; }
                        s.Stash();
                        string at2 = mode + (again ? "，重新藏" : "，第一次藏") + "，第 " + at + " 步关机";
                        True(stopped || at == 15, "应该停下来：" + at2);
                        True(!Fs.Exists(now) && !Fs.Exists(p) && !Fs.Exists(area + "\\可取消"), "都应从原位置消失：" + at2);
                        s = Reopen(s, "pw");
                        RecoverAll(s);
                        True(s.Items.Count == 3 && s.Items.All(z => z.State == ItemState.Hidden), "下次解锁后应全部完成：" + at2);
                        foreach (Item z in s.Items) s.Open(z, false, New());
                        Same(want, Print(now), at2); Same(inner, Print(p), at2); Same(c, Print(area + "\\可取消"), at2);
                        s.Unhide(s.Items.First(z => z.Path == now), false, New());
                    }

            // 不允许隐藏的位置
            foreach (string bad in new[] { "C:\\", "C:\\windows", "C:\\windows\\system32\\drivers", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "C:\\Program Files", "C:\\users", Places.ProfileBase, Places.RootFor("C:\\") + "\\0", area + "\\不存在的" })
                Throws<HbException>(delegate { s.Hide(bad, HideMode.Full, New()); }, "应拒绝隐藏 " + bad);
            s.Dispose();
        }

        // 自检本身：正常时通过且不留痕迹；引擎出任何差错时必须拦下来。
        static void SelfChecks()
        {
            Fresh("selfcheck");
            Volume v = new Volume("C:\\");
            DateTime t = DateTime.Now;
            SelfCheck.Run(v);
            Console.WriteLine("        正常自检耗时 {0:0.0} 秒", (DateTime.Now - t).TotalSeconds);
            True(Fs.List(area + "\\profile").Count == 0, "自检后不应留下东西");
            Fs.RetryDelay = 1;
            // 模拟环境有问题：某类动作总是出错，或者悄悄写坏了数据
            foreach (string step in new[] { "move", "chunk", "restore", "replace", "head", "times", "overwrite" })
            {
                Fault.Hook = delegate (string x) { if (x == step) throw new FsException(5, "C:\\测试"); };
                Throws<HbException>(delegate { SelfCheck.Run(v); }, "动作 " + step + " 出错时自检应拦下");
                Fault.Hook = null;
                foreach (FindEntry f in Fs.List(area + "\\profile")) { Places.AllowListing(area + "\\profile\\" + f.Name + "\\v", true); Wipe(area + "\\profile\\" + f.Name); }
            }
            // 一直搬不动某个文件：应拦下；只是不能整体改名：应能逐个搬，照样通过
            Fault.RefuseMove = x => x.EndsWith("深处.txt");
            Throws<HbException>(delegate { SelfCheck.Run(v); }, "文件一直搬不动时自检应拦下");
            Fault.RefuseMove = x => !x.Contains("\\v\\") && (x.EndsWith("\\样本 Full") || x.EndsWith("\\样本 Quick") || x.EndsWith("\\子文件夹"));
            SelfCheck.Run(v);
            Fault.RefuseMove = null;

            // 用自检通过后的正常流程建保险箱，再彻底移除
            Session s = Session.Create("pw", "");
            s.FirstUse = SelfCheck.Run;
            Sample(area + "\\甲", true);
            Item it = s.Hide(area + "\\甲", HideMode.Full, New());
            Throws<HbException>(delegate { s.Destroy(); }, "还有项目时不能移除");
            s.Unhide(it, false, New());
            s.Destroy();
            True(Fs.List(area + "\\profile").Count == 0 && Kinds() == "", "移除后不应留下任何东西");
            s.Dispose();
            Fs.RetryDelay = 150;
        }

        // 在真正的 NTFS 分区（E 盘）上跑：附加数据流、硬链接、禁止列目录的权限。
        static readonly string[] streamNames = { ":Zone.Identifier", ":流 一", ":空的" };

        static List<KeyValuePair<string, long>> ProbeStreams(string p)
        {
            List<KeyValuePair<string, long>> r = new List<KeyValuePair<string, long>>();
            if (Fs.IsDir(p)) return r;
            foreach (string n in streamNames)
            {
                try { using (FileStream f = Fs.OpenRead(p + n)) r.Add(new KeyValuePair<string, long>(n, f.Length)); }
                catch (FsException e) { if (e.Code != 2 && e.Code != 3) throw; }
            }
            return r;
        }

        static void Ntfs(HideMode mode)
        {
            Fresh("ntfs-" + mode);
            Places.Drives = delegate { return new List<string> { "C:\\", "E:\\" }; };
            withStreams = true;
            if (Wine) Fault.Streams = ProbeStreams;
            string d = "E:\\测试 " + mode, p = d + "\\秘密文件夹", o = d + "\\外面";
            Wipe(d); Wipe("E:\\.hbx");
            Sample(p, false);
            Put(p + "\\readme.txt:Zone.Identifier", Encoding.UTF8.GetBytes("[ZoneTransfer] ZoneId=3 MARKER-STREAM"));
            Put(p + "\\私密照片.jpg:流 一", Data(20, Blob.Chunk + 300));
            Put(p + "\\空文件.dat:空的", new byte[0]);
            Put(p + "\\大文件.mp4:Zone.Identifier", Data(21, 60));
            Put(o + "\\共用.bin", Data(22, 90000));
            True(Native.CreateHardLinkW(p + "\\硬链接.bin", o + "\\共用.bin", IntPtr.Zero) && Fs.StampOf(p + "\\硬链接.bin").Links == 2, "应能建立硬链接");
            True(Fs.Streams(p + "\\readme.txt").Count == 1 && Fs.List(p).All(f => !f.Name.Contains(":")), "附加数据流应是真的，不是普通文件");
            SortedDictionary<string, string> before = Print(p), outside = Print(o);
            True(before.Keys.Count(k => k.Contains(":")) == 4, "应有 4 个附加数据流");

            Session s = Session.Create("pw", "");
            s.FirstUse = SelfCheck.Run;
            Item it = s.Hide(p, mode, New());
            True(!Fs.Exists(p) && Fs.IsDir("E:\\.hbx\\0"), "应藏进 E 盘自己的保险箱");
            Same(outside, Print(o), "外面的硬链接不应受影响");
            NoLeak("E:\\.hbx\\0", secrets.Concat(new[] { "MARKER-STREAM", "Zone.Identifier" }).ToArray());
            True(!Fs.List("E:\\").Any(f => f.Name.StartsWith("~hbx")), "自检不应留下东西");
            s = Reopen(s, "pw"); it = s.Items[0];
            Op op = New();
            s.Open(it, false, op);
            True(op.Warnings.Count == 0, "不应有警告：" + string.Join(" ", op.Warnings.ToArray()));
            Same(before, Print(p), "打开后");
            Same(outside, Print(o), "打开后，外面");

            // 只改附加数据流，并把修改时间改回去：也必须发现
            HashSet<string> blobs = new HashSet<string>(Fs.List(s.Stores[1].ItemDir(it)).Select(f => f.Name).Where(n => n[0] == 'e'));
            Stamp keep = Fs.StampOf(p + "\\私密照片.jpg");
            using (FileStream f = Fs.OpenWrite(p + "\\私密照片.jpg:流 一")) { f.Position = Blob.Chunk + 7; f.WriteByte(1); f.WriteByte(2); }
            Fs.SetBasic(p + "\\私密照片.jpg", 0, 0, keep.MTime, keep.Attr);
            SortedDictionary<string, string> changed = Print(p);
            string key = before.Keys.Single(k => k.StartsWith("\\私密照片.jpg:流 一"));      // Windows 上后面还带着 :$DATA
            True(changed[key] != before[key], "应该改到了");
            s.Rehide(it, New());
            if (mode == HideMode.Full)
            {
                int same = Fs.List(s.Stores[1].ItemDir(it)).Count(f => blobs.Contains(f.Name));
                True(same == blobs.Count - 2, "只有改过的那一个文件（和它的附加流）应重新加密：" + same + "/" + blobs.Count);
            }
            s.Open(it, false, New());
            Same(changed, Print(p), "改动附加流后");
            s.Rehide(it, New());

            // 普通软件看不见：保险箱不让列目录（以普通用户身份运行时才有意义）
            foreach (string v in new[] { "E:\\.hbx", area + "\\profile\\.hbx" })
            {
                bool listed;
                try { Fs.List(v); listed = true; } catch (FsException) { listed = false; }
                Console.WriteLine("        " + v + (listed ? " 可以列出（当前身份不受权限限制）" : " 不允许列出"));
            }

            s.Unhide(it, false, New());
            Same(changed, Print(p), "放回原处后");
            s.Destroy();
            True(!Fs.Exists("E:\\.hbx") && !Fs.Exists(area + "\\profile\\.hbx"), "移除后不应留下保险箱");
            s.Dispose();
            Fault.Streams = null; withStreams = false;
        }

        // ==================== 只有真正的 Windows 上才测得了的 ====================

        [System.Runtime.InteropServices.DllImport("kernel32", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr GetModuleHandleW(string name);
        [System.Runtime.InteropServices.DllImport("kernel32", CharSet = System.Runtime.InteropServices.CharSet.Ansi)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);
        static readonly bool Wine = GetProcAddress(GetModuleHandleW("ntdll.dll"), "wine_get_version") != IntPtr.Zero;

        static bool Cmd(string line)
        {
            System.Diagnostics.ProcessStartInfo i = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c \"" + line + "\"") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(i)) { p.StandardOutput.ReadToEnd(); p.WaitForExit(); return p.ExitCode == 0; }
        }

        static FindEntry Entry(string p) { return Fs.List(Fs.Parent(p)).Single(f => f.Name == Fs.NameOf(p)); }

        static void Real(HideMode mode)
        {
            True(!Wine, "这一组只能在真正的 Windows 上运行");
            Fresh("real-" + mode);
            string p = area + "\\文件夹", far = area + "\\别处";
            Sample(p, false);
            Put(far + "\\别处的文件.txt", Data(1, 1000));

            // 目录联接、符号链接（没有权限建符号链接时跳过）、普通程序打不开的怪名字、压缩过的文件
            List<string> links = new List<string>();
            True(Cmd("mklink /J \"" + p + "\\联接\" \"" + far + "\""), "建立目录联接"); links.Add(p + "\\联接");
            if (Cmd("mklink /D \"" + p + "\\子 目录\\目录链接\" \"" + far + "\"")) links.Add(p + "\\子 目录\\目录链接");
            if (Cmd("mklink \"" + p + "\\文件链接.txt\" \"" + far + "\\别处的文件.txt\"")) links.Add(p + "\\文件链接.txt");
            foreach (string n in new[] { "con.txt", "尾巴是点.", "尾巴是空格 ", "NUL", "a b.  " }) Put(p + "\\怪名字\\" + n, Data(n.Length, 3000));
            Put(p + "\\压缩过.txt", new byte[300000]); Cmd("compact /c \"" + p + "\\压缩过.txt\"");
            foreach (string x in links) True(Entry(x).IsLink, "应是真的链接 " + x);
            Console.WriteLine("        链接 {0} 个", links.Count);

            SortedDictionary<string, string> before = Print(p), there = Print(far);
            Session s = Session.Create("pw", "");
            Item it = s.Hide(p, mode, New());
            True(!Fs.Exists(p), "隐藏后原位置应消失");
            Same(there, Print(far), "链接指向的地方不应受影响");
            s = Reopen(s, "pw"); it = s.Items[0];
            s.Open(it, false, New());
            Same(before, Print(p), "链接 " + mode); Same(there, Print(far), "打开后，别处");
            foreach (string x in links) True(Entry(x).IsLink, "还原后应仍是链接 " + x);
            Throws<HbException>(delegate { Survey.Of(p + "\\联接", New()); }, "不允许直接隐藏联接");

            // 保险箱不许列目录
            string vault = Places.RootFor("C:\\");
            Throws<FsException>(delegate { Fs.List(vault); }, "保险箱应不允许列目录");
            Throws<UnauthorizedAccessException>(delegate { Directory.GetFileSystemEntries(vault); }, "普通程序也应列不出来");

            // 命令行窗口停在里面：搬不走，必须原样放回；它一走就能藏
            Func<SortedDictionary<string, string>, SortedDictionary<string, string>> noTimes = x => x.Where(k => !k.Key.EndsWith("\\")).ToSorted();
            System.Diagnostics.ProcessStartInfo i = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c pause") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, WorkingDirectory = p + "\\子 目录\\更深" };
            System.Diagnostics.Process c = System.Diagnostics.Process.Start(i);
            System.Threading.Thread.Sleep(500);
            FsException busy = null;
            try { s.Rehide(it, New()); } catch (FsException e) { busy = e; }
            c.Kill(); c.WaitForExit();
            True(busy != null && busy.Busy, "有命令行窗口停在里面时，应报告被占用");
            True(it.State == ItemState.Open, "占用失败后应仍是打开状态");
            Same(noTimes(before), noTimes(Print(p)), "占用失败后内容应不变");

            // 播放器那样开着文件（允许别人读）；以及资源管理器、杀毒软件那样开着（什么都允许）
            using (new FileStream(p + "\\readme.txt", FileMode.Open, FileAccess.Read, FileShare.Read))
                Throws<FsException>(delegate { s.Rehide(it, New()); }, "文件被播放器打开时应报告被占用");
            Same(noTimes(before), noTimes(Print(p)), "文件被占用后内容应不变");
            using (new FileStream(p + "\\readme.txt", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                s.Rehide(it, New());
            True(it.State != ItemState.Open && !Fs.Exists(p), "允许改名的占用不应妨碍隐藏");
            s = Reopen(s, "pw"); it = s.Items[0]; RecoverAll(s);
            True(it.State == ItemState.Hidden, "占用结束后应清理干净");
            s.Open(it, false, New());
            Same(noTimes(before), noTimes(Print(p)), "占用之后打开");
            s.Unhide(it, false, New());
            Same(noTimes(before), noTimes(Print(p)), "放回原处");

            // 直接放在 C 盘根目录下的文件夹：普通用户也能藏、能原位打开
            string top = "C:\\根目录 " + Rand.Hex(3);
            Sample(top, true);
            try
            {
                SortedDictionary<string, string> was = Print(top);
                it = s.Hide(top, mode, New());
                True(!Fs.Exists(top), "根目录下的文件夹应消失");
                s.Open(it, false, New()); Same(was, Print(top), "根目录下的文件夹");
                s.Rehide(it, New()); s.Unhide(it, false, New()); Same(was, Print(top), "根目录下的文件夹，放回");
            }
            finally { Wipe(top); }

            // 搬得走、放不回的位置（C 盘根目录下的文件就是这样）：事先拒绝，原样不动。那里的文件夹不受影响
            string shut = area + "\\不许新建文件";
            Put(shut + "\\文件.txt", Data(5, 1000)); Sample(shut + "\\文件夹", true);
            Fs.SetAttr(shut, Native.ATTR_READONLY);     // “文档”这类文件夹都带着只读标记，不能因此误判
            True(Fs.MayAdd(shut, false) && Fs.MayAdd(shut, true) && Fs.MayAdd("C:\\", true), "普通位置应允许新建");
            Fs.SetAcl(shut, "D:P(D;;0x2;;;WD)(A;OICI;FA;;;WD)");
            SortedDictionary<string, string> kept = Print(shut);
            string said = null;
            try { s.Hide(shut + "\\文件.txt", mode, New()); } catch (HbException e) { said = e.Message; }
            True(said != null && said.Contains("放不回去"), "放不回去的文件应事先拒绝：" + said);
            True(s.Items.Count == 0, "拒绝之后不应留下记录");
            it = s.Hide(shut + "\\文件夹", mode, New()); s.Unhide(it, false, New());
            Same(noTimes(kept), noTimes(Print(shut)), "不许新建文件的位置，内容应不变");
            s.Destroy();
            True(!Fs.Exists(vault), "移除后不应留下保险箱");
            s.Dispose();
        }

        // ==================== 多个空间 ====================

        static Session In(string pw, int wrong) { return Session.Unlock(pw, wrong); }
        static string Names(Session s) { return string.Join(",", s.Items.Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray()); }

        // 用这个密码能进哪个空间：返回里面的项目，进不去返回 null。
        static string Peek(string pw, int wrong)
        {
            Session s = In(pw, wrong);
            if (s == null) return null;
            string n = Names(s);
            s.Dispose();
            return n;
        }

        static void Spaces()
        {
            Fresh("spaces");
            string root = Places.RootFor("C:\\"), dwork = "D:\\sp-" + Rand.Hex(3);
            Places.Drives = delegate { return new List<string> { "C:\\", "D:\\" }; };
            try
            {
                Wipe("D:\\.hbx");
                foreach (string n in new[] { "真的", "假的", "假的2" }) Sample(area + "\\" + n, true);
                Sample(dwork + "\\真的D", true); Sample(dwork + "\\假的D", true);
                SortedDictionary<string, string> real = Print(area + "\\真的"), realD = Print(dwork + "\\真的D"), fake = Print(area + "\\假的"), fakeD = Print(dwork + "\\假的D");
                Session s = Session.Create("真密码", "");
                s.Hide(area + "\\真的", HideMode.Full, New());
                s.Hide(dwork + "\\真的D", HideMode.Quick, New());
                True(!s.HasDecoy && s.NewVisits().Count == 0, "一开始没有伪装空间");
                Throws<HbException>(delegate { s.MakeDecoy("真密码", 0); }, "警报密码不能和真密码一样");
                True(!s.HasDecoy, "没建成就是没有");
                s.MakeDecoy("警报密码", 0);
                True(s.HasDecoy && s.DecoyTries == 0, "建好了");
                Throws<HbException>(delegate { s.ChangePassword("警报密码"); }, "真密码不能改成警报密码");
                s.Dispose();

                // 只有警报密码能进；进去之后和普通保险箱一样用
                True(Peek("随便", 99) == null, "没有设置时，输错多少次都进不去");
                s = In("警报密码", 0);
                True(s != null && s.Items.Count == 0 && s.Problems.Count == 0, "里面是空的，也不提示别的保险箱");
                True(!s.HasDecoy && s.NewVisits().Count == 0, "从里面看不出它是伪装的");
                s.Hide(area + "\\假的", HideMode.Quick, New());
                s.Hide(dwork + "\\假的D", HideMode.Full, New());
                Throws<HbException>(delegate { s.ChangePassword("真密码"); }, "不能把两个空间改成同一个密码");
                Throws<HbException>(delegate { s.Destroy(); }, "里面有项目时不能移除");
                foreach (Item i in s.Items) s.Unhide(i, false, New());
                Throws<HbException>(delegate { s.Destroy(); }, "在伪装空间里不能移除保险箱");
                Same(fake, Print(area + "\\假的"), "伪装空间里的项目"); Same(fakeD, Print(dwork + "\\假的D"), "伪装空间里 D 盘的项目");
                s.Hide(area + "\\假的", HideMode.Quick, New());
                s.Hide(dwork + "\\假的D", HideMode.Full, New());
                s.Dispose();
                True(Peek("真密码", 0) == "真的,真的D" && Peek("警报密码", 0) == "假的,假的D", "两个空间互不相见");

                // 真实空间知道有人进去过
                s = In("真密码", 0);
                List<Visit> v = s.NewVisits();
                True(v.Count == 2 && v.All(x => x.Alarm), "记下了两次警报");
                s.VisitsTold(v);
                True(s.NewVisits().Count == 0, "提醒过的不再提醒");

                // 输错几次就放进来
                s.DecoyTries = 3;
                True(s.DecoyTries == 3 && s.NewVisits().Count == 0, "改设置不算进去过");
                s.Dispose();
                True(Peek("错一", 1) == null && Peek("错二", 2) == null, "次数不够");
                True(Peek("错三", 3) == "假的,假的D", "够次数了");
                True(Peek("错三", 1) == "假的,假的D", "放进来过的密码以后也能进");
                True(Peek("错二", 1) == null, "别的错误密码仍然要够次数");
                True(Peek("真密码", 3) == "真的,真的D", "真密码始终打开真的");
                s = In("错三", 1);
                True(s.CheckPassword("错三") && s.CheckPassword("警报密码") && !s.CheckPassword("真密码"), "里面核对密码");
                s.ChangePassword("外人改的");
                s.Dispose();
                True(Peek("错三", 1) == null && Peek("外人改的", 1) == "假的,假的D" && Peek("警报密码", 1) == "假的,假的D", "外人改密码，警报密码照样能用");
                s = In("警报密码", 1); s.ChangePassword("警报密码二"); s.Dispose();
                True(Peek("外人改的", 1) == null && Peek("警报密码", 1) == null && Peek("警报密码二", 1) == "假的,假的D", "用警报密码进去改的，就是改警报密码");
                s = In("真密码", 0);
                True(s.NewVisits().Count == 7 && s.NewVisits().Count(x => !x.Alarm) == 4, "警报和输错分别记下：" + s.NewVisits().Count + "/" + s.NewVisits().Count(x => !x.Alarm));
                s.SetDecoyPassword("警报密码三");
                using (Session d = s.OpenDecoy()) True(Names(d) == "假的,假的D", "从真实空间直接进去布置");
                s.DecoyTries = 1;
                s.Dispose();
                True(Peek("第一次就错", 1) == "假的,假的D" && Peek("警报密码二", 1) != null && Peek("警报密码三", 1) != null, "输错一次就进");

                // 伪装空间里再设伪装空间：和真的表现得一样，也不影响真的
                s = In("警报密码三", 0);
                s.MakeDecoy("第三层", 0);
                using (Session d = s.OpenDecoy()) d.Hide(area + "\\假的2", HideMode.Full, New());
                s.Dispose();
                True(Peek("第三层", 0) == "假的2" && Fs.IsDir(root + "\\2"), "第三层");

                // 改真密码不影响伪装空间
                s = In("真密码", 0); s.ChangePassword("真密码二"); s.Dispose();
                True(Peek("真密码", 0) == null && Peek("真密码二", 0) == "真的,真的D" && Peek("第三层", 0) == "假的2", "改真密码");

                // 关掉伪装空间，里面的一起删掉，里层的也一起
                s = In("真密码二", 0);
                Throws<HbException>(delegate { s.Destroy(); }, "有项目不能移除");
                s.CloseDecoy(false, New());
                True(!s.HasDecoy && !Fs.Exists(root + "\\1") && !Fs.Exists(root + "\\2") && !Fs.Exists(area + "\\假的") && !Fs.Exists(area + "\\假的2"), "关掉以后都没了");
                True(Fs.IsDir("D:\\.hbx\\0") && !Fs.Exists("D:\\.hbx\\1"), "D 盘上只留真的");
                s.Dispose();
                True(Peek("警报密码三", 99) == null && Peek("第三层", 99) == null, "关掉以后进不去");

                // 重新建一个，这次关掉时放回原位置
                s = In("真密码二", 0);
                s.MakeDecoy("警报密码", 1);
                Sample(area + "\\假的", true); fake = Print(area + "\\假的");
                using (Session d = s.OpenDecoy()) d.Hide(area + "\\假的", HideMode.Full, New());
                s.CloseDecoy(true, New());
                Same(fake, Print(area + "\\假的"), "放回原位置");

                // 中间的号空着，后面的照样找得到
                s.Dispose();        // 开着的时候 Windows 不让改名
                Fs.Move(root + "\\0", root + "\\7");
                s = In("真密码二", 0);
                True(s != null && s.Items.Count == 2, "编号中间有空缺");
                foreach (Item i in s.Items) s.Unhide(i, false, New());
                Same(real, Print(area + "\\真的"), "真实空间的内容始终没变"); Same(realD, Print(dwork + "\\真的D"), "真实空间 D 盘的内容始终没变");

                // 建到一半的伪装空间，移除时一起清掉
                s.MakeDecoy("警报密码", 1);
                foreach (string k in new[] { "k", "k2" }) Fs.Delete(root + "\\0\\" + k);
                True(!s.HasDecoy, "没有密码信息就不算");
                s.Destroy();
                True(!Fs.Exists(root) && !Fs.Exists("D:\\.hbx"), "移除以后什么都不剩");
                s.Dispose();
            }
            finally { Fault.Hook = null; Tidy(dwork, "D:\\.hbx"); }
        }

        // 重装系统后设了和以前一样的密码：新旧两个保险箱一起打开，但主密钥不同，改密码时不能互相覆盖。
        static void SamePassword()
        {
            Fresh("same");
            string dwork = "D:\\sm-" + Rand.Hex(3);
            Places.Drives = delegate { return new List<string> { "C:\\", "D:\\" }; };
            try
            {
                Wipe("D:\\.hbx");
                Sample(area + "\\新的", true); Sample(dwork + "\\旧的", true);
                SortedDictionary<string, string> a = Print(area + "\\新的"), b = Print(dwork + "\\旧的");
                Session s = Session.Create("同一个", "旧提示");
                s.Hide(dwork + "\\旧的", HideMode.Full, New());
                s.Dispose();
                Places.ProfileBase = area + "\\profile2"; Fs.EnsureDir(Places.ProfileBase);
                Places.Drives = delegate { return new List<string> { "C:\\" }; };
                s = Session.Create("同一个", "新提示");
                s.Hide(area + "\\新的", HideMode.Full, New());
                s.Dispose();
                Places.Drives = delegate { return new List<string> { "C:\\", "D:\\" }; };
                s = Reopen(null, "同一个");
                True(Names(s) == "新的,旧的" && s.Stores[0].Key.KeyId != s.Stores[1].Key.KeyId, "两个不同的保险箱一起打开");
                True(Session.Hint() == "新提示", "提示用最后改过的");
                True(s.ChangePassword("换一个").Count == 0, "两个都改成了");
                s.SetHint("再换提示");
                s = Reopen(s, "换一个");
                True(Names(s) == "新的,旧的" && Session.Hint() == "再换提示", "改完还是两个");
                foreach (Item i in s.Items) s.Unhide(i, false, New());
                Same(a, Print(area + "\\新的"), "新的"); Same(b, Print(dwork + "\\旧的"), "旧的");
                s.Dispose();
            }
            finally { Tidy(dwork, "D:\\.hbx"); }
        }

        // 锁定页要问的：有哪几种保险箱。
        static string Kinds()
        {
            bool guarded, free;
            Session.Kinds(out guarded, out free);
            return (guarded ? "要密码" : "") + (free ? "不用密码" : "");
        }

        // 不设密码、清除密码、再设上。
        static void NoPassword()
        {
            Fresh("none");
            string dwork = "D:\\np-" + Rand.Hex(3), root = Places.RootFor("C:\\");
            Func<List<string>> both = delegate { return new List<string> { "C:\\", "D:\\" }; }, onlyC = delegate { return new List<string> { "C:\\" }; }, onlyD = delegate { return new List<string> { "D:\\" }; };
            Places.Drives = both;
            try
            {
                Wipe("D:\\.hbx");
                Sample(area + "\\C的", true); Sample(dwork + "\\D的", true);
                SortedDictionary<string, string> a = Print(area + "\\C的"), b = Print(dwork + "\\D的");
                True(Kinds() == "" && Session.Unlock("", 0) == null, "还没有保险箱");
                Session s = Session.Create("原来的密码", "小时候的狗");
                s.Hide(area + "\\C的", HideMode.Full, New());
                s.Hide(dwork + "\\D的", HideMode.Quick, New());
                True(!s.NoPassword, "有密码");
                s.Dispose();
                True(Kinds() == "要密码" && Session.Unlock("", 99) == null, "有密码的时候，空着进不去");

                // 清除：两个盘都不用密码了，旧密码作废，提示也没了，内容不变
                s = In("原来的密码", 0);
                True(s.ChangePassword("").Count == 0 && s.NoPassword && Session.Hint() == "", "清除密码，提示一起去掉");
                s.Dispose();
                True(Kinds() == "不用密码" && Session.Unlock("原来的密码", 99) == null, "旧密码作废");
                foreach (Func<List<string>> d in new[] { onlyC, onlyD }) { Places.Drives = d; True(Kinds() == "不用密码", "每个盘都清除了"); }
                Places.Drives = both;
                s = In("", 0);
                True(Names(s) == "C的,D的", "空着就能打开");
                foreach (Item i in s.Items) s.Open(i, false, New());
                Same(a, Print(area + "\\C的"), "清除密码后打开 C 盘的"); Same(b, Print(dwork + "\\D的"), "清除密码后打开 D 盘的");
                foreach (Item i in s.Items) s.Rehide(i, New());
                NoLeak(root + "\\0", secrets); NoLeak(root + "\\0", "小时候的狗");
                Throws<HbException>(delegate { s.MakeDecoy("警报密码", 3); }, "没有密码时不能建伪装空间");
                True(!s.HasDecoy, "没建成就是没有");

                // 再设上：马上又要密码
                True(s.ChangePassword("后来的密码").Count == 0 && !s.NoPassword, "再设上");
                s.SetHint("新提示");
                s.Dispose();
                True(Kinds() == "要密码" && Session.Unlock("", 99) == null && Session.Hint() == "新提示" && Peek("后来的密码", 0) == "C的,D的", "又要密码了");

                // 清除时 D 盘没插着：插上以后自动跟上
                Places.Drives = onlyC;
                s = In("后来的密码", 0); s.ChangePassword(""); s.Dispose();
                Places.Drives = both;
                True(Kinds() == "不用密码" && Peek("", 0) == "C的,D的", "D 盘自动跟上");
                Places.Drives = onlyD;
                True(Kinds() == "不用密码", "D 盘也清除了");
                // 设上时 D 盘没插着：插上以后，以新的为准
                Places.Drives = onlyC;
                s = In("", 0); s.ChangePassword("第三个密码"); s.Dispose();
                Places.Drives = both;
                True(Kinds() == "要密码" && Session.Unlock("", 99) == null && Peek("第三个密码", 0) == "C的,D的", "D 盘上旧的不算数");
                Places.Drives = onlyD;
                True(Kinds() == "要密码", "D 盘也设上了");
                Places.Drives = both;

                // 有伪装空间时不能清除；在伪装空间里也不能；警报密码不能是空的。失败了，原来的都照旧
                s = In("第三个密码", 0);
                Throws<HbException>(delegate { s.MakeDecoy("", 3); }, "警报密码不能是空的");
                s.MakeDecoy("警报密码", 3);
                Throws<HbException>(delegate { s.ChangePassword(""); }, "有伪装空间时不能清除");
                Throws<HbException>(delegate { s.SetDecoyPassword(""); }, "警报密码不能清除");
                s.Dispose();
                s = In("警报密码", 0);
                Throws<HbException>(delegate { s.ChangePassword(""); }, "在伪装空间里不能清除");
                s.Dispose();
                s = In("猜错三次", 3);
                Throws<HbException>(delegate { s.ChangePassword(""); }, "输错密码进来的也不能");
                s.Dispose();
                True(Kinds() == "要密码" && Session.Unlock("", 99) == null && Peek("第三个密码", 0) == "C的,D的" && Peek("警报密码", 0) == "", "都照旧");
                s = In("第三个密码", 0); s.CloseDecoy(false, New());
                True(s.ChangePassword("").Count == 0, "关掉伪装空间就能清除");
                s.Dispose();

                // 另建一个有密码的：两个互不相干，不能都没有密码
                s = Session.Create("另一个密码", "另一个的提示");
                True(s.Items.Count == 0 && Kinds() == "要密码不用密码" && Session.Hint() == "另一个的提示", "两种都有");
                Throws<HbException>(delegate { s.ChangePassword(""); }, "已经有一个没有密码的");
                s.MakeDecoy("警报密码", 0);
                s.Dispose();
                True(Peek("", 0) == "C的,D的" && Peek("另一个密码", 0) == "" && Peek("警报密码", 0) == "", "各开各的");
                s = In("另一个密码", 0); s.CloseDecoy(false, New()); s.Destroy(); s.Dispose();

                // 又点了一次“开始使用”、还是不设密码：打开原来的，不会再建一个
                s = Session.Create("", "多余的提示");
                True(Names(s) == "C的,D的" && Session.Hint() == "", "打开原来的");
                foreach (Item i in s.Items) s.Unhide(i, false, New());
                Same(a, Print(area + "\\C的"), "放回 C 盘的"); Same(b, Print(dwork + "\\D的"), "放回 D 盘的");
                s.Destroy(); s.Dispose();
                True(Kinds() == "" && !Fs.Exists(root) && !Fs.Exists("D:\\.hbx"), "移除以后什么都不剩");

                // 一开始就不设密码
                s = Session.Create("", "用不着的提示");
                True(s.NoPassword && Session.Hint() == "", "不设密码，也不留提示");
                s.Hide(dwork + "\\D的", HideMode.Full, New());
                s.Dispose();
                True(Kinds() == "不用密码" && Peek("", 0) == "D的", "直接打开");
                s = In("", 0); s.Unhide(s.Items[0], false, New());
                Same(b, Print(dwork + "\\D的"), "放回");
                s.Destroy(); s.Dispose();
            }
            finally { Fault.Hook = null; Tidy(dwork, "D:\\.hbx"); }
        }

        static void Hints()
        {
            Fresh("hints");
            True(Session.Hint() == "", "没有保险箱时");
            Session s = Session.Create("真密码123", "小时候的狗");
            True(Session.Hint() == "小时候的狗", "建立时的提示");
            string longest = new string('长', KeyFile.HintMax);
            s.SetHint(longest); True(Session.Hint() == longest, "最长的提示");
            s.SetHint(""); True(Session.Hint() == "", "去掉提示");
            s.SetHint("老地方😀"); True(Session.Hint() == "老地方😀", "表情");
            True(s.CheckPassword("真密码123"), "改提示不影响密码");
            foreach (string bad in new[] { "真密码123", "密码是 真密码123 哦", "密码：真密码123" }) True(s.GivesAway(bad), "写了密码：" + bad);
            foreach (string good in new[] { "小时候的狗", "", "真密码", "13800138000" }) True(!s.GivesAway(good), "没写密码：" + good);
            s.ChangePassword("My pass, 9!");
            foreach (string bad in new[] { "My pass, 9!", "密码：My pass, 9!", "是My pass, 9!吗，嗯", "xMy pass, 9!x" }) True(s.GivesAway(bad), "密码里有空格和标点：" + bad);
            True(!s.GivesAway("真密码123") && !s.GivesAway("My pass, 9") && !s.GivesAway(new string('9', KeyFile.HintMax)), "旧密码、只写一部分不算");
            s.ChangePassword("真密码123");
            s.Dispose();
            s = In("真密码123", 0);
            True(s.GivesAway("就是真密码123"), "重新解锁以后也认得出");
            s.MakeDecoy("警报密码", 0);
            True(Session.Hint() == "老地方😀", "建伪装空间不影响提示");
            using (Session d = s.OpenDecoy()) d.SetHint("外人改的");
            True(Session.Hint() == "外人改的", "最后改的说了算");
            s.SetHint("改回来"); True(Session.Hint() == "改回来", "真实空间再改回来");
            s.Dispose();
            Session t = Session.Create("另一个密码", "");
            True(t.Items.Count == 0 && Session.Hint() == "" && Fs.IsDir(Places.RootFor("C:\\") + "\\2"), "忘了密码，另建一个");
            t.Dispose();
            t = Session.Create("真密码123", "");
            True(t.HasDecoy, "想起了以前的密码：直接打开原来的");
            t.Dispose();
        }

        // 预设内容：时间都在过去、先后合理；能藏能还原；重名时换个名字。
        static void Scenes()
        {
            Fresh("scenes");
            Session s = Session.Create("真密码", "");
            for (int kind = 0; kind < Scene.All.Length; kind++)
                for (int again = 1; again <= 3; again++)
                {
                    string dir = Scene.Build(kind, area);
                    True(Fs.NameOf(dir) == Scene.All[kind][0] + (again > 1 ? " " + again : ""), "文件夹的名字");
                    string[] files = System.IO.Directory.GetFiles(dir);
                    True(files.Length >= 2, "至少两个文件");
                    foreach (string f in files)
                        True(System.IO.File.GetCreationTime(f) <= System.IO.File.GetLastWriteTime(f) && System.IO.File.GetLastWriteTime(f) < DateTime.Now, "时间合理：" + f);
                    SortedDictionary<string, string> before = Print(dir);
                    s.Hide(dir, HideMode.Full, New());
                    s.Open(s.Items[0], false, New());
                    Same(before, Print(dir), "藏起来再打开");
                    s.Unhide(s.Items[0], false, New());
                }
            s.Dispose();
        }

        static void Makers()
        {
            string words = System.IO.File.ReadAllText(Environment.GetEnvironmentVariable("HB_WORDS") ?? "words.txt");
            Maker.Load(words);
            HashSet<string> known = new HashSet<string>(words.Split(new[] { '\n', ' ', '\r' }, StringSplitOptions.RemoveEmptyEntries));
            True(words.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ')[1]).Distinct().Count() == 1024, "1024 个不重复的词");
            HashSet<string> seen = new HashSet<string>();
            Dictionary<string, int> first = new Dictionary<string, int>();
            for (int i = 0; i < 20000; i++)
            {
                int n = Maker.MinWords + i % (Maker.MaxWords - Maker.MinWords + 1);
                Made m = Maker.Phrase(n, i % 2 == 0);
                string[] p = m.Text.Split('-'), w = m.Words.Split(' ');
                True(p.Length == n + (i % 2 == 0 ? 1 : 0) && w.Length == p.Length && p.Take(n).Concat(w.Take(n)).All(known.Contains) && p.Take(n).Distinct().Count() == n, "词组：" + m.Text);
                True(Maker.Explain(m.Text) == m.Words, "认得出自己生成的词组");
                True(seen.Add(m.Text) || n == 3, "不该重复");
                int c; first.TryGetValue(p[0], out c); first[p[0]] = c + 1;
                int length = Maker.MinLength + i % (Maker.MaxLength - Maker.MinLength + 1);
                m = Maker.Random(length, i % 2 == 0);
                True(m.Text.Length == length && m.Text.Any(char.IsLower) && m.Text.Any(char.IsUpper) && m.Text.Any(char.IsDigit) && m.Text.Any(x => !char.IsLetterOrDigit(x)) == (i % 2 == 0) && m.Text.IndexOfAny("lI1oO0".ToCharArray()) < 0, "随机：" + m.Text);
                True((m.Text.Length < 12 || seen.Add(m.Text)) && Maker.Explain(m.Text) == "", "不该重复，也不是词组");
            }
            // 20000 次里每个词大约出现 19.5 次。偏差太大说明不均匀
            double chi = 0;
            foreach (string l in words.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)) { int c; first.TryGetValue(l.Split(' ')[1].Trim(), out c); double e = 20000 / 1024.0; chi += (c - e) * (c - e) / e; }
            True(chi > 800 && chi < 1270, "每个词的机会一样（卡方 " + (int)chi + "，应在 1023 左右）");
            True(Maker.Level(Maker.Phrase(3, false).Bits) == 1 && Maker.Level(Maker.Phrase(4, true).Bits) == 3 && Maker.Level(Maker.Phrase(5, true).Bits) == 4 && Maker.Level(Maker.Random(16, true).Bits) == 4, "强度分级");
            foreach (double b in new double[] { 20, 28, 33, 36.6, 46.5, 56, 64, 80, 128 }) Console.WriteLine("        " + b + " 比特：" + Maker.Level(b) + "，" + Maker.Time(b));
        }

        // 伪装空间、密码、提示的每个改动，在每一次动磁盘之前断电（或出错）：真实空间必须完好，这件事也能重做。
        static void Unbroken(string what, bool cut, int part, int parts)
        {
            Fs.RetryDelay = 0;
            int runs = 0;
            for (int k = 1 + part; ; k += parts)
            {
                Fresh("unbroken-" + what + cut + part);
                string p = area + "\\真的", q = area + "\\假的";
                Sample(p, true);
                SortedDictionary<string, string> before = Print(p), fake = null;
                Session s = Session.Create(what == "set" ? "" : "真密码", "旧提示");
                s.Hide(p, HideMode.Full, New());
                if (what != "make" && what != "clear" && what != "set")
                {
                    Sample(q, true); fake = Print(q);
                    s.MakeDecoy("警报密码", 2);
                    using (Session d = s.OpenDecoy()) d.Hide(q, HideMode.Quick, New());
                }
                if (what == "wrong") s.Dispose();
                Action<Session> act = delegate (Session x)
                {
                    switch (what)
                    {
                        case "make": if (!x.HasDecoy) x.MakeDecoy("警报密码", 2); break;
                        case "delete": if (x.HasDecoy) x.CloseDecoy(false, New()); break;
                        case "return": if (x.HasDecoy) x.CloseDecoy(true, New()); break;
                        case "alarm": if (!x.CheckPassword("警报二")) x.SetDecoyPassword("警报二"); break;
                        case "tries": x.DecoyTries = 1; break;
                        case "wrong": using (Session d = In("随便", 2)) True(d != null, "放进来"); break;
                        case "hint": x.SetHint("新提示"); break;
                        case "password": x.ChangePassword("真密码二"); break;
                        case "clear": x.ChangePassword(""); break;
                        case "set": x.ChangePassword("真密码"); break;
                    }
                };
                int n = 0; string at = "";
                Fault.Hook = delegate (string step)
                {
                    if (++n < k || (!cut && n > k)) return;
                    if (n == k) at = step;
                    if (cut) throw new PowerCut();
                    throw new FsException(112, "C:\\测试");
                };
                try { act(s); }
                catch (PowerCut) { }
                catch (HbException) { }
                Fault.Hook = null;
                s.Dispose();
                if (n < k) break;
                string where = what + " 第 " + k + " 步（" + at + "）" + (cut ? "断电" : "出错");
                try
                {
                    s = In("真密码", 0);
                    if (s == null && what == "password") s = In("真密码二", 0);
                    if (s == null && (what == "clear" || what == "set")) s = In("", 0);
                    True(s != null && Names(s) == "真的", "真实空间");
                    if (what == "wrong") s.Dispose();
                    if (what != "password" || s.CheckPassword("真密码")) act(s);
                    if (what == "wrong") s = In("真密码", 0);
                    bool gone = what == "delete" || what == "return" || what == "clear" || what == "set";
                    True(s.HasDecoy != gone, "重做之后");
                    if (what == "return") Same(fake, Print(q), "伪装空间的项目放回去"); else True(!Fs.Exists(q), "伪装空间的项目还藏着");
                    s.Unhide(s.Items[0], false, New());
                    Same(before, Print(p), "真实空间的内容");
                    s.Dispose();
                    True(Peek(what == "alarm" ? "警报二" : "警报密码", 0) == (gone ? null : what == "make" ? "" : "假的"), "伪装空间");
                    if (what == "tries") True(Peek("随便", 1) != null, "次数");
                    if (what == "wrong") True(Peek("随便", 1) != null, "记住了这个密码");
                    if (what == "hint") True(Session.Hint() == "新提示", "提示");
                    if (what == "clear") True(Kinds() == "不用密码" && Session.Hint() == "", "清除了");
                    if (what == "set") True(Kinds() == "要密码", "设上了");
                    s = In("真密码", 0) ?? In("真密码二", 0) ?? In("", 0);
                    if (!gone) s.CloseDecoy(false, New());
                    s.Destroy(); s.Dispose();
                    True(!Fs.Exists(Places.RootFor("C:\\")), "全部移除后不留东西");
                }
                catch (Exception e) { throw new Exception(where + "\n" + e); }
                runs++;
            }
            True(runs > 0, "至少要有几步");
            Console.WriteLine("  {0} 空间-{1} [{2}/{3}]：测了 {4} 个点，内容全部完好", cut ? "断电" : "出错", what, part + 1, parts, runs);
        }

        // 只隐藏、不还原，然后退出：留给外部程序直接扫描磁盘，看有没有残留。
        static void Leave()
        {
            Fresh("leave");
            Places.Drives = delegate { return new List<string> { "C:\\", "E:\\" }; };
            Session s = Session.Create("pw", "");
            foreach (HideMode mode in new[] { HideMode.Full, HideMode.Quick })
            {
                string p = "E:\\资料\\" + (mode == HideMode.Full ? "完整秘密夹" : "快速秘密夹");
                Sample(p, false);
                Item it = s.Hide(p, mode, New());
                s.Open(it, false, New());
                Put(p + "\\后来加的隐私.txt", Encoding.UTF8.GetBytes("MARKER-LATER"));
                s.Rehide(it, New());
            }
            s.Dispose();
        }

        // ==================== 断电与出错测试 ====================

        // 准备好某个操作之前的状态，返回要执行的动作。expect 是最终应有的内容。
        // 名字带 -merge 的：有程序占着一个子目录，不能整体改名，只能逐个搬。
        static Action Arrange(string what, HideMode mode, out Session s, out SortedDictionary<string, string> expect)
        {
            string p = area + "\\秘密文件夹";
            if (what.EndsWith("-merge"))
            {
                Action inner = Arrange(what.Substring(0, what.Length - 6), mode, out s, out expect);
                string sub = p + "\\子 目录\\更深";
                return delegate { Fault.RefuseMove = x => Fs.Within(sub, x); inner(); };
            }
            Sample(p, true);
            s = Session.Create("pw", "");
            Session t = s;
            expect = Print(p);
            if (what == "hide") return delegate { t.Hide(p, mode, New()); };
            Item it = s.Hide(p, mode, New());
            if (what == "open") return delegate { t.Open(it, false, New()); };
            if (what == "unhide") return delegate { t.Unhide(it, false, New()); };
            s.Open(it, false, New());
            if (what == "rehide")
            {
                Put(p + "\\新增.txt", Data(50, 5000));
                Put(p + "\\readme.txt", Encoding.UTF8.GetBytes("改过的内容"));
                Fs.Delete(p + "\\空文件.dat");
                expect = Print(p);
                return delegate { t.Rehide(it, New()); };
            }
            if (what == "stash") return delegate { t.Stash(); };
            throw new Exception("未知操作 " + what);
        }

        // 无论停在哪一步，恢复之后内容必须完整：要么还在原位置，要么能从保险箱打开。
        static void Intact(Session s, SortedDictionary<string, string> expect, string where)
        {
            string p = area + "\\秘密文件夹";
            if (s.Items.Count == 0) { True(Fs.Exists(p), where + "：项目没了，原件也没了"); Same(expect, Print(p), where); return; }
            True(s.Items.Count == 1, where + "：项目数量");
            Item it = s.Items[0];
            if (it.State == ItemState.Open) { Same(expect, Print(p), where + "（打开状态）"); s.Rehide(it, New()); }
            True(it.State == ItemState.Hidden && !Fs.Exists(p), where + "：应处于隐藏状态");
            True(Fs.List(area).Count == 1, where + "：原位置旁边留下了 " + string.Join(",", Fs.List(area).Select(f => f.Name).ToArray()));
            NoLeak(Places.RootFor("C:\\") + "\\0", secrets);
            foreach (FindEntry f in Fs.List(s.Stores[0].ItemDir(it))) True("mherl".IndexOf(f.Name[0]) >= 0, where + "：保险箱里有残留 " + f.Name);
            s.Open(it, false, New());
            Same(expect, Print(p), where);
            s.Unhide(it, false, New());
            Same(expect, Print(p), where + "（取消隐藏）");
            True(Fs.List(Places.RootFor("C:\\") + "\\0").Count == 5, where + "：保险箱没清干净");
        }

        static void Crash(string what, HideMode mode, int part, int parts)
        {
            Fs.RetryDelay = 0;
            int steps = 0, runs = 0;
            for (int k = 1 + part; ; k += parts)
            {
                Fresh("crash-" + what + "-" + mode + "-" + part);
                Session s; SortedDictionary<string, string> expect;
                Action act = Arrange(what, mode, out s, out expect);
                int n = 0; string at = "";
                Fault.Hook = delegate (string step) { if (++n >= k) { if (n == k) at = step; throw new PowerCut(); } };
                bool cut = false;
                try { act(); } catch (PowerCut) { cut = true; }
                if (!cut && n >= k) cut = true;     // 被中途的容错逻辑吞掉，也算断过电
                Fault.Hook = null; Fault.RefuseMove = null;
                s.Dispose();
                if (!cut) { steps = n; break; }

                // 恢复过程中再断一次电
                int k2 = (k * 7) % 40 + 1, n2 = 0;
                Fault.Hook = delegate (string step) { if (++n2 >= k2) throw new PowerCut(); };
                try { s = Session.Unlock("pw", 0); foreach (Item i in s.Items) if (Session.Unfinished(i)) s.Recover(i, New()); }
                catch (PowerCut) { }
                Fault.Hook = null;
                if (s != null) s.Dispose();

                string where = what + "/" + mode + " 第 " + k + " 步（" + at + "）断电";
                try
                {
                    s = Reopen(null, "pw");
                    RecoverAll(s);
                    Intact(s, expect, where);
                    s.Dispose();
                }
                catch (Exception e) { throw new Exception(where + "\n" + e); }
                runs++;
            }
            Console.WriteLine("  断电 {0}/{1} [{2}/{3}]：共 {4} 步，测了 {5} 个断电点，内容全部完好", what, mode, part + 1, parts, steps, runs);
        }

        static void Fail(string what, HideMode mode, int part, int parts)
        {
            Fs.RetryDelay = 0;
            int runs = 0;
            foreach (int code in new[] { 112, 5 })
                for (int k = 1 + part; ; k += parts)
                {
                    Fresh("fail-" + what + "-" + mode + "-" + part);
                    Session s; SortedDictionary<string, string> expect;
                    Action act = Arrange(what, mode, out s, out expect);
                    int n = 0; string at = "";
                    // 只坏这一次（磁盘满、被杀毒软件拦了一下），之后恢复正常。权限错误会自动重试，所以连坏几次。
                    int bad = code == 5 ? 10 : 1;
                    Fault.Hook = delegate (string step) { n++; if (n >= k && n < k + bad) { if (n == k) at = step; throw new FsException(code, "C:\\测试"); } };
                    bool threw = false;
                    try { act(); } catch (HbException) { threw = true; }
                    Fault.Hook = null; Fault.RefuseMove = null;
                    if (n < k) { s.Dispose(); break; }
                    string where = what + "/" + mode + " 第 " + k + " 步（" + at + "）出错 " + code + (threw ? "，操作报错" : "，操作自行克服");
                    try
                    {
                        // 不重启，直接在同一次会话里继续用
                        RecoverAll(s);
                        Intact(s, expect, where);
                        s = Reopen(s, "pw");
                        if (code == 112) True(s.Items.Count == 0, where + "：重启后不应有残留");
                        RecoverAll(s);
                        True(s.Items.Count == 0, where + "：重启并恢复后");
                        s.Dispose();
                    }
                    catch (Exception e) { throw new Exception(where + "\n" + e); }
                    runs++;
                }
            Console.WriteLine("  出错 {0}/{1} [{2}/{3}]：测了 {4} 个出错点，内容全部完好", what, mode, part + 1, parts, runs);
        }

        // ==================== 入口 ====================

        static byte[] Hex(string s) { byte[] b = new byte[s.Length / 2]; for (int i = 0; i < b.Length; i++) b[i] = System.Convert.ToByte(s.Substring(2 * i, 2), 16); return b; }

        static void Step(string name, Action a)
        {
            int c = checks; DateTime t = DateTime.Now;
            a();
            Console.WriteLine("  通过  {0}（{1} 项检查，{2:0.0} 秒）", name, checks - c, (DateTime.Now - t).TotalSeconds);
        }

        static int Main(string[] a)
        {
            Fault.KeepListing = Environment.GetEnvironmentVariable("HB_KEEP_LISTING") == "1";
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                work = a[0];
                string what = a[1];
                KeyFile.Cost = 10;      // 测试时用小强度，跑得快；真实强度由 scrypt 对照测试覆盖
                HideMode mode = a.Length > 3 && a[3] == "quick" ? HideMode.Quick : HideMode.Full;
                int part = a.Length > 5 ? int.Parse(a[4]) : 0, parts = a.Length > 5 ? int.Parse(a[5]) : 1;
                if (what == "scrypt")
                {
                    DateTime t = DateTime.Now;
                    Console.WriteLine(BitConverter.ToString(Scrypt.Derive(Hex(a[2] == "-" ? "" : a[2]), Hex(a[3] == "-" ? "" : a[3]), int.Parse(a[4]), int.Parse(a[5]), int.Parse(a[6]), int.Parse(a[7]))).Replace("-", "").ToLowerInvariant() + " " + (int)(DateTime.Now - t).TotalMilliseconds);
                    return 0;
                }
                if (what == "blob")
                {
                    foreach (int n in new[] { 0, 1, 16, Blob.Chunk - 1, Blob.Chunk, Blob.Chunk + 1, 2 * Blob.Chunk + 777 })
                    {
                        string p = work + "\\blob" + n; Wipe(p);
                        Blob.Write(p, Data(1, 32), new MemoryStream(Data(n + 3, n)), n, New());
                        Put(p + ".plain", Data(n + 3, n)); Put(p + ".key", Data(1, 32));
                        Console.WriteLine(n);
                    }
                    return 0;
                }
                ignoreDirTimes = a.Length > 2 && a[2].EndsWith("-merge");
                if (what == "crash" || what == "fail") exact = false;
                if ((what == "crash" || what == "fail") && a[2].StartsWith("space-")) { Unbroken(a[2].Substring(6), what == "crash", part, parts); return 0; }
                if (what == "crash") { Crash(a[2], mode, part, parts); return 0; }
                if (what == "fail") { Fail(a[2], mode, part, parts); return 0; }
                foreach (string t in what.Split(','))
                    switch (t)
                    {
                        case "round": Step("往返（完整加密）", () => RoundTrip(HideMode.Full)); Step("往返（快速）", () => RoundTrip(HideMode.Quick)); break;
                        case "single": Step("单个文件（完整加密）", () => SingleFile(HideMode.Full)); Step("单个文件（快速）", () => SingleFile(HideMode.Quick)); break;
                        case "password": Step("密码、多个磁盘、重装系统", Passwords); Step("新旧保险箱同一个密码", SamePassword); Step("没有密码", NoPassword); break;
                        case "spaces": Step("伪装空间", Spaces); Step("密码提示", Hints); Step("预设内容", Scenes); Step("密码生成", Makers); break;
                        case "damage": Step("数据损坏", Damage); break;
                        case "links": Step("目录联接与硬链接", Links); break;
                        case "busy": Step("文件被占用", Busy); break;
                        case "real-full": Step("真 Windows（完整加密）", () => Real(HideMode.Full)); break;
                        case "real-quick": Step("真 Windows（快速）", () => Real(HideMode.Quick)); break;
                        case "leave": Step("隐藏后留在磁盘上", Leave); break;
                        case "ntfs-full": Step("真 NTFS（完整加密）", () => Ntfs(HideMode.Full)); break;
                        case "ntfs-quick": Step("真 NTFS（快速）", () => Ntfs(HideMode.Quick)); break;
                        case "selfcheck": Step("自检", SelfChecks); break;
                        case "misc": Step("嵌套、删除、取消、关机、禁止位置", Misc); break;
                        default: throw new Exception("未知测试 " + t);
                    }
                return 0;
            }
            catch (Exception e) { Console.WriteLine("  失败  " + e); return 1; }
        }
    }
}
