// 保险箱的磁盘格式。
//
//   C 盘（用户目录所在盘）放在 %LOCALAPPDATA%\.hbx，其他盘放在根目录的 .hbx，里面是：
//
//   <序号>\k  k2          盐、scrypt 参数、用密码加密的主密钥、密码提示（两份相同）。也可以没有密码，见 KeyFile.Stretch
//   <序号>\x  x2          索引：有哪些隐藏项目、原位置、当前状态（加密，两份相同）
//   <序号>\lock           程序运行期间占用，防止两个窗口同时改
//   <序号>\<项目编号>\
//       m<代>  m<代>b     清单：目录结构、文件名、时间、每个文件的密钥（加密，两份相同）
//       e<n>              加密后的文件内容
//       r<n>              快速模式下的原文件：改了名，开头已打乱
//       h<代>             快速模式下所有文件的开头部分（加密）
//       l<n>              快捷链接（符号链接、目录联接），原样保存
//       s                 刚从原位置搬进来、等待处理的原件
//
// 每个分区的保险箱都自带密码信息，不依赖 C 盘：重装系统后，其他盘上的内容用密码仍能打开。
// 一个分区上可以有好几个保险箱（序号不同），各有各的主密钥，互不相干。伪装空间就是这样做的，见 Session.cs。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace HideBox
{
    internal enum HideMode : byte { Full = 0, Quick = 1 }

    // 状态先写盘、再动文件。这样无论在哪一步断电，下次启动都知道该继续还是撤回（见 Engine.Recover）。
    internal enum ItemState : byte
    {
        Hiding = 1,     // 原件正搬进保险箱、正在加密；原件都还在
        Purging = 2,    // 已加密并校验完毕，正在清除原件
        Hidden = 3,
        Opening = 4,    // 正在往原位置旁边的临时目录还原
        Placing = 5,    // 还原完毕，正要改名成原来的名字
        Open = 6,       // 已在原位置，任何人都能看到
        Removing = 7    // 已永久放回原位置，正在删除保险箱里的副本
    }

    internal sealed class Item
    {
        public Store Store;
        public string Id;
        public bool IsDir;
        public HideMode Mode;
        public ItemState State;
        public string RelPath;          // 相对分区根目录，所以盘符变了也不影响
        public long Bytes, HiddenAt;
        public int Files, Gen;
        public string OutName;          // 还原时用的临时名字

        public string Path { get { return Store.Volume.Root + RelPath; } }
        public string Name { get { return Fs.NameOf("\\" + RelPath); } }
    }

    // 伪装空间被打开的一次记录。
    internal struct Visit
    {
        public long Time;
        public bool Alarm;              // 用的是警报密码；否则是输错密码放进来的
    }

    internal enum EntryKind : byte { Dir = 0, File = 1, Link = 2 }

    internal sealed class StreamEntry
    {
        public string Name;
        public long Size;
        public int Blob;
        public byte[] Key;
    }

    internal sealed class Entry
    {
        public EntryKind Kind;
        public string Rel;              // 相对项目顶层，顶层自己是空字符串
        public uint Attr;
        public long CTime, ATime, MTime, Size;
        public int Blob = -1;
        public bool Raw;                // 快速模式：原文件直接搬进来，没有整体加密
        public byte[] Key;
        public int HeadLen;
        public List<StreamEntry> Streams = new List<StreamEntry>();

        public bool Fresh;              // 这次需要新加密（不存盘）
        public Stamp Stamp;             // 扫描时的状态（不存盘）

        public bool Sealed { get { return Kind == EntryKind.File && !Raw; } }
    }

    // 文件名在 NTFS 里只是一串 16 位编码，不保证是合法文字，所以按原始编码存取，一个字都不会变。
    internal sealed class Out : BinaryWriter
    {
        public Out() : base(new MemoryStream()) { }
        public void Str(string s)
        {
            Write(s == null ? -1 : s.Length);
            if (s != null) foreach (char c in s) Write((ushort)c);
        }
        public void Blob(byte[] b) { Write(b == null ? -1 : b.Length); if (b != null) Write(b); }
        public byte[] Done() { Flush(); return ((MemoryStream)BaseStream).ToArray(); }
    }

    internal sealed class In : BinaryReader
    {
        public In(byte[] b) : base(new MemoryStream(b, false)) { }
        public string Str()
        {
            int n = ReadInt32();
            if (n < 0) return null;
            char[] c = new char[n];
            for (int i = 0; i < n; i++) c[i] = (char)ReadUInt16();
            return new string(c);
        }
        public byte[] Blob() { int n = ReadInt32(); return n < 0 ? null : ReadBytes(n); }
    }

    internal sealed class Manifest
    {
        public int Gen, NextBlob;
        public HideMode Mode;
        public string RelPath;
        public long HiddenAt, HeadBytes;
        public byte[] HeadKey;
        public List<Entry> Entries = new List<Entry>();     // 上级目录总在下级之前

        public byte[] ToBytes()
        {
            Out o = new Out();
            o.Write((byte)1);
            o.Write(Gen); o.Write(NextBlob); o.Write((byte)Mode);
            o.Str(RelPath); o.Write(HiddenAt); o.Write(HeadBytes); o.Blob(HeadKey);
            o.Write(Entries.Count);
            foreach (Entry e in Entries)
            {
                o.Write((byte)e.Kind); o.Str(e.Rel); o.Write(e.Attr);
                o.Write(e.CTime); o.Write(e.ATime); o.Write(e.MTime); o.Write(e.Size);
                o.Write(e.Blob); o.Write(e.Raw); o.Blob(e.Key); o.Write(e.HeadLen);
                o.Write(e.Streams.Count);
                foreach (StreamEntry s in e.Streams) { o.Str(s.Name); o.Write(s.Size); o.Write(s.Blob); o.Blob(s.Key); }
            }
            return o.Done();
        }

        public static Manifest FromBytes(byte[] b)
        {
            In r = new In(b);
            if (r.ReadByte() != 1) throw new HbException("这个隐藏项目是用更新版本的隐匣创建的，请使用新版本打开。");
            Manifest m = new Manifest();
            m.Gen = r.ReadInt32(); m.NextBlob = r.ReadInt32(); m.Mode = (HideMode)r.ReadByte();
            m.RelPath = r.Str(); m.HiddenAt = r.ReadInt64(); m.HeadBytes = r.ReadInt64(); m.HeadKey = r.Blob();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                Entry e = new Entry();
                e.Kind = (EntryKind)r.ReadByte(); e.Rel = r.Str(); e.Attr = r.ReadUInt32();
                e.CTime = r.ReadInt64(); e.ATime = r.ReadInt64(); e.MTime = r.ReadInt64(); e.Size = r.ReadInt64();
                e.Blob = r.ReadInt32(); e.Raw = r.ReadBoolean(); e.Key = r.Blob(); e.HeadLen = r.ReadInt32();
                for (int s = r.ReadInt32(); s > 0; s--)
                {
                    StreamEntry t = new StreamEntry();
                    t.Name = r.Str(); t.Size = r.ReadInt64(); t.Blob = r.ReadInt32(); t.Key = r.Blob();
                    e.Streams.Add(t);
                }
                m.Entries.Add(e);
            }
            return m;
        }
    }

    // 密码信息文件（k）。密码本身从不保存，只保存“用密码加密后的主密钥”。
    // 没用到的部分填随机数，看上去和用到的一样。
    internal sealed class KeyFile
    {
        public static int Cost = 17;            // scrypt N = 2^17，占 128 MB 内存
        public const int HintMax = 60;

        //        0 标记  4 scrypt 参数  8 第几次改动  12 编号  20 盐
        const int Main = 52,                    // 用密码加密的主密钥
                  Extra = 112,                  // 用另一个密码加密的主密钥：输错密码进了伪装空间之后，那个密码以后也能进
                  Free = 172,                   // 不用密码就能取出的主密钥和“输错几次”，只有伪装空间会用
                  HintAt = 233,                 // 密码提示：修改时间、长度、文字。不加密，因为解锁之前就要显示
                  SumAt = 504, Size = 512, Wrapped = 60;

        byte[] raw;

        public uint Gen { get { return BitConverter.ToUInt32(raw, 8); } }
        public string KeyId { get { return BitConverter.ToString(raw, 12, 8); } }
        public byte[] Salt { get { return Slice(20, 32); } }
        public byte[] Bytes { get { return raw; } }

        // 从没设置过提示时，时间是 0。
        public long HintTime { get { return BitConverter.ToInt64(raw, HintAt); } }
        public string Hint { get { return Encoding.Unicode.GetString(raw, HintAt + 9, 2 * Math.Min((int)raw[HintAt + 8], HintMax)); } }

        public static string IdOf(byte[] master) { return BitConverter.ToString(Seal.SubKey(master, "id"), 0, 8); }

        public static KeyFile Make(byte[] kek, byte[] salt, byte[] master)
        {
            byte[] b = new byte[Size];
            Encoding.ASCII.GetBytes("HBX1", 0, 4, b, 0);
            b[4] = (byte)Cost; b[5] = 8; b[6] = 1;
            Buffer.BlockCopy(Seal.SubKey(master, "id"), 0, b, 12, 8);
            Buffer.BlockCopy(salt, 0, b, 20, 32);
            Buffer.BlockCopy(Rand.Bytes(HintAt - Extra), 0, b, Extra, HintAt - Extra);
            KeyFile k = new KeyFile();
            k.raw = b;
            return k.WithPassword(kek, master);
        }

        // 以下几个都返回改好的新的一份，原来的不变。
        public KeyFile WithPassword(byte[] kek, byte[] master) { return With(Main, Seal.Wrap(kek, master, Aad), Extra, Rand.Bytes(Wrapped)); }
        public KeyFile WithExtra(byte[] kek, byte[] master) { return With(Extra, Seal.Wrap(kek, master, Aad), 0, null); }

        // tries：输错几次密码就放进来，0 表示不放。
        public KeyFile WithFree(int tries, byte[] master)
        {
            byte[] b = new byte[33];
            b[0] = (byte)tries;
            Buffer.BlockCopy(master, 0, b, 1, 32);
            return With(Free, tries == 0 ? Rand.Bytes(HintAt - Free) : Seal.Wrap(Seal.SubKey(Salt, "free"), b, Aad), 0, null);
        }

        public KeyFile WithHint(string hint, long time)
        {
            byte[] b = new byte[9 + 2 * HintMax];
            Buffer.BlockCopy(BitConverter.GetBytes(time), 0, b, 0, 8);
            b[8] = (byte)hint.Length;
            Encoding.Unicode.GetBytes(hint, 0, hint.Length, b, 9);
            return With(HintAt, b, 0, null);
        }

        KeyFile With(int at, byte[] part, int at2, byte[] part2)
        {
            KeyFile k = new KeyFile();
            k.raw = (byte[])raw.Clone();
            Buffer.BlockCopy(BitConverter.GetBytes(Gen + 1), 0, k.raw, 8, 4);
            Buffer.BlockCopy(part, 0, k.raw, at, part.Length);
            if (part2 != null) Buffer.BlockCopy(part2, 0, k.raw, at2, part2.Length);
            Buffer.BlockCopy(Sum(k.raw), 0, k.raw, SumAt, 8);
            return k;
        }

        byte[] Slice(int at, int n)
        {
            byte[] b = new byte[n];
            Buffer.BlockCopy(raw, at, b, 0, n);
            return b;
        }

        byte[] Aad { get { byte[] b = Slice(0, Main); Array.Clear(b, 8, 4); return b; } }      // “第几次改动”会变，不算在内

        static byte[] Sum(byte[] b)
        {
            using (SHA256 h = SHA256.Create()) return h.ComputeHash(b, 0, SumAt);
        }

        // 主文件坏了就用备份。两份都不能用返回 null。
        public static KeyFile Load(string dir)
        {
            foreach (string name in new[] { "\\k", "\\k2" })
            {
                byte[] b = Fs.ReadAll(dir + name);
                if (b == null || b.Length != Size || Encoding.ASCII.GetString(b, 0, 4) != "HBX1") continue;
                byte[] sum = Sum(b);
                bool ok = true;
                for (int i = 0; i < 8; i++) ok &= sum[i] == b[SumAt + i];
                if (!ok) continue;
                KeyFile k = new KeyFile();
                k.raw = b;
                return k;
            }
            return null;
        }

        // 先写备份，再写主文件：读取时以主文件为准，所以主文件换上的那一刻，新密码才算生效。
        public void Save(string dir)
        {
            Fs.WriteDurable(dir + "\\k2", raw);
            Fs.WriteDurable(dir + "\\k", raw);
        }

        // 密码是空的，就是没有设置密码：密钥直接由盐算出来，谁都能算，所以打开时什么都不用输入，也不用等。
        // 这时加密只能让别的软件看不到，挡不住打开隐匣的人。
        public static byte[] Stretch(string password, byte[] salt, int cost, int r, int p)
        {
            if (password.Length == 0) return Seal.SubKey(salt, "open");
            byte[] pw = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC));
            try { return Scrypt.Derive(pw, salt, cost, r, p, 32); }
            finally { Array.Clear(pw, 0, pw.Length); }
        }

        // 密码正确返回主密钥，否则返回 null。cache 避免对同一份盐重复计算。
        public byte[] Open(string password, Dictionary<string, byte[]> cache, out bool extra)
        {
            byte[] kek = Kek(password, cache), master = Seal.Unwrap(kek, Slice(Main, Wrapped), Aad);
            extra = master == null;
            return master ?? Seal.Unwrap(kek, Slice(Extra, Wrapped), Aad);
        }

        public byte[] Kek(string password, Dictionary<string, byte[]> cache)
        {
            string id = BitConverter.ToString(raw, 4, 4) + BitConverter.ToString(raw, 20, 32);
            byte[] kek;
            if (!cache.TryGetValue(id, out kek)) cache[id] = kek = Stretch(password, Salt, raw[4], raw[5], raw[6]);
            return kek;
        }

        // 已经输错了 wrong 次，能不能放进来。
        public byte[] OpenFree(int wrong)
        {
            byte[] b = Seal.Unwrap(Seal.SubKey(Salt, "free"), Slice(Free, HintAt - Free), Aad);
            if (b == null || b[0] > wrong) return null;
            byte[] master = new byte[32];
            Buffer.BlockCopy(b, 1, master, 0, 32);
            return master;
        }

        // 现在的设置：输错几次就放进来，0 表示不放。
        public int Tries
        {
            get
            {
                byte[] b = Seal.Unwrap(Seal.SubKey(Salt, "free"), Slice(Free, HintAt - Free), Aad);
                return b == null ? 0 : b[0];
            }
        }
    }

    // 保险箱放在哪里。
    internal static class Places
    {
        public const string RootName = ".hbx";
        public const int Most = 32;             // 一个分区上最多几个保险箱
        public static string ProfileBase = FindBase();
        public static Func<List<string>> Drives = LocalDrives;

        // 有人会用目录联接把 AppData 挪到别的盘，所以取真实位置。
        static string FindBase()
        {
            string p = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            try { return Fs.FinalPath(p); }
            catch (HbException) { return p; }
        }

        static List<string> LocalDrives()
        {
            List<string> r = new List<string>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
                if (Usable(d.Name) && d.IsReady) r.Add(d.Name.ToUpperInvariant());
            return r;
        }

        // 硬盘、移动硬盘、U 盘、内存盘可以；网络盘和光驱不行。
        public static bool Usable(string root)
        {
            uint t = Native.GetDriveTypeW(root);
            return t == 2 || t == 3 || t == 6;
        }

        public static bool OnProfileDrive(string volumeRoot)
        {
            return string.Equals(Volume.RootOf(ProfileBase), volumeRoot, StringComparison.OrdinalIgnoreCase);
        }

        public static string RootFor(string volumeRoot)
        {
            return OnProfileDrive(volumeRoot) ? ProfileBase + "\\" + RootName : volumeRoot + RootName;
        }

        public static void Prepare(string root, bool profile)
        {
            if (Fs.IsDir(root)) return;
            Fs.EnsureDir(root);
            Fs.SetAttr(root, Native.ATTR_HIDDEN | Native.ATTR_SYSTEM);
            DenyListing(root, profile);
        }

        // 去掉“列出文件夹内容”的权限：资源管理器、WinRAR 进来都是拒绝访问，也防止被顺手删掉。
        // 我们自己按固定路径存取，用不到这个权限。真正的保护是加密，这一步做不成也不影响安全。
        public static void DenyListing(string root, bool profile)
        {
            if (Fault.KeepListing) return;
            string who = Who(profile);
            try
            {
                // 目录自身：除“列目录”(0x1) 和“删除”之外都允许，包括以后改回权限(0x40000)；里面的东西：完全控制。
                Fs.SetAcl(root, "D:P(A;OICI;FA;;;SY)(A;;0x1601be;;;" + who + ")(A;OICIIO;FA;;;" + who + ")");
                TryAccess(root);
            }
            catch (HbException) { AllowListing(root, profile); }     // 有任何不顺利就恢复成普通权限
        }

        // 恢复成普通权限。删除整个保险箱之前也要用到。
        public static void AllowListing(string root, bool profile)
        {
            try { Fs.SetAcl(root, "D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;" + Who(profile) + ")"); }
            catch (HbException) { }
        }

        // 用户目录里的只给当前用户；其他盘上的给所有登录用户，这样重装系统后用密码仍能打开。
        static string Who(bool profile) { return profile ? WindowsIdentity.GetCurrent().User.Value : "AU"; }

        // 换了权限之后，把以后会用到的操作都试一遍。
        static void TryAccess(string root)
        {
            string d = root + "\\~try", f = d + "\\1", g = d + "\\2";
            Fs.CreateDir(d);
            Fs.WriteDurable(f, new byte[] { 1, 2, 3 });
            Fs.Move(f, g);
            byte[] b = Fs.ReadAll(g);
            int n = Fs.List(d).Count;
            Fs.Delete(g);
            Fs.RemoveDir(d);
            if (b == null || b.Length != 3 || n != 1 || Fs.Exists(root + "\\~no")) throw new HbException("probe");
        }
    }

    // 一个分区上的一个保险箱。
    internal sealed class Store : IDisposable
    {
        public readonly Volume Volume;
        public readonly string Dir;
        public readonly List<Item> Items = new List<Item>();
        public KeyFile Key;
        internal readonly byte[] Master;

        // 伪装空间：真实空间记着它的主密钥（没有设置是 null）和已经提醒到哪一次；它自己记着什么时候被打开过。
        public byte[] Decoy;
        public long Told;
        public bool IsDecoy;
        public List<Visit> Visits = new List<Visit>();

        readonly byte[] indexKey, manifestKey;
        static readonly byte[] indexAad = Encoding.ASCII.GetBytes("x1");
        long seq;
        FileStream gate;

        public Store(Volume volume, string dir, KeyFile key, byte[] master)
        {
            Volume = volume; Dir = dir; Key = key; Master = master;
            indexKey = Seal.SubKey(master, "index");
            manifestKey = Seal.SubKey(master, "manifest");
        }

        // ---------- 建立与加载 ----------

        public static Store Create(Volume volume, KeyFile key, byte[] master, bool isDecoy, byte[] decoy)
        {
            return CreateIn(Places.RootFor(volume.Root), volume, key, master, isDecoy, decoy);
        }

        public static Store CreateIn(string root, Volume volume, KeyFile key, byte[] master, bool isDecoy, byte[] decoy)
        {
            Places.Prepare(root, Places.OnProfileDrive(volume.Root));
            string dir;
            for (int i = 0; ; i++)
            {
                if (i == Places.Most) throw new HbException("这个磁盘上的保险箱太多了。");
                // 直接建，不先问“在不在”：根目录不许列，有的环境下查询不存在的名字会报拒绝访问。
                dir = root + "\\" + i;
                try { Fs.CreateDir(dir); break; }
                catch (FsException e) { if (e.Code != Native.ERROR_ALREADY_EXISTS) throw; }
                if (!Fs.Exists(dir + "\\k") && !Fs.Exists(dir + "\\k2")) break;     // 上次建到一半
            }
            Store s = new Store(volume, dir, key, master);
            s.IsDecoy = isDecoy;
            s.Decoy = decoy;
            try
            {
                s.TakeGate();
                s.SaveIndex();
                key.Save(dir);      // 最后写：有了它才算一个保险箱
                return s;
            }
            catch { s.Dispose(); throw; }
        }

        void TakeGate()
        {
            try { gate = Fs.CreateNew(Dir + "\\lock", true); }
            catch (FsException e)
            {
                if (e.Busy) throw new HbException("隐匣已经在另一个窗口（或另一个 Windows 账户）里打开了，请先关闭那一个。");
                throw;
            }
        }

        public void Load()
        {
            TakeGate();
            bool any = false, loaded = false;
            foreach (string name in new[] { "\\x", "\\x2" })
            {
                byte[] b = Fs.ReadAll(Dir + name);
                if (b == null) continue;
                any = true;
                byte[] plain = Seal.Unwrap(indexKey, b, indexAad);
                if (plain == null) continue;
                if (loaded && BitConverter.ToInt64(plain, 1) <= seq) continue;
                ReadIndex(plain);
                loaded = true;
            }
            if (!loaded) Rebuild(any);
        }

        // 两份索引都坏了：根据每个项目自己的清单重建。
        void Rebuild(bool damaged)
        {
            foreach (FindEntry d in Fs.List(Dir))
            {
                if (!d.IsDir || d.IsLink || d.Name.Length != 16) continue;
                int best = 0;
                foreach (FindEntry f in Fs.List(Dir + "\\" + d.Name))
                {
                    int g;
                    if (f.Name[0] == 'm' && int.TryParse(f.Name.Substring(1).TrimEnd('b'), out g) && g > best) best = g;
                }
                Item it = new Item();
                it.Store = this; it.Id = d.Name; it.State = ItemState.Hidden;
                Manifest m = null;
                for (int g = best; g > 0 && m == null; g--) { m = TryManifest(it, g); it.Gen = g; }
                if (m == null) continue;
                it.Mode = m.Mode; it.RelPath = m.RelPath; it.HiddenAt = m.HiddenAt;
                Describe(it, m);
                if (Fs.Exists(Staging(it))) Fs.Move(Staging(it), ItemDir(it) + "\\s-" + Rand.Hex(4));
                Items.Add(it);
            }
            if (damaged || Items.Count > 0) SaveIndex();
        }

        public static void Describe(Item it, Manifest m)
        {
            it.IsDir = m.Entries[0].Kind == EntryKind.Dir;
            it.Files = 0; it.Bytes = 0;
            foreach (Entry e in m.Entries) if (e.Kind == EntryKind.File) { it.Files++; it.Bytes += e.Size; }
        }

        public void Dispose()
        {
            if (gate != null) { gate.Dispose(); gate = null; }
            foreach (byte[] k in new[] { Master, indexKey, manifestKey, Decoy ?? new byte[0] }) Array.Clear(k, 0, k.Length);
        }

        // ---------- 索引 ----------

        void ReadIndex(byte[] b)
        {
            In r = new In(b);
            if (r.ReadByte() != 1) throw new HbException("这个保险箱是用更新版本的隐匣创建的，请使用新版本打开。");
            seq = r.ReadInt64();
            Items.Clear();
            for (int i = r.ReadInt32(); i > 0; i--)
            {
                Item it = new Item();
                it.Store = this;
                it.Id = r.Str(); it.IsDir = r.ReadBoolean(); it.Mode = (HideMode)r.ReadByte(); it.State = (ItemState)r.ReadByte();
                it.RelPath = r.Str(); it.Bytes = r.ReadInt64(); it.Files = r.ReadInt32(); it.HiddenAt = r.ReadInt64();
                it.Gen = r.ReadInt32(); it.OutName = r.Str();
                Items.Add(it);
            }
            Decoy = r.Blob(); Told = r.ReadInt64(); IsDecoy = r.ReadBoolean();
            Visits.Clear();
            for (int i = r.ReadInt32(); i > 0; i--) { Visit v = new Visit(); v.Time = r.ReadInt64(); v.Alarm = r.ReadBoolean(); Visits.Add(v); }
        }

        public void SaveIndex()
        {
            Out o = new Out();
            o.Write((byte)1);
            o.Write(seq + 1);
            o.Write(Items.Count);
            foreach (Item it in Items)
            {
                o.Str(it.Id); o.Write(it.IsDir); o.Write((byte)it.Mode); o.Write((byte)it.State);
                o.Str(it.RelPath); o.Write(it.Bytes); o.Write(it.Files); o.Write(it.HiddenAt);
                o.Write(it.Gen); o.Str(it.OutName);
            }
            o.Blob(Decoy); o.Write(Told); o.Write(IsDecoy);
            o.Write(Visits.Count);
            foreach (Visit v in Visits) { o.Write(v.Time); o.Write(v.Alarm); }
            byte[] b = Seal.Wrap(indexKey, o.Done(), indexAad);
            seq++;      // 即使下面失败也要前进：失败的那次可能已经写进去一份了
            Fs.WriteDurable(Dir + "\\x", b);
            Fs.WriteDurable(Dir + "\\x2", b);
        }

        public void SetState(Item it, ItemState state)
        {
            ItemState old = it.State;
            string name = it.OutName;
            it.State = state;
            if (state == ItemState.Hidden || state == ItemState.Open) it.OutName = null;    // 临时名字用不着了
            try { SaveIndex(); }
            catch { it.State = old; it.OutName = name; throw; }
        }

        // ---------- 项目目录 ----------

        public string ItemDir(Item it) { return Dir + "\\" + it.Id; }
        public string Staging(Item it) { return ItemDir(it) + "\\s"; }
        public string Heads(Item it, int gen) { return ItemDir(it) + "\\h" + gen; }
        public string SealedBlob(Item it, int n) { return ItemDir(it) + "\\e" + n; }

        public string BlobOf(Item it, Entry e)
        {
            return ItemDir(it) + (e.Kind == EntryKind.Link ? "\\l" : e.Raw ? "\\r" : "\\e") + e.Blob;
        }

        static byte[] Aad(string kind, Item it, int gen) { return Encoding.ASCII.GetBytes(kind + it.Id + gen); }

        public void SaveManifest(Item it, Manifest m)
        {
            byte[] b = Seal.Wrap(manifestKey, m.ToBytes(), Aad("m", it, m.Gen));
            Fs.WriteDurable(ItemDir(it) + "\\m" + m.Gen, b);
            Fs.WriteDurable(ItemDir(it) + "\\m" + m.Gen + "b", b);
        }

        Manifest TryManifest(Item it, int gen)
        {
            foreach (string suffix in new[] { "", "b" })
            {
                byte[] b = Fs.ReadAll(ItemDir(it) + "\\m" + gen + suffix);
                byte[] plain = b == null ? null : Seal.Unwrap(manifestKey, b, Aad("m", it, gen));
                if (plain != null) return Manifest.FromBytes(plain);
            }
            return null;
        }

        public Manifest LoadManifest(Item it, int gen)
        {
            Manifest m = TryManifest(it, gen);
            if (m == null) throw new HbException("“" + it.Name + "”的文件清单损坏或丢失，无法读取。");
            return m;
        }

        // 清理项目目录里不再需要的加密副本。keep 为 null 表示全部不要。
        // 只会删我们自己生成的加密文件（e、m、h 和临时文件），绝不碰原件（s、r、l）。
        public void Sweep(Item it, Manifest keep)
        {
            HashSet<string> live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (keep != null)
            {
                live.Add("m" + keep.Gen); live.Add("m" + keep.Gen + "b"); live.Add("h" + keep.Gen);
                foreach (Entry e in keep.Entries)
                {
                    if (e.Sealed) live.Add("e" + e.Blob);
                    foreach (StreamEntry s in e.Streams) live.Add("e" + s.Blob);
                }
            }
            foreach (FindEntry f in Fs.List(ItemDir(it)))
            {
                if (f.IsDir || f.IsLink || live.Contains(f.Name)) continue;
                char c = f.Name[0];
                if (c != 'e' && c != 'm' && c != 'h' && !f.Name.EndsWith(".t", StringComparison.Ordinal)) continue;
                string p = ItemDir(it) + "\\" + f.Name;
                Fs.Retry(delegate { Fs.Delete(p); });
            }
        }

        // 删掉整个保险箱（里面没有项目时才可以），不留痕迹。
        public void Destroy()
        {
            if (Items.Count > 0) throw new HbException("还有隐藏的项目，请先全部取消隐藏。");
            if (gate != null) { gate.Dispose(); gate = null; }
            // 密码信息最后删：中途断电的话，它仍然是一个空的保险箱，可以再来一次
            foreach (FindEntry f in Fs.List(Dir)) if (f.Name != "k" && f.Name != "k2") Fs.Purge(Dir + "\\" + f.Name, true, null);
            Fs.Purge(Dir, true, null);
            string root = Fs.Parent(Dir);
            bool profile = Places.OnProfileDrive(Volume.Root);
            Places.AllowListing(root, profile);
            try
            {
                foreach (FindEntry f in Fs.List(root)) if (Leftover(root + "\\" + f.Name, f)) Fs.Purge(root + "\\" + f.Name, true, null);
                if (Fs.List(root).Count == 0) Fs.RemoveDir(root);
                else Places.DenyListing(root, profile);     // 还有别的保险箱
            }
            catch (FsException) { }     // 重装过系统的话可能没有权限改它，留下一个空文件夹也无妨
        }

        // 建立或移除到一半留下的：没有能用的密码信息，也没有任何项目。
        static bool Leftover(string dir, FindEntry f)
        {
            return f.IsDir && !f.IsLink && KeyFile.Load(dir) == null && !Fs.List(dir).Any(x => x.IsDir);
        }

        // 连同保险箱里的内容一起删掉，不放回原位置。
        public void Erase(Item it, Op op)
        {
            if (Fs.Exists(ItemDir(it))) Fs.Purge(ItemDir(it), true, op);
            Drop(it);
        }

        // 从列表中去掉一个项目。如果保险箱里还有它的原件，拒绝执行。
        public void Drop(Item it)
        {
            if (Fs.Exists(ItemDir(it)))
            {
                foreach (FindEntry f in Fs.List(ItemDir(it)))
                    if (f.IsDir || f.IsLink || f.Name[0] == 's' || f.Name[0] == 'r' || f.Name[0] == 'l')
                        throw new HbException("“" + it.Name + "”还有内容留在保险箱里没有放回原处，已停止清理。");
                Sweep(it, null);
                Fs.Retry(delegate { Fs.RemoveDir(ItemDir(it)); });
            }
            int at = Items.IndexOf(it);
            Items.Remove(it);
            try { SaveIndex(); }
            catch { Items.Insert(at, it); throw; }
        }
    }
}
