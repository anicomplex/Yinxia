// 文件系统操作。所有会改动磁盘的动作都集中在这里，方便检查，也方便做断电测试。
//
// 两条不能破的规矩：
//   1. 符号链接、目录联接（junction）只当成一个整体搬动或删除，绝不走进去——里面是别处的真实文件。
//   2. 文件有多个硬链接时只删掉这一个名字，绝不覆写内容——内容是和别处共用的。
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace HideBox
{
    // 可以直接显示给用户看的错误。
    internal class HbException : Exception
    {
        public HbException(string message) : base(message) { }
        public HbException(string message, Exception inner) : base(message, inner) { }
    }

    internal sealed class FsException : HbException
    {
        public readonly int Code;
        public readonly string Target;

        public FsException(int code, string target) : base("“" + Fs.Plain(target) + "”" + Reason(code))
        {
            Code = code;
            Target = Fs.Plain(target);
        }

        // 被别的程序占用时，Windows 可能报“共享冲突”，也可能报“拒绝访问”。
        public bool Busy
        {
            get
            {
                return Code == Native.ERROR_ACCESS_DENIED || Code == Native.ERROR_SHARING_VIOLATION
                    || Code == Native.ERROR_LOCK_VIOLATION || Code == Native.ERROR_DIR_NOT_EMPTY;
            }
        }

        public bool DiskFull { get { return Code == Native.ERROR_DISK_FULL || Code == Native.ERROR_HANDLE_DISK_FULL; } }

        static string Reason(int code)
        {
            switch (code)
            {
                case Native.ERROR_FILE_NOT_FOUND:
                case Native.ERROR_PATH_NOT_FOUND: return "找不到。";
                case Native.ERROR_ACCESS_DENIED: return "没有访问权限，或者正被其他程序使用。";
                case Native.ERROR_SHARING_VIOLATION:
                case Native.ERROR_LOCK_VIOLATION: return "正被其他程序使用。";
                case Native.ERROR_DISK_FULL:
                case Native.ERROR_HANDLE_DISK_FULL: return "所在磁盘的空间不足。";
                case 80:
                case 183: return "已经存在。";
                case 19: return "所在磁盘处于写保护状态。";
                case 21: return "所在磁盘没有准备好。";
                case 23:
                case 1117: return "读写出错，磁盘可能有坏道。";
                case 225:
                case 226: return "被杀毒软件拦截了。";
                default: return "操作失败：" + new Win32Exception(code).Message;
            }
        }
    }

    internal struct FindEntry
    {
        public string Name;
        public uint Attr, Tag;
        public long Size;

        public bool IsDir { get { return (Attr & Native.ATTR_DIRECTORY) != 0; } }

        // 标记位 0x20000000 表示“这个名字指向别的地方”：符号链接、目录联接都属于这一类。
        public bool IsLink { get { return (Attr & Native.ATTR_REPARSE) != 0 && (Tag & 0x20000000) != 0; } }

        // 只在云端、本地没有内容的网盘文件。
        public bool CloudOnly
        {
            get
            {
                return (Attr & (Native.ATTR_RECALL_ON_DATA | Native.ATTR_RECALL_ON_OPEN)) != 0
                    || ((Attr & Native.ATTR_OFFLINE) != 0 && (Attr & Native.ATTR_REPARSE) != 0);
            }
        }
    }

    // 一个文件或文件夹的基本信息。
    internal struct Stamp
    {
        public long Size, MTime, CTime, ATime;
        public uint Attr, Links;
    }

    internal static class Fs
    {
        // ---------- 路径 ----------

        // 加上 \\?\ 前缀，绕过 260 个字符的长度限制，也能处理以点或空格结尾的怪名字。
        public static string Lp(string p)
        {
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p;
            if (p.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + p.Substring(2);
            return @"\\?\" + p;
        }

        public static string Plain(string p)
        {
            if (p.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + p.Substring(8);
            return p.StartsWith(@"\\?\", StringComparison.Ordinal) ? p.Substring(4) : p;
        }

        public static string Join(string dir, string rel)
        {
            if (rel.Length == 0) return dir;
            return dir.EndsWith("\\", StringComparison.Ordinal) ? dir + rel : dir + "\\" + rel;
        }

        public static string Parent(string p)
        {
            int i = p.LastIndexOf('\\');
            if (i < 0) return p;
            return i == 2 && p[1] == ':' ? p.Substring(0, 3) : p.Substring(0, i);   // "D:\x" 的上级是 "D:\"
        }

        public static string NameOf(string p)
        {
            return p.Substring(p.LastIndexOf('\\') + 1);
        }

        // inner 是不是 outer 本身，或者在 outer 里面。
        public static bool Within(string inner, string outer)
        {
            string o = outer.TrimEnd('\\'), i = inner.TrimEnd('\\');
            return i.Equals(o, StringComparison.OrdinalIgnoreCase)
                || i.StartsWith(o + "\\", StringComparison.OrdinalIgnoreCase);
        }

        static void Fail(string path)
        {
            throw new FsException(Marshal.GetLastWin32Error(), path);
        }

        // ---------- 查询 ----------

        // 不存在返回 INVALID_ATTRIBUTES。只有系统明确说“找不到”才算不存在；
        // 没权限、磁盘出错等情况一律报错——断电恢复要靠这个判断，猜错会丢文件。
        static uint Attr(string p)
        {
            uint a = Native.GetFileAttributesW(Lp(p));
            if (a != Native.INVALID_ATTRIBUTES) return a;
            int e = Marshal.GetLastWin32Error();
            if (e == Native.ERROR_FILE_NOT_FOUND || e == Native.ERROR_PATH_NOT_FOUND) return a;
            if (e == Native.ERROR_SHARING_VIOLATION) return Native.ATTR_NORMAL;
            throw new FsException(e, p);
        }

        public static bool Exists(string p) { return Attr(p) != Native.INVALID_ATTRIBUTES; }

        public static bool IsDir(string p)
        {
            uint a = Attr(p);
            return a != Native.INVALID_ATTRIBUTES && (a & Native.ATTR_DIRECTORY) != 0;
        }

        static readonly IntPtr invalid = new IntPtr(-1);

        static FindEntry Convert(ref Native.FindData d, string full)
        {
            FindEntry e = new FindEntry();
            e.Name = d.Name;
            e.Attr = d.Attributes;
            e.Tag = (d.Attributes & Native.ATTR_REPARSE) != 0 ? d.ReparseTag : 0;
            e.Size = ((long)d.SizeHigh << 32) | d.SizeLow;
            if (Fault.FakeLink != null && Fault.FakeLink(full)) { e.Attr |= Native.ATTR_REPARSE; e.Tag = 0xA0000003; }
            return e;
        }

        public static FindEntry Probe(string p)
        {
            Native.FindData d;
            IntPtr h = Native.FindFirstFileExW(Lp(p), 1, out d, 0, IntPtr.Zero, 0);
            if (h == invalid) Fail(p);
            Native.FindClose(h);
            return Convert(ref d, p);
        }

        public static List<FindEntry> List(string dir)
        {
            List<FindEntry> list = new List<FindEntry>();
            Native.FindData d;
            IntPtr h = Native.FindFirstFileExW(Join(Lp(dir), "*"), 1, out d, 0, IntPtr.Zero, 2);
            if (h == invalid)
            {
                if (Marshal.GetLastWin32Error() == Native.ERROR_FILE_NOT_FOUND) return list;
                Fail(dir);
            }
            try
            {
                do
                {
                    if (d.Name != "." && d.Name != "..") list.Add(Convert(ref d, Join(dir, d.Name)));
                } while (Native.FindNextFileW(h, out d));
                if (Marshal.GetLastWin32Error() != Native.ERROR_NO_MORE_FILES) Fail(dir);
            }
            finally { Native.FindClose(h); }
            return list;
        }

        public static Stamp StampOf(string p)
        {
            using (SafeFileHandle h = Native.CreateFileW(Lp(p), Native.FILE_READ_ATTRIBUTES, Native.SHARE_ALL, IntPtr.Zero,
                Native.OPEN_EXISTING, Native.FLAG_BACKUP_SEMANTICS | Native.FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
            {
                if (h.IsInvalid) Fail(p);
                Native.HandleInfo i;
                Native.BasicInfo b;
                if (!Native.GetFileInformationByHandle(h, out i)) Fail(p);
                if (!Native.GetFileInformationByHandleEx(h, 0, out b, Marshal.SizeOf(typeof(Native.BasicInfo)))) Fail(p);
                Stamp s = new Stamp();
                s.Size = ((long)i.SizeHigh << 32) | i.SizeLow;
                s.Links = i.Links;
                s.Attr = i.Attributes;
                s.CTime = b.Creation; s.ATime = b.Access; s.MTime = b.Write;
                return s;
            }
        }

        // 把用户给的路径换成磁盘上的真实路径（消除相对路径、短文件名、subst 盘符、中途的目录联接）。
        public static string FinalPath(string p)
        {
            using (SafeFileHandle h = Native.CreateFileW(Lp(Path.GetFullPath(p)), 0, Native.SHARE_ALL, IntPtr.Zero,
                Native.OPEN_EXISTING, Native.FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
            {
                if (h.IsInvalid) Fail(p);
                StringBuilder sb = new StringBuilder(1024);
                uint n = Native.GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
                if (n >= sb.Capacity)
                {
                    sb = new StringBuilder((int)n + 1);
                    n = Native.GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
                }
                if (n == 0) Fail(p);
                return Plain(sb.ToString());
            }
        }

        // 文件的附加数据流（例如浏览器下载标记）。磁盘格式不支持时返回空列表；读不出来返回 null。
        public static List<KeyValuePair<string, long>> Streams(string p)
        {
            if (Fault.Streams != null) return Fault.Streams(p);
            List<KeyValuePair<string, long>> list = new List<KeyValuePair<string, long>>();
            Native.StreamData d;
            IntPtr h = Native.FindFirstStreamW(Lp(p), 0, out d, 0);
            if (h == invalid)
            {
                int e = Marshal.GetLastWin32Error();
                return e == Native.ERROR_HANDLE_EOF || e == Native.ERROR_INVALID_PARAMETER || e == 50 || e == 120 ? list : null;
            }
            try
            {
                do
                {
                    if (d.Name != "::$DATA" && d.Name.EndsWith(":$DATA", StringComparison.Ordinal))
                        list.Add(new KeyValuePair<string, long>(d.Name, d.Size));
                } while (Native.FindNextStreamW(h, out d));
            }
            finally { Native.FindClose(h); }
            return list;
        }

        // ---------- 改动 ----------

        public static void SetAttr(string p, uint attr)
        {
            Fault.At("attr");
            if (!Native.SetFileAttributesW(Lp(p), attr == 0 ? Native.ATTR_NORMAL : attr)) Fail(p);
        }

        public static void ClearReadOnly(string p)
        {
            uint a = Attr(p);
            if (a != Native.INVALID_ATTRIBUTES && (a & Native.ATTR_READONLY) != 0)
                SetAttr(p, a & (Native.ATTR_HIDDEN | Native.ATTR_SYSTEM | Native.ATTR_ARCHIVE | Native.ATTR_NOT_INDEXED));
        }

        public static void CreateDir(string p)
        {
            Fault.At("mkdir");
            if (!Native.CreateDirectoryW(Lp(p), IntPtr.Zero)) Fail(p);
        }

        public static void EnsureDir(string p)
        {
            if (IsDir(p)) return;
            string up = Parent(p);
            if (up.Length < p.Length && up.Length > 3) EnsureDir(up);
            CreateDir(p);
        }

        // 改名/搬动，只在同一个磁盘内，目标已存在就失败，绝不覆盖。
        public static void Move(string from, string to)
        {
            Fault.At("move");
            if (Fault.RefuseMove != null && Fault.RefuseMove(from)) throw new FsException(Native.ERROR_ACCESS_DENIED, from);
            uint a = Attr(from);
            if (!Native.MoveFileExW(Lp(from), Lp(to), 0)) Fail(from);
            // NTFS 会给每个改过名的文件加上“存档”属性。原来没有的，去掉它，还原后才和原来一样。
            if ((a & (Native.ATTR_ARCHIVE | Native.ATTR_DIRECTORY)) == 0 && (Attr(to) & (Native.ATTR_ARCHIVE | Native.ATTR_DIRECTORY)) == Native.ATTR_ARCHIVE)
                try { SetAttr(to, a & keepAttrs); } catch (FsException) { }
        }

        // 杀毒软件、索引服务会短暂占用文件，稍等再试通常就好了。
        public static void MoveRetry(string from, string to) { MoveRetry(from, to, 8); }

        public static void MoveRetry(string from, string to, int tries)
        {
            Retry(delegate { Move(from, to); }, tries);
        }

        public static int RetryDelay = 150;

        public static void Retry(Action a) { Retry(a, 8); }

        public static void Retry(Action a, int tries)
        {
            for (int i = 1; ; i++)
            {
                try { a(); return; }
                catch (FsException e)
                {
                    if (!e.Busy || i >= tries) throw;
                }
                Thread.Sleep(RetryDelay);
            }
        }

        public static void Delete(string p)
        {
            Fault.At("delete");
            ClearReadOnly(p);
            if (!Native.DeleteFileW(Lp(p)) && Marshal.GetLastWin32Error() != Native.ERROR_FILE_NOT_FOUND) Fail(p);
        }

        public static void RemoveDir(string p)
        {
            Fault.At("rmdir");
            uint a = Attr(p);
            if (a != Native.INVALID_ATTRIBUTES && (a & Native.ATTR_READONLY) != 0) SetAttr(p, Native.ATTR_NORMAL);
            if (!Native.RemoveDirectoryW(Lp(p))) Fail(p);
        }

        static FileStream Wrap(SafeFileHandle h, string p, FileAccess access)
        {
            if (h.IsInvalid) { int e = Marshal.GetLastWin32Error(); h.Dispose(); throw new FsException(e, p); }
            return new OwnedStream(h, access);
        }

        // 关闭时一定同时关掉句柄。.NET Framework 本来就这样做，Mono 不会，写明白两边就一致了。
        sealed class OwnedStream : FileStream
        {
            readonly SafeFileHandle handle;
            public OwnedStream(SafeFileHandle h, FileAccess access) : base(h, access, 4096, false) { handle = h; }
            protected override void Dispose(bool disposing)
            {
                try { base.Dispose(disposing); }
                finally { if (disposing && handle != null) handle.Dispose(); }
            }
        }

        // 允许别人同时读，不允许别人写：保证读到的内容前后一致。
        public static FileStream OpenRead(string p)
        {
            return Wrap(Native.CreateFileW(Lp(p), Native.GENERIC_READ, Native.SHARE_READ, IntPtr.Zero,
                Native.OPEN_EXISTING, Native.FLAG_SEQUENTIAL_SCAN, IntPtr.Zero), p, FileAccess.Read);
        }

        public static FileStream OpenWrite(string p)
        {
            Fault.At("open-write");
            return Wrap(Native.CreateFileW(Lp(p), Native.GENERIC_READ | Native.GENERIC_WRITE, Native.SHARE_NONE, IntPtr.Zero,
                Native.OPEN_EXISTING, 0, IntPtr.Zero), p, FileAccess.ReadWrite);
        }

        public static FileStream CreateNew(string p, bool replace)
        {
            Fault.At("create");
            return Wrap(Native.CreateFileW(Lp(p), Native.GENERIC_READ | Native.GENERIC_WRITE, Native.SHARE_NONE, IntPtr.Zero,
                replace ? Native.CREATE_ALWAYS : Native.CREATE_NEW, Native.FLAG_SEQUENTIAL_SCAN, IntPtr.Zero), p, FileAccess.ReadWrite);
        }

        // .NET 的读写异常带的是系统错误码，换成我们自己的说法。
        public static Exception Translate(IOException e, string p)
        {
            uint hr = unchecked((uint)Marshal.GetHRForException(e));
            return (hr & 0xFFFF0000) == 0x80070000 ? new FsException((int)(hr & 0xFFFF), p) : (Exception)e;
        }

        // 真正写到磁盘上，而不是停留在系统缓存里。
        public static void Flush(FileStream f, string p)
        {
            Fault.At("flush");
            f.Flush();
            if (!Native.FlushFileBuffers(f.SafeFileHandle)) Fail(p);
        }

        // 整体替换一个小文件：先写临时文件并落盘，再一步换上去。任何时刻断电，看到的要么是旧的，要么是新的。
        public static void WriteDurable(string p, byte[] data)
        {
            string tmp = p + ".t";
            try
            {
                using (FileStream f = CreateNew(tmp, true))
                {
                    f.Write(data, 0, data.Length);
                    Flush(f, tmp);
                }
            }
            catch (IOException e) { throw Translate(e, p); }
            Fault.At("replace");
            if (!Native.MoveFileExW(Lp(tmp), Lp(p), Native.MOVE_REPLACE_EXISTING | Native.MOVE_WRITE_THROUGH)) Fail(p);
        }

        // 文件不存在返回 null。
        public static byte[] ReadAll(string p)
        {
            if (!Exists(p)) return null;
            using (FileStream f = OpenRead(p))
            {
                byte[] b = new byte[f.Length];
                if (ReadFull(f, b, b.Length) != b.Length) return null;
                return b;
            }
        }

        public static int ReadFull(Stream s, byte[] buf, int count)
        {
            int at = 0;
            while (at < count)
            {
                int n = s.Read(buf, at, count - at);
                if (n <= 0) break;
                at += n;
            }
            return at;
        }

        const uint keepAttrs = Native.ATTR_READONLY | Native.ATTR_HIDDEN | Native.ATTR_SYSTEM | Native.ATTR_ARCHIVE | Native.ATTR_NOT_INDEXED;

        public static void SetBasic(SafeFileHandle h, string p, long ctime, long atime, long mtime, uint attr)
        {
            Fault.At("times");
            Native.BasicInfo b = new Native.BasicInfo();
            b.Creation = ctime; b.Access = atime; b.Write = mtime;
            b.Attributes = attr & keepAttrs;
            if (b.Attributes == 0) b.Attributes = Native.ATTR_NORMAL;
            if (!Native.SetFileInformationByHandle(h, 0, ref b, Marshal.SizeOf(typeof(Native.BasicInfo)))) Fail(p);
        }

        public static void SetBasic(string p, long ctime, long atime, long mtime, uint attr)
        {
            using (SafeFileHandle h = Native.CreateFileW(Lp(p), Native.FILE_READ_ATTRIBUTES | Native.FILE_WRITE_ATTRIBUTES, Native.SHARE_ALL,
                IntPtr.Zero, Native.OPEN_EXISTING, Native.FLAG_BACKUP_SEMANTICS | Native.FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
            {
                if (h.IsInvalid) Fail(p);
                SetBasic(h, p, ctime, atime, mtime, attr);
            }
        }

        // ---------- 搬动整棵目录 ----------

        // 正常情况下一次改名就完成，瞬间且不可分割。
        // 如果有程序正停在里面的某个子目录（NTFS 会因此拒绝给上级改名），就改为逐个搬。
        public static void MoveTree(string src, string dst)
        {
            if (!Exists(dst) || !IsDir(src))
            {
                try { MoveRetry(src, dst); return; }
                catch (FsException e)
                {
                    if (!e.Busy || !IsDir(src) || Probe(src).IsLink) throw;
                }
            }
            Merge(src, dst);
        }

        static void Merge(string src, string dst)
        {
            Stamp meta = StampOf(src);
            bool made = false;
            if (!Exists(dst)) { CreateDir(dst); CopyAcl(src, dst); made = true; }
            foreach (FindEntry f in List(src))
            {
                string a = Join(src, f.Name), b = Join(dst, f.Name);
                if (f.IsDir && !f.IsLink)
                {
                    if (!Exists(b))
                    {
                        try { Move(a, b); continue; }
                        catch (FsException e) { if (!e.Busy) throw; }
                    }
                    Merge(a, b);
                }
                else
                {
                    MoveRetry(a, Exists(b) ? FreeName(b) : b);
                }
            }
            Retry(delegate { RemoveDir(src); });
            if (made) SetBasic(dst, meta.CTime, meta.ATime, meta.MTime, meta.Attr);
        }

        // 原样复制文件夹的权限。FAT/exFAT 没有权限信息，读不到就沿用上级目录的，不算错误。
        static void CopyAcl(string src, string dst)
        {
            int size;
            Native.GetFileSecurityW(Lp(src), Native.DACL, null, 0, out size);
            if (size <= 0) return;
            byte[] sd = new byte[size];
            if (!Native.GetFileSecurityW(Lp(src), Native.DACL, sd, size, out size)) return;
            bool isolated = (sd[3] & 0x10) != 0;        // 不继承上级的权限
            Native.SetFileSecurityW(Lp(dst), Native.DACL | (isolated ? Native.DACL_PROTECTED : Native.DACL_UNPROTECTED), sd);
        }

        // 设置文件夹的权限（SDDL 写法），不再继承上级。
        // 有没有权限在这个文件夹里新建文件（或文件夹）。只问，不真的建。
        public static bool MayAdd(string dir, bool folder)
        {
            using (SafeFileHandle h = Native.CreateFileW(Lp(dir), folder ? Native.FILE_ADD_SUBDIRECTORY : Native.FILE_ADD_FILE, Native.SHARE_ALL,
                IntPtr.Zero, Native.OPEN_EXISTING, Native.FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                return !h.IsInvalid || Marshal.GetLastWin32Error() != Native.ERROR_ACCESS_DENIED;
        }

        public static void SetAcl(string p, string sddl)
        {
            IntPtr sd;
            if (!Native.ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out sd, IntPtr.Zero)) Fail(p);
            try { if (!Native.SetFileSecurityW(Lp(p), Native.DACL | Native.DACL_PROTECTED, sd)) Fail(p); }
            finally { Native.LocalFree(sd); }
        }

        public static string FreeName(string p)
        {
            string dir = Parent(p), name = NameOf(p);
            int dot = IsDir(p) ? -1 : name.LastIndexOf('.');
            string stem = dot > 0 ? name.Substring(0, dot) : name, ext = dot > 0 ? name.Substring(dot) : "";
            for (int i = 2; ; i++)
            {
                string q = Join(dir, stem + " (" + i + ")" + ext);
                if (!Exists(q)) return q;
            }
        }

        // ---------- 彻底删除 ----------

        public const string AnonPrefix = "~hbx";

        // 删除一棵目录。里面的名字先改成随机的再删，免得原文件名留在磁盘的目录记录里被恢复软件看到。
        // （最外层传进来时已经是不含信息的名字，不用再改。）
        // wipe：删除前先覆写内容。机械硬盘需要；支持 TRIM 的固态硬盘删除后内容会被主控清掉，不必多写一遍。
        public static void Purge(string path, bool wipe, Op op)
        {
            // 只看 path 自己的属性，不去列它的上级目录：保险箱的根目录是不允许列的。
            uint a = Attr(path);
            if (a == Native.INVALID_ATTRIBUTES) return;
            bool dir = (a & Native.ATTR_DIRECTORY) != 0;
            if ((a & Native.ATTR_REPARSE) != 0 && Probe(path).IsLink) DeleteLink(path, dir);
            else if (dir) PurgeDir(path, wipe, op, true);
            else WipeFile(path, wipe, op, true);
        }

        static void PurgeDir(string dir, bool wipe, Op op, bool top)
        {
            foreach (FindEntry f in List(dir))
            {
                string p = Join(dir, f.Name);
                if (f.IsLink) DeleteLink(p, f.IsDir);
                else if (f.IsDir) PurgeDir(p, wipe, op, false);
                else WipeFile(p, wipe, op, false);
            }
            string gone = top ? dir : Anonymize(dir);
            Retry(delegate { RemoveDir(gone); });
        }

        // 改成随机名字，返回新路径。新名字不比原来的短，这样才能盖住磁盘上原来记名字的位置。
        // 改不了就算了，直接按原名删除。
        static string Anonymize(string p)
        {
            string name = AnonPrefix + Rand.Hex(Math.Max(6, NameOf(p).Length / 2));
            string q = Join(Parent(p), name.Length > 255 ? name.Substring(0, 255) : name);
            try { MoveRetry(p, q); return q; }
            catch (FsException e) { if (e.Busy) return p; throw; }
        }

        public static void DeleteLink(string p, bool dir)
        {
            if (dir) RemoveDir(p); else Delete(p);
        }

        const int Resident = 4096;   // 很小的文件直接存在 NTFS 的文件表里，TRIM 管不到，总是覆写
        static byte[] noise;

        static void WipeFile(string p, bool wipe, Op op, bool top)
        {
            ClearReadOnly(p);
            Stamp s = StampOf(p);
            if (s.Size > 0 && s.Links <= 1 && (wipe || s.Size <= Resident)) Overwrite(p, s.Size, wipe ? op : null, true);
            string gone = top ? p : Anonymize(p);
            Retry(delegate { Delete(gone); });
            if (op != null && wipe && s.Links > 1) op.Add(s.Size);   // 没有覆写，也要计入进度
        }

        // 用随机数据盖掉文件开头的 length 个字节。flush：盖完就要删除时必须落盘，否则系统会省掉这次写入。
        public static void Overwrite(string p, long length, Op op, bool flush)
        {
            byte[] n = noise ?? (noise = Rand.Bytes(1 << 20));
            try
            {
                using (FileStream f = OpenWrite(p))
                {
                    for (long left = length; left > 0;)
                    {
                        Fault.At("overwrite");
                        int c = (int)Math.Min(left, n.Length);
                        f.Write(n, 0, c);
                        left -= c;
                        if (op != null) op.Add(c);
                    }
                    if (flush) Flush(f, p);
                }
            }
            catch (IOException e) { throw Translate(e, p); }
        }
    }

    // 一个磁盘分区。
    internal sealed class Volume
    {
        public readonly string Root;        // 例如 "D:\"
        public readonly bool Trim;          // 固态硬盘且开启了 TRIM
        public readonly bool Mechanical;    // 机械硬盘

        public Volume(string root)
        {
            Root = root;
            Trim = Query(root, 8) == 1;
            Mechanical = Query(root, 7) == 1;
        }

        // 查询不到时宁可多做一步：当作不支持 TRIM，删除前覆写。
        public bool NeedWipe { get { return !Trim; } }

        public int Workers { get { return Mechanical ? 1 : Math.Max(1, Math.Min(8, Environment.ProcessorCount)); } }

        public long Free
        {
            get
            {
                ulong mine, total, free;
                if (!Native.GetDiskFreeSpaceExW(Root, out mine, out total, out free)) throw new FsException(Marshal.GetLastWin32Error(), Root);
                return (long)Math.Min(mine, long.MaxValue);
            }
        }

        public static string RootOf(string path)
        {
            StringBuilder sb = new StringBuilder(1024);
            if (!Native.GetVolumePathNameW(path.Length < 240 ? path : Fs.Lp(path), sb, (uint)sb.Capacity)) throw new FsException(Marshal.GetLastWin32Error(), path);
            return Fs.Plain(sb.ToString());
        }

        // 问磁盘驱动一个是/否的问题：7 = 有没有寻道延迟（机械盘），8 = 有没有 TRIM。不需要管理员权限。
        static int Query(string root, int property)
        {
            if (root.Length != 3) return -1;
            using (SafeFileHandle h = Native.CreateFileW(@"\\.\" + root.Substring(0, 2), 0, Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return -1;
                byte[] input = new byte[12], output = new byte[12];
                input[0] = (byte)property;
                int n;
                if (!Native.DeviceIoControl(h, 0x2D1400, input, input.Length, output, output.Length, out n, IntPtr.Zero) || n < 9) return -1;
                return output[8] != 0 ? 1 : 0;
            }
        }
    }
}
