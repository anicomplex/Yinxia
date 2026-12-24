// 隐藏、打开、重新隐藏、取消隐藏，以及中断后的恢复。
//
// 安全规则：
//   · 先把“打算做什么”写进索引，再动文件；做完再写下一个状态。
//   · 原件先整体改名进保险箱（一瞬间，原位置随即消失），再慢慢加密；没加密完之前原件一直都在。
//   · 加密完要从磁盘重新读出来解密校验一遍，通过了才清除原件。
//   · 还原先在旁边的临时目录里做，全部完成后一次改名到位，不会出现只有一半的文件夹。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace HideBox
{
    // 一次操作的进度、取消和提醒。
    internal sealed class Op
    {
        public long Total, Done;
        public volatile string Stage = "";
        public volatile bool CanCancel = false, Cancel = false;
        public volatile bool Halt = false;      // 正在关机。和 Cancel 一起用：已经收进保险箱的不再放回原位置，停在那里
        public readonly List<string> Warnings = new List<string>();

        public void Add(long n) { Interlocked.Add(ref Done, n); }
        public void Check() { if (Cancel && CanCancel) throw new OperationCanceledException(); }
        public void Warn(string s) { lock (Warnings) Warnings.Add(s); }
        public void Begin(string stage, long total, bool canCancel)
        {
            Interlocked.Exchange(ref Done, 0);
            Interlocked.Exchange(ref Total, total);
            Stage = stage;
            CanCancel = canCancel;
        }
    }

    internal sealed class SpaceException : HbException
    {
        public readonly long Need, Free;
        public SpaceException(long need, long free, string root)
            : base(root.TrimEnd('\\') + " 盘空间不够：需要 " + Text.Size(need) + "，只剩 " + Text.Size(free) + "。")
        {
            Need = need; Free = free;
        }
    }

    internal sealed class DamagedFilesException : HbException
    {
        public readonly List<string> Files;
        public DamagedFilesException(List<string> files)
            : base("有 " + files.Count + " 个文件在保险箱里已损坏或丢失，无法完整还原：\n" + string.Join("\n", files.Take(8).ToArray()) + (files.Count > 8 ? "\n……" : ""))
        {
            Files = files;
        }
    }

    internal static class Text
    {
        public static string Size(long n)
        {
            if (n < 1024) return n + " 字节";
            string[] u = { "KB", "MB", "GB", "TB" };
            double v = n / 1024.0;
            int i = 0;
            while (v >= 1000 && i < u.Length - 1) { v /= 1024; i++; }
            return v.ToString(v < 10 ? "0.0" : "0") + " " + u[i];
        }
    }

    // 隐藏之前先清点一遍。
    internal sealed class Survey
    {
        public long Bytes;
        public int Files, Dirs, Links;
        public bool IsDir;

        public static Survey Of(string path, Op op)
        {
            Survey s = new Survey();
            FindEntry top = Fs.Probe(path);
            if (top.IsLink) throw new HbException("“" + top.Name + "”是一个指向别处的链接，请直接隐藏它指向的那个文件夹。");
            s.IsDir = top.IsDir;
            if (top.IsDir) s.Walk(path, op); else s.Count(path, top);
            return s;
        }

        void Walk(string dir, Op op)
        {
            op.Check();
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FindEntry f in Fs.List(dir))
            {
                string p = Fs.Join(dir, f.Name);
                // Linux 子系统可以造出只差大小写的两个名字，普通目录里放不回去。
                if (!names.Add(f.Name)) throw new HbException("“" + dir + "”里有只差大小写的同名文件，无法隐藏。");
                if (f.IsLink) Links++;
                else if (f.IsDir) { Dirs++; Walk(p, op); }
                else Count(p, f);
            }
        }

        void Count(string p, FindEntry f)
        {
            if (f.CloudOnly)
                throw new HbException("“" + p + "”的内容只在网盘云端，还没下载到本机。\n\n请先在资源管理器里右键这个文件夹，选择“始终保留在此设备上”，下载完再隐藏。");
            Files++;
            Bytes += f.Size;
        }
    }

    // 哪些东西不允许隐藏。
    internal static class Guard
    {
        static readonly Environment.SpecialFolder[] special =
        {
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.CommonDocuments
        };

        public static string Normalize(string path)
        {
            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.Length <= 2) throw new HbException("不能隐藏整个磁盘，请选择里面的文件夹。");
            if (!Fs.Exists(full)) throw new HbException("找不到“" + full + "”。");
            // 最后一级如果是链接，直接拒绝，不能顺着它走到别处。
            if (Fs.Probe(full).IsLink) throw new HbException("“" + Fs.NameOf(full) + "”是一个指向别处的链接，请直接隐藏它指向的那个文件夹。");
            return Fs.FinalPath(full).TrimEnd('\\');
        }

        public static void Check(string path)
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) throw new HbException("暂不支持隐藏网络位置上的文件，请选择本机磁盘上的。");
            string volume = Volume.RootOf(path);
            if (volume.Length != 3) throw new HbException("暂不支持挂载成文件夹的磁盘，请选择有盘符的磁盘上的文件。");
            if (!Places.Usable(volume)) throw new HbException("只能隐藏本机硬盘、移动硬盘或 U 盘上的文件。");

            foreach (Environment.SpecialFolder f in special)
            {
                string s = Environment.GetFolderPath(f);
                if (!string.IsNullOrEmpty(s) && Fs.Within(s, path)) throw new HbException("“" + path + "”是系统正在使用的文件夹，不能整个隐藏。\n\n可以隐藏它里面的文件夹。");
            }
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (string s in new[] { profile + "\\Downloads", Environment.GetEnvironmentVariable("OneDrive") })
                if (!string.IsNullOrEmpty(s) && Fs.Within(s, path)) throw new HbException("“" + path + "”是系统正在使用的文件夹，不能整个隐藏。\n\n可以隐藏它里面的文件夹。");

            foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                string s = Environment.GetFolderPath(f);
                if (!string.IsNullOrEmpty(s) && Fs.Within(path, s)) throw new HbException("不能隐藏系统或已安装程序的文件，会导致它们无法运行。");
            }
            string vault = Places.RootFor(volume);
            if (Fs.Within(path, vault) || Fs.Within(vault, path)) throw new HbException("这里存放着隐匣自己的加密数据，不能隐藏。");
            foreach (string s in new[] { "System Volume Information", "$Recycle.Bin" })
                if (Fs.Within(path, volume + s)) throw new HbException("这是系统文件夹，不能隐藏。");
            string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
            if (!string.IsNullOrEmpty(exe) && Fs.Within(exe, path)) throw new HbException("隐匣程序自己就在这里面，隐藏之后就没法打开它了。请先把程序移到别的位置。");
            // 比如 C 盘根目录下的文件：普通程序也许搬得走，却没有权限再放回去，藏起来就打不开了。
            if (!Fs.MayAdd(Fs.Parent(path), Fs.IsDir(path))) throw new HbException("“" + path + "”所在的位置不允许普通程序新建内容，藏起来以后就放不回去了。\n\n请先把它移到别的文件夹里，再隐藏。");
        }

        // 在网盘同步目录里：本机藏起来了，云端仍会留有副本。
        public static bool InOneDrive(string path)
        {
            foreach (string v in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            {
                string s = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrEmpty(s) && Fs.Within(path, s)) return true;
            }
            return false;
        }
    }

    internal sealed partial class Session
    {
        public const int HeadSize = 64 * 1024;      // 快速模式打乱每个文件开头的长度：足够盖住格式标记、照片缩略图和文档开头
        const long Spare = 64L << 20;

        // 搬动文件夹之前的回调：界面用它让资源管理器离开这个文件夹，免得占用。
        public Action<string> BeforeMove = null;

        // ==================== 隐藏 ====================

        public Item Hide(string path, HideMode mode, Op op)
        {
            path = Guard.Normalize(path);
            Guard.Check(path);
            Survey survey = Survey.Of(path, op);
            foreach (Item i in Items)
            {
                if (string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    if (i.State != ItemState.Open) throw Taken(i);
                    Rehide(i, op);
                    return i;
                }
            }
            HideInside(path, null, op);

            Store st = StoreOn(Volume.RootOf(path));
            if (mode == HideMode.Full) NeedSpace(st, survey.Bytes);

            Item it = new Item();
            it.Store = st; it.Id = Rand.Hex(8); it.Mode = mode; it.State = ItemState.Hiding;
            it.RelPath = path.Substring(st.Volume.Root.Length); it.IsDir = survey.IsDir;
            it.Bytes = survey.Bytes; it.Files = survey.Files; it.HiddenAt = DateTime.UtcNow.Ticks;
            Fs.CreateDir(st.ItemDir(it));
            st.Items.Add(it);
            try { st.SaveIndex(); }
            catch
            {
                // 可能已经写进去一份了，再存一次把它去掉。这次也不成的话，下次解锁时会自动清理。
                try { st.Drop(it); } catch (HbException) { st.Items.Remove(it); }
                throw;
            }

            op.Begin("正在准备", 0, false);
            try { MoveIn(it); }
            catch { if (!Fs.Exists(st.Staging(it))) st.Drop(it); throw; }
            SealUp(it, op);
            return it;
        }

        // 里面如果有打开着的隐藏项目，先从最里层开始各自藏好，免得被外层一起卷走。
        void HideInside(string path, Item except, Op op)
        {
            foreach (Item i in Items.Where(x => x != except && x.State != ItemState.Hidden && x.State != ItemState.Purging && Fs.Within(x.Path, path)).OrderByDescending(x => x.RelPath.Length).ToList())
            {
                if (i.State != ItemState.Open) throw new HbException("里面的“" + i.Name + "”还有没做完的操作，请先处理它。");
                Rehide(i, op);
            }
        }

        public static HbException Taken(Item i)
        {
            return new HbException("这个位置已经有一个同名的隐藏项目“" + i.Name + "”。\n\n请先打开那一个，或者把现在这个改个名字再隐藏。");
        }

        public static long SpaceFor(long bytes) { return bytes + bytes / 4096 + Spare; }

        static void NeedSpace(Store st, long bytes)
        {
            long need = SpaceFor(bytes), free = st.Volume.Free;
            if (free < need) throw new SpaceException(need, free, st.Volume.Root);
        }

        // 原位置 → 保险箱。做不成就原样放回去。
        void MoveIn(Item it)
        {
            string p = it.Path, s = it.Store.Staging(it);
            if (BeforeMove != null) BeforeMove(p);
            try { Fs.MoveTree(p, s); }
            catch { if (Fs.Exists(s)) Fs.MoveTree(s, p); throw; }
        }

        // 前提：内容都在保险箱的 s 里，状态是 Hiding。成功后变成 Hidden，失败则放回原位置。
        void SealUp(Item it, Op op)
        {
            Store st = it.Store;
            string s = st.Staging(it);
            Manifest old = null;
            bool committing = false;
            try
            {
                if (it.Gen > 0) old = st.LoadManifest(it, it.Gen);
                st.Sweep(it, old);
                Manifest m = Scan(it, s, old, op);
                List<Entry> fresh = m.Entries.Where(e => e.Fresh && e.Sealed).ToList();
                long bytes = fresh.Sum(e => e.Size + e.Streams.Sum(x => x.Size)) + m.HeadBytes;
                long wipe = st.Volume.NeedWipe ? m.Entries.Where(e => e.Sealed).Sum(e => e.Size) : 0;
                if (bytes > 0) NeedSpace(st, bytes);

                op.Begin("正在加密", bytes * 2 + wipe, true);
                WriteBlobs(it, m, s, fresh, op);
                st.SaveManifest(it, m);
                op.Stage = "正在校验";
                VerifyBlobs(it, m, op);
                StillSame(s, m);
                op.Check();
                op.CanCancel = false;

                committing = true;
                int gen = it.Gen;
                it.Gen = m.Gen;
                it.Mode = m.Mode;
                Store.Describe(it, m);
                try { st.SetState(it, ItemState.Purging); }
                catch { it.Gen = gen; throw; }
            }
            catch (Exception e)
            {
                op.CanCancel = false;
                if (op.Halt && e is OperationCanceledException) throw;      // 状态是 Hiding，下次解锁后会接着加密
                op.Stage = "正在放回原位置";
                try { PutBack(it, old, committing, op); }
                catch (Exception e2)
                {
                    if (!(e2 is HbException || e2 is IOException)) throw;
                    throw new HbException(Explain(e) + "\n\n放回原位置时又遇到问题：" + Explain(e2)
                        + "\n\n文件没有丢，完整保存在保险箱里。问题解决后点“继续”，或重新启动隐匣，会接着处理。", e);
                }
                throw;
            }
            op.Stage = "正在清除原件";
            try { FinishHide(it, op); }
            catch (FsException e)
            {
                // 到这里已经藏好了，只是有原件暂时删不掉，不算失败。状态停在 Purging，以后会接着清理。
                op.Warn("“" + it.Name + "”已经藏好了。不过有程序还占用着里面的“" + Fs.NameOf(e.Target) + "”，原件暂时没能清除干净（在保险箱里，普通软件看不到）。\n下次解锁或打开它时，会自动接着清理。");
            }
        }

        static string Explain(Exception e)
        {
            return e is OperationCanceledException ? "操作已取消。" : e.Message;
        }

        // 撤回一次没完成的隐藏：原件还在 s 里，放回原位置。
        void PutBack(Item it, Manifest old, bool committing, Op op)
        {
            Store st = it.Store;
            string s = st.Staging(it), p = it.Path;
            // 上一步可能已经有一份索引写成了“正在清除原件”，必须先改回来，才能动加密副本。
            if (committing) st.SetState(it, ItemState.Hiding);
            st.Sweep(it, old);
            bool replaced = false;
            if (Fs.Exists(s))
            {
                Fs.EnsureDir(Fs.Parent(p));
                if (Fs.Exists(p) && !(Fs.IsDir(p) && Fs.IsDir(s)))
                {
                    p = Fs.FreeName(p);     // 这期间原位置冒出了一个同名的，不能覆盖它
                    replaced = true;
                    op.Warn("原位置出现了同名文件，内容已放回为“" + Fs.NameOf(p) + "”。");
                }
                Fs.MoveTree(s, p);
            }
            if (it.Gen > 0 && !replaced) st.SetState(it, ItemState.Open);
            else if (it.Gen > 0 && it.Mode == HideMode.Full) st.SetState(it, ItemState.Hidden);
            else st.Drop(it);
        }

        // 列出 root 里的全部内容。没改过的文件沿用上次的加密结果。
        Manifest Scan(Item it, string root, Manifest old, Op op)
        {
            Manifest m = new Manifest();
            m.Gen = it.Gen + 1; m.Mode = it.Mode; m.RelPath = it.RelPath; m.HiddenAt = it.HiddenAt;
            m.NextBlob = old == null ? 0 : old.NextBlob;
            m.HeadKey = Rand.Bytes(32);

            Dictionary<string, Entry> before = new Dictionary<string, Entry>(StringComparer.Ordinal);
            if (old != null) foreach (Entry e in old.Entries) if (e.Sealed) before[e.Rel] = e;
            List<KeyValuePair<Entry, Entry>> maybe = new List<KeyValuePair<Entry, Entry>>();     // 看起来没改过的

            Action<string, string, bool, bool> add = null;
            add = delegate (string rel, string path, bool isDir, bool isLink)
            {
                Stamp s = Fs.StampOf(path);
                Entry e = new Entry();
                e.Rel = rel; e.Stamp = s; e.Attr = s.Attr;
                e.CTime = s.CTime; e.ATime = s.ATime; e.MTime = s.MTime;
                m.Entries.Add(e);
                if (isLink)
                {
                    e.Kind = EntryKind.Link;
                    e.Blob = m.NextBlob++;
                }
                else if (isDir)
                {
                    e.Kind = EntryKind.Dir;
                    foreach (FindEntry f in Fs.List(path)) add(rel.Length == 0 ? f.Name : rel + "\\" + f.Name, Fs.Join(path, f.Name), f.IsDir, f.IsLink);
                }
                else
                {
                    e.Kind = EntryKind.File;
                    e.Size = s.Size;
                    // 有多个硬链接的文件，内容和别处共用，不能就地打乱，只能另存一份加密的。
                    e.Raw = m.Mode == HideMode.Quick && s.Links <= 1;
                    e.Blob = m.NextBlob++;
                    e.Fresh = true;
                    if (e.Raw)
                    {
                        e.HeadLen = (int)Math.Min(s.Size, HeadSize);
                        m.HeadBytes += e.HeadLen;
                        return;
                    }
                    e.Key = Rand.Bytes(32);
                    List<KeyValuePair<string, long>> streams = Fs.Streams(path);
                    if (streams == null) op.Warn("“" + rel + "”的附加信息读不出来，没有保存（文件内容不受影响）。");
                    else foreach (KeyValuePair<string, long> x in streams)
                    {
                        StreamEntry t = new StreamEntry();
                        t.Name = x.Key; t.Size = x.Value; t.Blob = m.NextBlob++; t.Key = Rand.Bytes(32);
                        e.Streams.Add(t);
                    }
                    Entry prev;
                    if (before.TryGetValue(rel, out prev) && prev.Size == e.Size && prev.MTime == e.MTime) maybe.Add(new KeyValuePair<Entry, Entry>(e, prev));
                }
            };
            add("", root, Fs.IsDir(root), false);

            if (maybe.Count > 0) op.Begin("正在检查有没有改动", maybe.Sum(x => x.Key.Size), true);
            Each(maybe, it.Store.Volume.Workers, delegate (KeyValuePair<Entry, Entry> x)
            {
                Entry e = x.Key, prev = x.Value;
                if (!Unchanged(it, e, prev, Fs.Join(root, e.Rel), op)) return;
                e.Blob = prev.Blob; e.Key = prev.Key; e.Streams = prev.Streams;
                e.Fresh = false;
            });
            return m;
        }

        // 逐字节确认文件（和它的附加数据流）与上次加密存好的那份相同。
        static bool Unchanged(Item it, Entry e, Entry prev, string path, Op op)
        {
            Store st = it.Store;
            if (e.Streams.Count != prev.Streams.Count) return false;
            using (FileStream f = Fs.OpenRead(path))
                if (!Blob.Matches(st.SealedBlob(it, prev.Blob), prev.Key, f, prev.Size, op)) return false;
            foreach (StreamEntry s in e.Streams)
            {
                StreamEntry was = prev.Streams.FirstOrDefault(x => x.Name == s.Name);
                if (was == null) return false;
                using (FileStream f = Fs.OpenRead(path + s.Name))
                    if (!Blob.Matches(st.SealedBlob(it, was.Blob), was.Key, f, was.Size, op)) return false;
            }
            return true;
        }

        void WriteBlobs(Item it, Manifest m, string root, List<Entry> fresh, Op op)
        {
            Store st = it.Store;
            if (m.HeadBytes > 0)
                using (HeadStream heads = new HeadStream(root, m.Entries))
                    Blob.Write(st.Heads(it, m.Gen), m.HeadKey, heads, m.HeadBytes, op);
            Each(fresh, st.Volume.Workers, delegate (Entry e)
            {
                string src = Fs.Join(root, e.Rel);
                using (FileStream f = Fs.OpenRead(src))
                {
                    if (f.Length != e.Size) throw Changed(e.Rel);
                    Blob.Write(st.SealedBlob(it, e.Blob), e.Key, f, e.Size, op);
                }
                foreach (StreamEntry t in e.Streams)
                    using (FileStream f = Fs.OpenRead(src + t.Name))
                        Blob.Write(st.SealedBlob(it, t.Blob), t.Key, f, t.Size, op);
            });
        }

        static HbException Changed(string rel)
        {
            return new HbException("“" + rel + "”在隐藏过程中被其他程序修改了，请稍后再试。");
        }

        // 从磁盘重新读清单、重新解密一遍新写的内容。这一步不通过，绝不删原件。
        void VerifyBlobs(Item it, Manifest written, Op op)
        {
            Store st = it.Store;
            Manifest m = st.LoadManifest(it, written.Gen);
            if (m.Entries.Count != written.Entries.Count) throw new HbException("校验没有通过，已停止。");
            if (m.HeadBytes > 0) Blob.Verify(st.Heads(it, m.Gen), m.HeadKey, m.HeadBytes, op);
            List<Entry> check = new List<Entry>();
            for (int i = 0; i < m.Entries.Count; i++)
                if (written.Entries[i].Fresh && m.Entries[i].Sealed) check.Add(m.Entries[i]);
            Each(check, st.Volume.Workers, delegate (Entry e)
            {
                Blob.Verify(st.SealedBlob(it, e.Blob), e.Key, e.Size, op);
                foreach (StreamEntry t in e.Streams) Blob.Verify(st.SealedBlob(it, t.Blob), t.Key, t.Size, op);
            });
        }

        // 清除原件之前最后确认：原件和刚才扫描时一模一样，没有多出或改动任何东西。
        static void StillSame(string root, Manifest m)
        {
            Dictionary<string, Entry> known = m.Entries.ToDictionary(e => e.Rel, StringComparer.Ordinal);
            int seen = 1;
            Action<string, string> walk = null;
            walk = delegate (string dir, string rel)
            {
                foreach (FindEntry f in Fs.List(dir))
                {
                    string r = rel.Length == 0 ? f.Name : rel + "\\" + f.Name;
                    if (!known.ContainsKey(r)) throw Changed(r);
                    seen++;
                    if (f.IsDir && !f.IsLink) walk(Fs.Join(dir, f.Name), r);
                }
            };
            if (m.Entries[0].Kind == EntryKind.Dir) walk(root, "");
            if (seen != m.Entries.Count) throw Changed(m.RelPath);
            foreach (Entry e in m.Entries)
                if (e.Kind == EntryKind.File)
                {
                    Stamp s = Fs.StampOf(Fs.Join(root, e.Rel));
                    if (s.Size != e.Stamp.Size || s.MTime != e.Stamp.MTime) throw Changed(e.Rel);
                }
        }

        // 前提：状态 Purging，加密内容已确认完好。可以重复执行。
        void FinishHide(Item it, Op op)
        {
            Store st = it.Store;
            Manifest m = st.LoadManifest(it, it.Gen);
            string s = st.Staging(it);
            if (Fs.Exists(s))
            {
                TakeIn(it, m, s);
                Fs.Purge(s, st.Volume.NeedWipe, op);
            }
            st.Sweep(it, m);
            st.SetState(it, ItemState.Hidden);
        }

        // 把“整体搬动”的东西（快速模式的原文件、快捷链接）从 root 收进保险箱，并打乱文件开头。
        // 开头部分已经加密存好了，所以打乱多少次都没关系；已经收进来的会跳过。
        void TakeIn(Item it, Manifest m, string root)
        {
            Store st = it.Store;
            Each(m.Entries.Where(e => e.Raw || e.Kind == EntryKind.Link).ToList(), st.Volume.Workers, delegate (Entry e)
            {
                string src = Fs.Join(root, e.Rel), dst = st.BlobOf(it, e);
                if (!Fs.Exists(src)) return;
                if (e.Raw)
                {
                    Fs.ClearReadOnly(src);
                    if (e.HeadLen > 0) Fs.Overwrite(src, e.HeadLen, null, false);
                }
                Fs.MoveRetry(src, dst);
            });
        }

        // ==================== 打开 ====================

        public void Open(Item it, bool skipDamaged, Op op)
        {
            Store st = it.Store;
            if (it.State == ItemState.Purging) FinishHide(it, op);
            if (it.State != ItemState.Hidden) throw new HbException("“" + it.Name + "”现在不是隐藏状态。");
            string p = it.Path;
            if (Fs.Exists(p))
            {
                // 空文件夹可以直接让位（例如先打开过它里面的另一个隐藏项目，留下了空壳）。
                if (it.IsDir && Fs.IsDir(p) && !Fs.Probe(p).IsLink && Fs.List(p).Count == 0) Fs.RemoveDir(p);
                else if (Items.Any(x => x != it && x.State == ItemState.Open && Fs.Within(x.Path, p)))
                    throw new HbException("“" + it.Name + "”里面的“" + Items.First(x => x != it && x.State == ItemState.Open && Fs.Within(x.Path, p)).Name + "”已经单独打开了。\n\n请先把它重新隐藏，再打开“" + it.Name + "”。");
                else throw new HbException("原位置已经有一个同名的“" + it.Name + "”。\n\n请先把它改名或移到别处，再打开隐藏的这个。\n位置：" + Fs.Parent(p));
            }
            Manifest m = st.LoadManifest(it, it.Gen);
            long bytes = m.Entries.Where(e => e.Sealed).Sum(e => e.Size + e.Streams.Sum(x => x.Size));
            if (bytes > 0) NeedSpace(st, bytes);
            Fs.EnsureDir(Fs.Parent(p));

            string name = it.OutName;
            it.OutName = Fs.AnonPrefix + "-" + Rand.Hex(6);
            try { st.SetState(it, ItemState.Opening); }
            catch { it.OutName = name; throw; }
            string o = Fs.Join(Fs.Parent(p), it.OutName);
            try
            {
                op.Begin("正在还原", bytes, true);
                Restore(it, m, o, skipDamaged, op);
                op.Check();
                op.CanCancel = false;
                st.SetState(it, ItemState.Placing);
                try { Fs.MoveRetry(o, p, 100); }    // 杀毒软件可能正在扫描刚写出来的文件，多等一会儿
                catch (FsException e)
                {
                    if (!e.Busy) throw;
                    throw new HbException("还原出来的文件正被其他程序占用（多半是杀毒软件在扫描），没能放回原位置，已撤回。请稍后再试。", e);
                }
            }
            catch
            {
                op.CanCancel = false;
                op.Stage = "正在撤回";
                UndoOpen(it, m);
                throw;
            }
            FinishOpen(it, m);
        }

        void Restore(Item it, Manifest m, string o, bool skipDamaged, Op op)
        {
            Store st = it.Store;
            List<string> bad = new List<string>();
            foreach (Entry e in m.Entries)
                if (e.Kind == EntryKind.Dir)
                {
                    Fs.CreateDir(Fs.Join(o, e.Rel));
                    if (e.Rel.Length == 0) Fs.SetAttr(o, Native.ATTR_HIDDEN | Native.ATTR_SYSTEM);  // 完成之前先不让人看见
                }

            foreach (Entry e in m.Entries)
                if (e.Kind == EntryKind.Link)
                {
                    if (Fs.Exists(st.BlobOf(it, e))) Fs.MoveRetry(st.BlobOf(it, e), Fs.Join(o, e.Rel));
                    else bad.Add(e.Rel);
                }

            RestoreRaw(it, m, o, bad, op);

            Each(m.Entries.Where(e => e.Sealed).ToList(), st.Volume.Workers, delegate (Entry e)
            {
                string dst = Fs.Join(o, e.Rel);
                try { RestoreSealed(it, e, dst, op); }
                catch (DamagedException)
                {
                    lock (bad) bad.Add(e.Rel);
                    if (Fs.Exists(dst)) Fs.Delete(dst);
                }
            });

            if (bad.Count > 0)
            {
                if (!skipDamaged) throw new DamagedFilesException(bad);
                op.Warn("跳过了 " + bad.Count + " 个损坏的文件：" + string.Join("、", bad.Take(5).ToArray()) + (bad.Count > 5 ? " 等" : ""));
            }

            // 放进文件会改动文件夹的时间，所以最后从里到外改回来。最外层改名后再改。
            for (int i = m.Entries.Count - 1; i > 0; i--)
            {
                Entry e = m.Entries[i];
                if (e.Kind == EntryKind.Dir) Fs.SetBasic(Fs.Join(o, e.Rel), e.CTime, e.ATime, e.MTime, e.Attr);
            }
        }

        // 快速模式：把原文件搬出来，再把开头写回去。
        void RestoreRaw(Item it, Manifest m, string o, List<string> bad, Op op)
        {
            Store st = it.Store;
            List<Entry> raws = m.Entries.Where(e => e.Raw).ToList();
            if (raws.Count == 0) return;
            BlobReader heads = m.HeadBytes > 0 ? new BlobReader(st.Heads(it, m.Gen), m.HeadKey, m.HeadBytes) : null;
            try
            {
                for (int at = 0; at < raws.Count;)
                {
                    // 开头部分要按顺序读，写回可以同时进行，所以分批。
                    op.Check();
                    List<KeyValuePair<Entry, byte[]>> batch = new List<KeyValuePair<Entry, byte[]>>();
                    for (; at < raws.Count && batch.Count < 256; at++)
                    {
                        byte[] head = new byte[raws[at].HeadLen];
                        if (head.Length > 0 && !heads.Read(head, head.Length)) bad.Add(raws[at].Rel);
                        batch.Add(new KeyValuePair<Entry, byte[]>(raws[at], head));
                    }
                    Each(batch, st.Volume.Workers, delegate (KeyValuePair<Entry, byte[]> b)
                    {
                        Entry e = b.Key;
                        string src = st.BlobOf(it, e), dst = Fs.Join(o, e.Rel);
                        if (!Fs.Exists(src)) { lock (bad) bad.Add(e.Rel); return; }
                        Fs.MoveRetry(src, dst);
                        Fs.ClearReadOnly(dst);
                        try
                        {
                            using (FileStream f = Fs.OpenWrite(dst))
                            {
                                Fault.At("head");
                                f.Write(b.Value, 0, b.Value.Length);
                                Fs.Flush(f, dst);
                                Fs.SetBasic(f.SafeFileHandle, dst, e.CTime, e.ATime, e.MTime, e.Attr);
                            }
                        }
                        catch (IOException x) { throw Fs.Translate(x, dst); }
                    });
                }
            }
            finally { if (heads != null) heads.Dispose(); }
        }

        void RestoreSealed(Item it, Entry e, string dst, Op op)
        {
            Unseal(it.Store.SealedBlob(it, e.Blob), e.Key, e.Size, dst, op);
            foreach (StreamEntry t in e.Streams)
            {
                try { Unseal(it.Store.SealedBlob(it, t.Blob), t.Key, t.Size, dst + t.Name, op); }
                catch (DamagedException) { throw; }
                catch (FsException x) { if (x.DiskFull) throw; op.Warn("“" + e.Rel + "”的附加信息没能写回（文件内容不受影响）。"); }
            }
            Fs.SetBasic(dst, e.CTime, e.ATime, e.MTime, e.Attr);
        }

        static void Unseal(string blob, byte[] key, long size, string dst, Op op)
        {
            using (BlobReader r = new BlobReader(blob, key, size))
            {
                try
                {
                    using (FileStream f = Fs.CreateNew(dst, false))
                    {
                        if (size > 0) f.SetLength(size);
                        byte[] data; int n;
                        while (r.Next(out data, out n))
                        {
                            op.Check();
                            Fault.At("restore");
                            f.Write(data, 0, n);
                            op.Add(n);
                        }
                        Fs.Flush(f, dst);
                    }
                }
                catch (IOException x) { throw Fs.Translate(x, dst); }
            }
        }

        // 撤回一次没完成的打开：搬出去的收回来，还原到一半的临时文件清掉。保险箱里的加密内容一直都在。
        void UndoOpen(Item it, Manifest m)
        {
            Store st = it.Store;
            string o = Fs.Join(Fs.Parent(it.Path), it.OutName);
            if (Fs.Exists(o))
            {
                TakeIn(it, m, o);
                Fs.Purge(o, st.Volume.NeedWipe, null);
            }
            st.SetState(it, ItemState.Hidden);
        }

        void FinishOpen(Item it, Manifest m)
        {
            string p = it.Path;
            Entry top = m.Entries[0];
            if (top.Kind == EntryKind.Dir) Fs.SetBasic(p, top.CTime, top.ATime, top.MTime, top.Attr);
            it.Store.SetState(it, ItemState.Open);
        }

        // ==================== 重新隐藏 ====================

        public void Rehide(Item it, Op op)
        {
            Store st = it.Store;
            if (it.State != ItemState.Open) throw new HbException("“" + it.Name + "”现在不是打开状态。");
            string p = it.Path;
            if (!Fs.Exists(p)) { Vanished(it, op); return; }
            HideInside(p, it, op);
            op.Begin("正在准备", 0, false);
            st.SetState(it, ItemState.Hiding);
            try { MoveIn(it); }
            catch { if (!Fs.Exists(st.Staging(it))) st.SetState(it, ItemState.Open); throw; }
            SealUp(it, op);
        }

        // 打开之后，原位置的东西被移走、改名或删掉了。
        void Vanished(Item it, Op op)
        {
            if (it.Mode == HideMode.Full)
            {
                it.Store.SetState(it, ItemState.Hidden);
                op.Warn("原位置已经找不到“" + it.Name + "”，可能被移走、改名或删除了。\n保险箱里保留着上次隐藏时的内容，仍可以再打开。");
            }
            else
            {
                it.Store.Drop(it);
                op.Warn("原位置已经找不到“" + it.Name + "”，可能被移走、改名或删除了，已从列表中去掉。");
            }
        }

        // ==================== 取消隐藏 ====================

        // 永久放回原位置，并从保险箱里移除。
        public void Unhide(Item it, bool skipDamaged, Op op)
        {
            if (it.State == ItemState.Open && !Fs.Exists(it.Path))
            {
                Vanished(it, op);
                return;         // 不能把可能是唯一的一份也删掉，留给用户决定
            }
            if (it.State != ItemState.Open) Open(it, skipDamaged, op);
            op.Stage = "正在收尾";
            it.Store.SetState(it, ItemState.Removing);
            it.Store.Drop(it);
        }

        // ==================== 中断后恢复 ====================

        public static bool Unfinished(Item it) { return it.State != ItemState.Hidden && it.State != ItemState.Open; }

        // 解锁后对每个项目调用。根据上次写下的状态，继续做完或者撤回。
        public void Recover(Item it, Op op)
        {
            Store st = it.Store;
            string p = it.Path, s = st.Staging(it);
            switch (it.State)
            {
                case ItemState.Hiding:
                    if (Fs.Exists(s))
                    {
                        if (Fs.Exists(p) && Fs.IsDir(p) && Fs.IsDir(s)) Fs.MoveTree(p, s);    // 逐个搬的时候断了，搬完剩下的
                        SealUp(it, op);
                    }
                    else if (it.Gen > 0) st.SetState(it, ItemState.Open);
                    else st.Drop(it);       // 还没开始搬，原件在原位置没动过
                    break;

                case ItemState.Purging:
                    FinishHide(it, op);
                    break;

                case ItemState.Opening:
                    UndoOpen(it, st.LoadManifest(it, it.Gen));
                    break;

                case ItemState.Placing:
                    if (!Fs.Exists(Fs.Join(Fs.Parent(p), it.OutName)) && Fs.Exists(p)) FinishOpen(it, st.LoadManifest(it, it.Gen));
                    else UndoOpen(it, st.LoadManifest(it, it.Gen));
                    break;

                case ItemState.Removing:
                    st.Drop(it);
                    break;
            }
        }

        // 关机、注销时间很紧：先把打开的项目一次改名收进保险箱（瞬间），下次解锁后再接着加密。
        public void Stash()
        {
            foreach (Item it in Items.OrderByDescending(x => x.RelPath.Length))     // 从最里层开始
            {
                try
                {
                    if (it.State != ItemState.Open || !Fs.Exists(it.Path)) continue;
                    it.Store.SetState(it, ItemState.Hiding);
                    try { MoveIn(it); }
                    catch (HbException) { if (!Fs.Exists(it.Store.Staging(it))) it.Store.SetState(it, ItemState.Open); }
                }
                catch (HbException) { }     // 这个收不了就算了，尽量收下一个
            }
        }

        // ==================== 工具 ====================

        static void Each<T>(IList<T> list, int workers, Action<T> body)
        {
            if (workers <= 1 || list.Count <= 1 || Fault.Hook != null)
            {
                foreach (T x in list) body(x);
                return;
            }
            try
            {
                ParallelOptions o = new ParallelOptions();
                o.MaxDegreeOfParallelism = workers;
                Parallel.ForEach(list, o, body);
            }
            catch (AggregateException e)
            {
                ExceptionDispatchInfo.Capture(e.Flatten().InnerExceptions[0]).Throw();
            }
        }

        // 把所有快速模式文件的开头接成一条流。
        sealed class HeadStream : Stream
        {
            readonly string root;
            readonly IEnumerator<Entry> next;
            FileStream file;
            int left;

            public HeadStream(string root, List<Entry> entries)
            {
                this.root = root;
                next = entries.Where(e => e.Raw && e.HeadLen > 0).GetEnumerator();
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                while (left == 0)
                {
                    if (file != null) { file.Dispose(); file = null; }
                    if (!next.MoveNext()) return 0;
                    file = Fs.OpenRead(Fs.Join(root, next.Current.Rel));
                    if (file.Length != next.Current.Size) throw Changed(next.Current.Rel);
                    left = next.Current.HeadLen;
                }
                int n = file.Read(buffer, offset, Math.Min(count, left));
                if (n <= 0) throw Changed(next.Current.Rel);
                left -= n;
                return n;
            }

            protected override void Dispose(bool disposing)
            {
                if (file != null) file.Dispose();
                base.Dispose(disposing);
            }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }
    }
}
