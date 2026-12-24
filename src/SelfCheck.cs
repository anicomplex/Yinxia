// 第一次在某个磁盘上隐藏东西之前，先用临时文件在这个磁盘上完整走一遍：
// 隐藏 → 打开 → 改动 → 重新隐藏（同时有窗口停在里面）→ 取消隐藏，两种模式都走。
// 全部一致才放行。万一遇到没料到的系统环境，出问题的只是临时文件，不会是用户的文件。
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace HideBox
{
    internal static class SelfCheck
    {
        public static void Run(Volume v)
        {
            bool profile = Places.OnProfileDrive(v.Root);
            string dir = (profile ? Places.ProfileBase + "\\" : v.Root) + Fs.AnonPrefix + "-check-" + Rand.Hex(4);
            try
            {
                Fs.CreateDir(dir);
                Fs.SetAttr(dir, Native.ATTR_HIDDEN | Native.ATTR_SYSTEM);
                foreach (HideMode mode in new[] { HideMode.Full, HideMode.Quick }) Check(v, dir, mode);
            }
            catch (Exception e)
            {
                throw new HbException("在 " + v.Root.TrimEnd('\\') + " 盘上做安全自检时没有通过。为了不冒险，隐匣不会在这个磁盘上隐藏东西，你的文件没有被动过。\n\n原因：" + e.Message, e);
            }
            finally
            {
                try
                {
                    if (Fs.Exists(dir + "\\v")) Places.AllowListing(dir + "\\v", profile);
                    Fs.Purge(dir, false, null);
                }
                catch (HbException) { }     // 删不掉也只是留下几个临时文件
            }
        }

        static void Check(Volume v, string dir, HideMode mode)
        {
            string p = dir + "\\样本 " + mode, outside = dir + "\\外面 " + mode;
            Build(p, outside);
            SortedDictionary<string, string> before = Print(p), around = Print(outside);

            using (Session s = new Session())
            {
                byte[] master = Rand.Bytes(32);
                s.Stores.Add(Store.CreateIn(dir + "\\v", v, KeyFile.Make(Rand.Bytes(32), Rand.Bytes(32), master), master, false, null));

                Item it = s.Hide(p, mode, new Op());
                if (Fs.Exists(p)) throw new HbException("隐藏之后，原位置仍然能看到。");
                Same(around, Print(outside));       // 链接指向的、硬链接共用的东西不能受影响
                s.Open(it, false, new Op());
                Same(before, Print(p));

                Put(p + "\\新的.txt", 9, 5000);
                Put(p + "\\小 文件.txt", 10, 800);
                Fs.Delete(p + "\\空.txt");
                SortedDictionary<string, string> changed = Print(p);

                // 有程序正停在子文件夹里时，整体改名会被系统拒绝。这时允许做不成，但等它离开之后必须能接着做完。
                using (Native.CreateFileW(Fs.Lp(p + "\\子文件夹"), 1, Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                {
                    try { s.Rehide(it, new Op()); }
                    catch (HbException) { }
                }
                if (Session.Unfinished(it)) s.Recover(it, new Op());
                if (it.State == ItemState.Open) { Same(changed, Print(p)); s.Rehide(it, new Op()); }
                if (Fs.Exists(p) || it.State != ItemState.Hidden) throw new HbException("重新隐藏之后，原位置仍然能看到。");
                s.Unhide(it, false, new Op());
                Same(changed, Print(p));
                Same(around, Print(outside));
                if (s.Items.Count > 0) throw new HbException("取消隐藏之后，列表里仍有残留。");
            }
        }

        static void Build(string p, string outside)
        {
            Fs.CreateDir(outside);
            Put(outside + "\\别处的文件.txt", 1, 3000);
            Put(outside + "\\共用.bin", 2, 90000);

            Fs.CreateDir(p);
            Put(p + "\\空.txt", 0, 0);
            Put(p + "\\小 文件.txt", 3, 700);
            Put(p + "\\只读.jpg", 4, 70000);
            Put(p + "\\隐藏.ini", 5, 65536);
            Fs.SetAttr(p + "\\只读.jpg", Native.ATTR_READONLY | Native.ATTR_ARCHIVE);
            Fs.SetAttr(p + "\\隐藏.ini", Native.ATTR_HIDDEN | Native.ATTR_SYSTEM);
            Fs.CreateDir(p + "\\空文件夹");
            Fs.CreateDir(p + "\\子文件夹");
            Put(p + "\\子文件夹\\大一点.bin", 6, Blob.Chunk + 1);
            string deep = p + "\\子文件夹";
            for (int i = 0; i < 9; i++) deep += "\\很长的路径_abcdefghijklmnopqrstuvwxyz_" + i;    // 超过 260 个字符
            Fs.EnsureDir(deep);
            Put(deep + "\\深处.txt", 7, 100);

            // 下面三样不是每种磁盘格式都支持，建不了就跳过。
            try { Put(p + "\\小 文件.txt:hbx", 8, 300); } catch (HbException) { }
            Native.CreateHardLinkW(Fs.Lp(p + "\\共用的.bin"), Fs.Lp(outside + "\\共用.bin"), IntPtr.Zero);
            Junction(p + "\\联接", outside);
        }

        static void Put(string p, int seed, int size)
        {
            byte[] b = new byte[size];
            new Random(seed).NextBytes(b);
            using (FileStream f = Fs.CreateNew(p, true)) f.Write(b, 0, size);
        }

        // 建立目录联接，等同于 mklink /J。
        static void Junction(string link, string target)
        {
            byte[] sub = Encoding.Unicode.GetBytes(@"\??\" + target), print = Encoding.Unicode.GetBytes(target);
            MemoryStream m = new MemoryStream();
            BinaryWriter w = new BinaryWriter(m);
            w.Write(0xA0000003u);
            w.Write((ushort)(sub.Length + print.Length + 12)); w.Write((ushort)0);
            w.Write((ushort)0); w.Write((ushort)sub.Length);
            w.Write((ushort)(sub.Length + 2)); w.Write((ushort)print.Length);
            w.Write(sub); w.Write((ushort)0); w.Write(print); w.Write((ushort)0);
            byte[] b = m.ToArray();

            Fs.CreateDir(link);
            bool ok;
            using (SafeFileHandle h = Native.CreateFileW(Fs.Lp(link), Native.GENERIC_WRITE, Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING,
                Native.FLAG_BACKUP_SEMANTICS | Native.FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
            {
                int n;
                ok = !h.IsInvalid && Native.DeviceIoControl(h, 0x900A4, b, b.Length, null, 0, out n, IntPtr.Zero);
            }
            if (!ok) Fs.RemoveDir(link);
        }

        // 整棵目录的指纹：名字、大小、内容、只读/隐藏/系统属性、附加数据流。
        static SortedDictionary<string, string> Print(string root)
        {
            SortedDictionary<string, string> r = new SortedDictionary<string, string>(StringComparer.Ordinal);
            Walk(root, "", r);
            return r;
        }

        static void Walk(string dir, string rel, SortedDictionary<string, string> r)
        {
            foreach (FindEntry f in Fs.List(dir))
            {
                string p = Fs.Join(dir, f.Name), k = rel + "\\" + f.Name;
                if (f.IsLink) { r[k] = "链接 " + Hash(p + "\\别处的文件.txt"); continue; }
                if (f.IsDir) { r[k] = "文件夹"; Walk(p, k, r); continue; }
                string s = f.Size + " " + (f.Attr & 7) + " " + Hash(p);
                List<KeyValuePair<string, long>> streams = Fs.Streams(p);
                if (streams != null) foreach (KeyValuePair<string, long> x in streams) s += " " + x.Key + " " + Hash(p + x.Key);
                r[k] = s;
            }
        }

        static string Hash(string p)
        {
            using (FileStream f = Fs.OpenRead(p))
            using (SHA256 h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(f), 0, 12);
        }

        static void Same(SortedDictionary<string, string> a, SortedDictionary<string, string> b)
        {
            foreach (string k in a.Keys) if (!b.ContainsKey(k)) throw new HbException("“" + k + "”不见了。");
            foreach (KeyValuePair<string, string> x in b)
            {
                string old;
                if (!a.TryGetValue(x.Key, out old)) throw new HbException("多出了“" + x.Key + "”。");
                if (old != x.Value) throw new HbException("“" + x.Key + "”前后不一致。");
            }
        }
    }
}
