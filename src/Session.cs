// 一次解锁会话：密码对应的所有保险箱（每个分区最多一个）。
//
// 伪装空间：另一个独立的保险箱，有自己的主密钥、密码（警报密码）和项目，和真实空间没有任何共用的东西，
// 所以在里面做什么（改密码、删除、移除）都碰不到真的。真实空间的索引里存着它的主密钥，用来管理它；
// 它自己的索引里记着什么时候被打开过，真实空间下次解锁时据此提醒。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace HideBox
{
    internal sealed partial class Session : IDisposable
    {
        public readonly List<Store> Stores = new List<Store>();

        // 解锁时读不了的磁盘（例如写保护的 U 盘），说明原因；不影响其他磁盘。
        public readonly List<string> Problems = new List<string>();

        // 新分区第一次使用前要做的检查，由界面设置为 SelfCheck.Run。
        public Action<Volume> FirstUse = null;

        bool extra;         // 进来用的是密码信息文件里的“另一个密码”，见 KeyFile

        public List<Item> Items { get { return Stores.SelectMany(s => s.Items).OrderByDescending(i => i.HiddenAt).ToList(); } }

        struct Found { public string Volume, Dir; public KeyFile Key; }

        static List<Found> Discover()
        {
            List<Found> r = new List<Found>();
            foreach (string v in Places.Drives())
            {
                string root = Places.RootFor(v);
                try { if (!Fs.Exists(root)) continue; }
                catch (FsException) { continue; }           // 这个盘现在读不了，不影响其他盘
                for (int i = 0; i < Places.Most; i++)       // 中间可能有空号（移除过），不能遇到没有的就停
                {
                    Found f = new Found();
                    f.Volume = v; f.Dir = root + "\\" + i;
                    try { if (Fs.Exists(f.Dir)) f.Key = KeyFile.Load(f.Dir); }
                    catch (FsException) { }
                    if (f.Key != null) r.Add(f);
                }
            }
            return r;
        }

        // 改密码时没插着的移动硬盘还是旧密码。同一个保险箱以最新的密码为准，旧密码不再有效。
        static List<Found> Newest(List<Found> all)
        {
            return all.Where(f => !all.Any(g => g.Key.KeyId == f.Key.KeyId && g.Key.Gen > f.Key.Gen)).ToList();
        }

        // 有没有要密码的保险箱（guarded），有没有不用密码的（free）。都没有，就是还没开始用。
        public static void Kinds(out bool guarded, out bool free)
        {
            guarded = free = false;
            foreach (Found f in Newest(Discover()))
            {
                bool other;
                if (f.Key.Open("", new Dictionary<string, byte[]>(), out other) != null) free = true; else guarded = true;
            }
        }

        // ==================== 建立与解锁 ====================

        // 建一个新的保险箱。如果这个密码其实能打开已有的，就直接打开那一个。password 是空的：不设密码，也就用不着提示。
        public static Session Create(string password, string hint)
        {
            if (password.Length == 0) hint = "";
            Session s = Unlock(password, 0);
            if (s != null) return s;
            s = new Session();
            s.mark = s.MarkOf(password);
            byte[] master = Rand.Bytes(32), salt = SharedSalt() ?? Rand.Bytes(32);
            byte[] kek = KeyFile.Stretch(password, salt, KeyFile.Cost, 8, 1);
            try
            {
                KeyFile key = KeyFile.Make(kek, salt, master).WithHint(hint, NextHintTime());
                s.Stores.Add(Store.Create(HomeVolume(), key, master, false, null));
                return s;
            }
            catch { s.Dispose(); throw; }
            finally { Array.Clear(kek, 0, kek.Length); }
        }

        static Volume HomeVolume() { return new Volume(Volume.RootOf(Places.ProfileBase)); }

        // 同一台电脑上的保险箱共用一份盐：不管有几个，解锁时都只算一次，花的时间一样。
        static byte[] SharedSalt()
        {
            string home = Places.RootFor(Volume.RootOf(Places.ProfileBase));
            foreach (Found f in Discover()) if (Fs.Within(f.Dir, home) && f.Key.Bytes[4] == KeyFile.Cost) return f.Key.Salt;
            return null;
        }

        // 密码不对返回 null。wrong 是连这次在内连续输错了几次：设置过“输错密码就进伪装空间”的话，够数了就打开伪装空间。
        public static Session Unlock(string password, int wrong)
        {
            Dictionary<string, byte[]> cache = new Dictionary<string, byte[]>();
            List<Found> all = Discover();
            List<Found> valid = Newest(all);
            Session s = new Session();
            try
            {
                HbException first = null;
                bool main = false;
                foreach (Found f in valid)
                {
                    bool other;
                    byte[] master = f.Key.Open(password, cache, out other);
                    if (master == null) continue;
                    if (other) s.extra = true; else main = true;
                    s.AttachAll(all, f.Key, master, ref first);
                }
                if (s.Stores.Count == 0 && first == null && password.Length > 0)
                    foreach (Found f in valid)
                    {
                        byte[] master = f.Key.OpenFree(wrong);
                        if (master == null) continue;
                        s.extra = true;
                        s.AttachAll(all, f.Key, master, ref first);
                        // 记下这个密码，以后它也能进来。否则同一个密码一会儿行、一会儿不行，容易让人起疑
                        try { if (s.Stores.Count > 0) s.Update(x => x.Key.WithExtra(x.Key.Kek(password, cache), x.Master)); }
                        catch (HbException) { }
                        break;
                    }
                if (s.Stores.Count > 0) { s.Record(main); s.mark = s.MarkOf(password); return s; }
                if (first != null) throw first;
                s.Dispose();
                return null;
            }
            catch { s.Dispose(); throw; }
            finally { Forget(cache); }
        }

        // 打开这个主密钥对应的所有保险箱。current 是其中最新的密码信息，过时的顺便更新。
        void AttachAll(List<Found> all, KeyFile current, byte[] master, ref HbException first)
        {
            foreach (Found f in all)
            {
                if (f.Key.KeyId != current.KeyId || Stores.Any(x => x.Dir == f.Dir)) continue;
                Store st = new Store(new Volume(f.Volume), f.Dir, current, (byte[])master.Clone());
                try
                {
                    st.Load();
                    if (f.Key.Gen != current.Gen) current.Save(f.Dir);
                    Stores.Add(st);
                }
                catch (HbException e)
                {
                    st.Dispose();
                    if (first == null) first = e;
                    string line = f.Volume.TrimEnd('\\') + " 盘上的保险箱没能打开：" + e.Message;
                    if (!Problems.Contains(line)) Problems.Add(line);
                }
                catch { st.Dispose(); throw; }
            }
            Array.Clear(master, 0, master.Length);
        }

        // 要隐藏的东西在哪个分区，就用哪个分区的保险箱，这样搬动只是改名，不用跨盘复制。
        Store StoreOn(string volumeRoot)
        {
            foreach (Store s in Stores)
                if (string.Equals(s.Volume.Root, volumeRoot, StringComparison.OrdinalIgnoreCase)) return s;
            Volume v = new Volume(volumeRoot);
            if (FirstUse != null) FirstUse(v);
            Store a = Stores[0], made = Store.Create(v, a.Key, (byte[])a.Master.Clone(), a.IsDecoy, a.Decoy);
            Stores.Add(made);
            return made;
        }

        // ==================== 密码与提示 ====================

        // 现在是不是没有密码。
        public bool NoPassword { get { return CheckPassword(""); } }

        public bool CheckPassword(string password)
        {
            bool other;
            byte[] master = Stores[0].Key.Open(password, new Dictionary<string, byte[]>(), out other);
            if (master != null) Array.Clear(master, 0, master.Length);
            return master != null;
        }

        // 修改每个磁盘上的密码信息文件。第一个没改成就整个报错，一切照旧；之后的某个没改成，返回它所在的磁盘。
        // 必须各改各的：同一个密码打开的可以是不同的保险箱（重装系统之后就会这样），主密钥和盐都不一样。
        List<string> Update(Func<Store, KeyFile> change)
        {
            List<string> failed = new List<string>();
            foreach (Store s in Stores)
            {
                KeyFile k = change(s);
                try { k.Save(s.Dir); s.Key = k; }
                catch (HbException)
                {
                    if (s == Stores[0]) throw;
                    failed.Add(s.Volume.Root.TrimEnd('\\'));
                }
            }
            return failed;
        }

        // 只需要重新加密主密钥，文件内容不用动，所以很快。
        // 用“另一个密码”进来的，只换掉那一个，警报密码不变。
        // password 是空的，就是清除密码，提示也一起去掉。
        public List<string> ChangePassword(string password)
        {
            bool clear = password.Length == 0;
            // 伪装空间没有密码的话，隐匣一启动就进到它里面，主人就没有地方输入真正的密码了
            if (clear && Stores[0].IsDecoy) throw new HbException("保险箱还在使用中，现在不能清除密码。");
            if (clear && HasDecoy) throw new HbException("没有密码的话，谁都直接进到真的里面，伪装空间就没有用了。请先关闭伪装空间。");
            Dictionary<string, byte[]> cache = new Dictionary<string, byte[]>();
            try
            {
                MustBeNew(password, cache, true);
                List<string> failed = Update(delegate (Store s)
                {
                    byte[] kek = s.Key.Kek(password, cache);
                    KeyFile k = extra ? s.Key.WithExtra(kek, s.Master) : s.Key.WithPassword(kek, s.Master);
                    return clear ? k.WithHint("", 0) : k;
                });
                mark = MarkOf(password);
                return failed;
            }
            finally { Forget(cache); }
        }

        // 一个密码只能属于一个空间，否则两个空间会混在一起打开。mine：给自己改密码，不用和自己比。
        void MustBeNew(string password, Dictionary<string, byte[]> cache, bool mine)
        {
            foreach (Found f in Discover())
            {
                bool other;
                if (mine && Stores.Any(s => s.Key.KeyId == f.Key.KeyId)) continue;
                if (f.Key.Open(password, cache, out other) == null) continue;
                throw new HbException(password.Length == 0 ? "已经有一个没有密码的保险箱了，这个要留着密码，不然两个会混在一起。" : "这个密码已经用过了，请换一个。");
            }
        }

        static void Forget(Dictionary<string, byte[]> cache) { foreach (byte[] k in cache.Values) Array.Clear(k, 0, k.Length); }

        // 解锁之前显示的密码提示，没有就是空的。哪个保险箱最后改过，就用哪个的。
        public static string Hint()
        {
            Found f = Discover().OrderByDescending(x => x.Key.HintTime).FirstOrDefault();
            return f.Key == null ? "" : f.Key.Hint;
        }

        static long NextHintTime()
        {
            long now = DateTime.UtcNow.ToFileTimeUtc();
            foreach (Found f in Discover()) now = Math.Max(now, f.Key.HintTime + 1);
            return now;
        }

        public void SetHint(string hint)
        {
            long time = NextHintTime();
            Update(s => s.Key.WithHint(hint, time));
        }

        // 核对一次密码要花不少时间，没法把提示里的每一段都试一遍。所以解锁后在内存里留着密码的 16 比特指纹，
        // 指纹对得上的片段才去核对。这么短的指纹，泄露了也推不出密码。
        readonly byte[] markSalt = Rand.Bytes(16);
        int mark = -1;

        int MarkOf(string s)
        {
            using (HMACSHA256 h = new HMACSHA256(markSalt))
            {
                byte[] b = h.ComputeHash(Encoding.UTF8.GetBytes(s));
                return b[0] << 8 | b[1];
            }
        }

        // 提示里是不是写着密码。提示谁都能看到，这样等于没有密码。
        public bool GivesAway(string hint)
        {
            HashSet<string> seen = new HashSet<string>();
            for (int i = 0; i < hint.Length; i++)
                for (int n = 1; i + n <= hint.Length; n++)
                {
                    string part = hint.Substring(i, n);
                    if (MarkOf(part) == mark && seen.Add(part) && CheckPassword(part)) return true;
                }
            return false;
        }

        // ==================== 伪装空间 ====================

        byte[] DecoyKey { get { return Stores.Select(s => s.Decoy).FirstOrDefault(k => k != null); } }

        void SetDecoyKey(byte[] master)
        {
            foreach (Store s in Stores) { s.Decoy = master; s.SaveIndex(); }
        }

        // 只记着主密钥、却没有对应的保险箱：上次建到一半，等于没有设置。
        public bool HasDecoy
        {
            get
            {
                byte[] k = DecoyKey;
                if (k == null) return false;
                string id = KeyFile.IdOf(k);
                return Discover().Any(f => f.Key.KeyId == id);
            }
        }

        // tries：输错几次密码也进伪装空间，0 表示只有警报密码能进。
        public void MakeDecoy(string password, int tries)
        {
            if (password.Length == 0) throw new HbException("警报密码不能是空的。");
            if (NoPassword) throw new HbException("请先设置密码。没有密码的话，谁都直接进到真的里面，伪装空间就没有用。");
            Dictionary<string, byte[]> cache = new Dictionary<string, byte[]>();
            try
            {
                MustBeNew(password, cache, false);
                byte[] master = Rand.Bytes(32);
                SetDecoyKey(master);        // 先记下来，再建。中途断电的话可以重来
                KeyFile own = Stores[0].Key, key = KeyFile.Make(own.Kek(password, cache), own.Salt, master).WithFree(tries, master);
                Store.Create(HomeVolume(), key, (byte[])master.Clone(), true, null).Dispose();
            }
            finally { Forget(cache); }
        }

        // 直接打开伪装空间，不需要警报密码，也不算“被打开过”。
        public Session OpenDecoy()
        {
            byte[] master = (byte[])DecoyKey.Clone();
            string id = KeyFile.IdOf(master);
            List<Found> all = Discover();
            Session s = new Session();
            HbException first = null;
            try { s.AttachAll(all, all.Where(f => f.Key.KeyId == id).OrderByDescending(f => f.Key.Gen).First().Key, master, ref first); }
            catch { s.Dispose(); throw; }
            if (s.Stores.Count == 0) throw first;
            return s;
        }

        public int DecoyTries
        {
            get { using (Session d = OpenDecoy()) return d.Stores[0].Key.Tries; }
            set { using (Session d = OpenDecoy()) d.Update(s => s.Key.WithFree(value, s.Master)); }
        }

        public void SetDecoyPassword(string password)
        {
            using (Session d = OpenDecoy()) d.ChangePassword(password);
        }

        // 关掉伪装空间。putBack：里面的项目放回原位置；否则一起删掉。
        public void CloseDecoy(bool putBack, Op op)
        {
            using (Session d = OpenDecoy())
            {
                if (d.HasDecoy) d.CloseDecoy(putBack, op);
                foreach (Item it in d.Items)
                {
                    if (Unfinished(it)) d.Recover(it, op);
                    if (!it.Store.Items.Contains(it)) continue;
                    if (putBack || it.State == ItemState.Open) d.Unhide(it, false, op);
                    else it.Store.Erase(it, op);
                }
                d.Wipe();
            }
            SetDecoyKey(null);
        }

        // 伪装空间被人打开时，在它自己的索引里记一笔。记不成也不能露馅，所以不报错。
        void Record(bool alarm)
        {
            Store s = Stores[0];
            if (!s.IsDecoy) return;
            Visit v = new Visit();
            v.Time = DateTime.UtcNow.ToFileTimeUtc();
            v.Alarm = alarm;
            s.Visits.Add(v);
            if (s.Visits.Count > 50) s.Visits.RemoveAt(0);
            try { s.SaveIndex(); }
            catch (HbException) { }
        }

        // 上次提醒过之后，伪装空间又被打开了哪几次。
        public List<Visit> NewVisits()
        {
            if (!HasDecoy) return new List<Visit>();
            long told = Stores.Max(s => s.Told);
            using (Session d = OpenDecoy()) return d.Stores.SelectMany(s => s.Visits).Where(v => v.Time > told).OrderBy(v => v.Time).ToList();
        }

        public void VisitsTold(List<Visit> seen)
        {
            foreach (Store s in Stores) { s.Told = seen.Max(v => v.Time); s.SaveIndex(); }
        }

        // ==================== 结束 ====================

        // 不再使用隐匣：删掉所有（空的）保险箱。
        public void Destroy()
        {
            if (Items.Count > 0) throw new HbException("还有隐藏的项目，请先全部取消隐藏。");
            // 有人在伪装空间里点了“移除”。真删的话，下次启动仍然要密码，等于告诉他还有别的
            if (Stores[0].IsDecoy) throw new HbException("保险箱还在使用中，现在不能移除。");
            if (HasDecoy) throw new HbException("请先关闭伪装空间。");
            Wipe();
        }

        void Wipe()
        {
            foreach (Store s in Stores.ToList()) { s.Destroy(); s.Dispose(); Stores.Remove(s); }
        }

        public void Dispose()
        {
            foreach (Store s in Stores) s.Dispose();
            Stores.Clear();
        }
    }
}
