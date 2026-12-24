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
                uint a = s.Attr & 0x27;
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
                    if (Fault.Streams != null)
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

        static void Wipe(string p) { if (Fs.Exists(p)) Fs.Purge(p, false, null); }

        static Op New() { return new Op(); }

        static Session Reopen(Session s, string pw)
        {
            if (s != null) s.Dispose();
            Session n = Session.Unlock(pw);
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
            Session s = Session.Create("密码123");
            Item it = s.Hide(p, mode, New());
            True(!Fs.Exists(p), "隐藏后原位置应该消失");
            True(Fs.List(area).Count == 1, "原位置旁边不应留下任何东西");
            True(it.State == ItemState.Hidden, "状态");
            NoLeak(Places.RootFor("C:\\") + "\\0", secrets);

            True(Session.Unlock("错误的密码") == null, "错误密码应该打不开");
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
                Session s = Session.AnyVault() ? Reopen(null, "pw") : Session.Create("pw");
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
                Session s = Session.Create("旧密码");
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
                True(Session.Unlock("旧密码") == null, "改密码后旧密码应失效，即使 D 盘还是旧的");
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
                Throws<HbException>(delegate { other = Session.Unlock("新密码"); }, "同时打开两个应被拒绝");
                s.Open(s.Items[0], false, New());
                Same(a, Print(area + "\\甲"), "C 盘");
                // 密码信息主文件损坏时用备份
                s.Dispose();
                Put(Places.RootFor("C:\\") + "\\0\\k", Data(1, 120));
                s = Reopen(null, "新密码");
                s.Dispose();
            }
            finally { Fault.Hook = null; Wipe(dwork); Wipe("D:\\.hbx"); }
        }

        static void Damage()
        {
            Fresh("damage");
            string p = area + "\\文件夹";
            Sample(p, false);
            SortedDictionary<string, string> before = Print(p);
            Session s = Session.Create("pw");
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
            s = Session.Create("pw"); it = s.Hide(p, HideMode.Quick, New());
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
                Session s = Session.Create("pw");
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
                s = Session.Create("pw");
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
                Session s = Session.Create("pw");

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
                s = Session.Create("pw");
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
            Session s = Session.Create("pw");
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
            Session s = Session.Create("pw");
            s.FirstUse = SelfCheck.Run;
            Sample(area + "\\甲", true);
            Item it = s.Hide(area + "\\甲", HideMode.Full, New());
            Throws<HbException>(delegate { s.Destroy(); }, "还有项目时不能移除");
            s.Unhide(it, false, New());
            s.Destroy();
            True(Fs.List(area + "\\profile").Count == 0 && !Session.AnyVault(), "移除后不应留下任何东西");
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
            Fault.Streams = ProbeStreams;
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

            Session s = Session.Create("pw");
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
            True(changed["\\私密照片.jpg:流 一"] != before["\\私密照片.jpg:流 一"], "应该改到了");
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
            Fault.Streams = null;
        }

        // 只隐藏、不还原，然后退出：留给外部程序直接扫描磁盘，看有没有残留。
        static void Leave()
        {
            Fresh("leave");
            Places.Drives = delegate { return new List<string> { "C:\\", "E:\\" }; };
            Session s = Session.Create("pw");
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
            s = Session.Create("pw");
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
                try { s = Session.Unlock("pw"); foreach (Item i in s.Items) if (Session.Unfinished(i)) s.Recover(i, New()); }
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
                if (what == "crash") { Crash(a[2], mode, part, parts); return 0; }
                if (what == "fail") { Fail(a[2], mode, part, parts); return 0; }
                foreach (string t in what.Split(','))
                    switch (t)
                    {
                        case "round": Step("往返（完整加密）", () => RoundTrip(HideMode.Full)); Step("往返（快速）", () => RoundTrip(HideMode.Quick)); break;
                        case "single": Step("单个文件（完整加密）", () => SingleFile(HideMode.Full)); Step("单个文件（快速）", () => SingleFile(HideMode.Quick)); break;
                        case "password": Step("密码、多个磁盘、重装系统", Passwords); break;
                        case "damage": Step("数据损坏", Damage); break;
                        case "links": Step("目录联接与硬链接", Links); break;
                        case "busy": Step("文件被占用", Busy); break;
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
