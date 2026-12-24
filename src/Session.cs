// 一次解锁会话：密码对应的所有保险箱（每个分区最多一个）。
using System;
using System.Collections.Generic;
using System.Linq;

namespace HideBox
{
    internal sealed partial class Session : IDisposable
    {
        public readonly List<Store> Stores = new List<Store>();

        // 解锁时读不了的磁盘（例如写保护的 U 盘），说明原因；不影响其他磁盘。
        public readonly List<string> Problems = new List<string>();

        // 新分区第一次使用前要做的检查，由界面设置为 SelfCheck.Run。
        public Action<Volume> FirstUse = null;

        public List<Item> Items { get { return Stores.SelectMany(s => s.Items).OrderByDescending(i => i.HiddenAt).ToList(); } }

        struct Found { public string Volume, Dir; public KeyFile Key; }

        static List<Found> Discover()
        {
            List<Found> r = new List<Found>();
            foreach (string v in Places.Drives())
            {
                string root = Places.RootFor(v);
                for (int i = 0; i < 100; i++)
                {
                    Found f = new Found();
                    f.Volume = v; f.Dir = root + "\\" + i;
                    try
                    {
                        if (!Fs.Exists(f.Dir)) break;
                        f.Key = KeyFile.Load(f.Dir);
                    }
                    catch (FsException) { break; }      // 这个盘现在读不了，不影响其他盘
                    if (f.Key != null) r.Add(f);
                }
            }
            return r;
        }

        public static bool AnyVault() { return Discover().Count > 0; }

        public static Session Create(string password)
        {
            Session s = new Session();
            try
            {
                byte[] master = Rand.Bytes(32), salt = Rand.Bytes(32);
                KeyFile key = KeyFile.Make(KeyFile.Stretch(password, salt, KeyFile.Cost, 8, 1), salt, 1, master);
                s.Stores.Add(Store.Create(new Volume(Volume.RootOf(Places.ProfileBase)), key, master));
                return s;
            }
            catch { s.Dispose(); throw; }
        }

        // 密码不对返回 null。
        public static Session Unlock(string password)
        {
            Dictionary<string, byte[]> cache = new Dictionary<string, byte[]>();
            List<Found> all = Discover();
            Dictionary<string, uint> newest = new Dictionary<string, uint>();
            foreach (Found f in all)
            {
                uint g;
                if (!newest.TryGetValue(f.Key.KeyId, out g) || f.Key.PasswordGen > g) newest[f.Key.KeyId] = f.Key.PasswordGen;
            }

            Session s = new Session();
            HbException first = null;
            try
            {
                foreach (Found f in all)
                {
                    // 改密码时没插着的移动硬盘还是旧密码。同一个保险箱以最新的密码为准，旧密码不再有效。
                    if (f.Key.PasswordGen < newest[f.Key.KeyId]) continue;
                    byte[] master = f.Key.Open(password, cache);
                    if (master == null) continue;
                    foreach (Found g in all)
                    {
                        if (g.Key.KeyId != f.Key.KeyId || s.Stores.Any(x => x.Dir == g.Dir)) continue;
                        try { s.Attach(g, f.Key, (byte[])master.Clone()); }
                        catch (HbException e)
                        {
                            if (first == null) first = e;
                            string line = g.Volume.TrimEnd('\\') + " 盘上的保险箱没能打开：" + e.Message;
                            if (!s.Problems.Contains(line)) s.Problems.Add(line);
                        }
                    }
                    Array.Clear(master, 0, master.Length);
                }
                if (s.Stores.Count > 0) return s;
                s.Dispose();
                if (first != null) throw first;
                return null;
            }
            catch { s.Dispose(); throw; }
            finally { foreach (byte[] k in cache.Values) Array.Clear(k, 0, k.Length); }
        }

        void Attach(Found f, KeyFile current, byte[] master)
        {
            Store st = new Store(new Volume(f.Volume), f.Dir, current, master);
            try
            {
                st.Load();
                if (f.Key.PasswordGen != current.PasswordGen) current.Save(f.Dir);
            }
            catch { st.Dispose(); throw; }
            Stores.Add(st);
        }

        // 要隐藏的东西在哪个分区，就用哪个分区的保险箱，这样搬动只是改名，不用跨盘复制。
        Store StoreOn(string volumeRoot)
        {
            foreach (Store s in Stores)
                if (string.Equals(s.Volume.Root, volumeRoot, StringComparison.OrdinalIgnoreCase)) return s;
            Volume v = new Volume(volumeRoot);
            if (FirstUse != null) FirstUse(v);
            Store made = Store.Create(v, Stores[0].Key, (byte[])Stores[0].Master.Clone());
            Stores.Add(made);
            return made;
        }

        public bool CheckPassword(string password)
        {
            return Stores[0].Key.Open(password, new Dictionary<string, byte[]>()) != null;
        }

        // 只需要重新加密主密钥，文件内容不用动，所以很快。
        // 第一个保险箱没改成就整个报错，旧密码照旧；之后的某个没改成，返回它所在的磁盘。
        public List<string> ChangePassword(string password)
        {
            List<string> failed = new List<string>();
            byte[] salt = Rand.Bytes(32);
            byte[] kek = KeyFile.Stretch(password, salt, KeyFile.Cost, 8, 1);
            try
            {
                for (int i = 0; i < Stores.Count; i++)
                {
                    Store s = Stores[i];
                    KeyFile k = KeyFile.Make(kek, salt, s.Key.PasswordGen + 1, s.Master);
                    try { k.Save(s.Dir); s.Key = k; }
                    catch (HbException)
                    {
                        if (i == 0) throw;
                        failed.Add(s.Volume.Root.TrimEnd('\\'));
                    }
                }
            }
            finally { Array.Clear(kek, 0, kek.Length); }
            return failed;
        }

        // 不再使用隐匣：删掉所有（空的）保险箱。
        public void Destroy()
        {
            if (Items.Count > 0) throw new HbException("还有隐藏的项目，请先全部取消隐藏。");
            foreach (Store s in Stores.ToList()) { s.Destroy(); s.Dispose(); Stores.Remove(s); }
        }

        public void Dispose()
        {
            foreach (Store s in Stores) s.Dispose();
            Stores.Clear();
        }
    }
}
