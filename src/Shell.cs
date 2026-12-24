// 和资源管理器打交道：选择文件、打开文件夹、让窗口离开、查占用、右键菜单。
// 这些都是辅助功能，哪一项失败都不影响隐藏和还原，所以出错就跳过。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace HideBox
{
    internal static class Shell
    {
        // ---------- 选择文件夹 / 文件 ----------

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class FileOpenDialog { }

        [ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr specs);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetResult(out IShellItem item);
            void AddPlace(IShellItem item, int place);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string ext);
            void Close(int result);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
            void GetResults(out IShellItemArray items);
            void GetSelectedItems(out IShellItemArray items);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr ctx, ref Guid handler, ref Guid iid, out IntPtr result);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }

        [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemArray
        {
            void BindToHandler(IntPtr ctx, ref Guid handler, ref Guid iid, out IntPtr result);
            void GetPropertyStore(int flags, ref Guid iid, out IntPtr store);
            void GetPropertyDescriptionList(IntPtr key, ref Guid iid, out IntPtr list);
            void GetAttributes(int flags, uint mask, out uint attributes);
            void GetCount(out uint count);
            void GetItemAt(uint index, out IShellItem item);
            void EnumItems(out IntPtr items);
        }

        // 取消返回空列表。
        public static List<string> Pick(IntPtr owner, bool folders)
        {
            List<string> r = new List<string>();
            IFileOpenDialog d = (IFileOpenDialog)new FileOpenDialog();
            try
            {
                uint o;
                d.GetOptions(out o);
                // 只要磁盘上的、可多选、必须存在；不留在“最近使用”里；选中快捷方式时就是它自己
                o |= 0x40 | 0x200 | 0x800 | 0x1000 | 0x2000000 | 0x100000;
                if (folders) o |= 0x20;
                d.SetOptions(o);
                d.SetTitle(folders ? "选择要隐藏的文件夹" : "选择要隐藏的文件");
                d.SetOkButtonLabel("选择");
                if (d.Show(owner) != 0) return r;
                IShellItemArray items;
                d.GetResults(out items);
                uint n;
                items.GetCount(out n);
                for (uint i = 0; i < n; i++)
                {
                    IShellItem item; string path;
                    items.GetItemAt(i, out item);
                    item.GetDisplayName(0x80058000, out path);
                    r.Add(path);
                }
                return r;
            }
            finally { Marshal.FinalReleaseComObject(d); }
        }

        // ---------- 打开 ----------

        // 会直接运行的文件类型：只在文件夹里选中它，不替用户启动。
        static readonly HashSet<string> runnable = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".com", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".hta", ".msi", ".msp", ".scr", ".cpl", ".reg", ".jar", ".lnk", ".url", ".pif"
        };

        // 在原位置打开：文件夹用资源管理器，文件用它平时的程序。
        public static void Launch(string path, bool dir)
        {
            if (dir) { Explorer("\"" + path + "\""); return; }
            if (runnable.Contains(Path.GetExtension(path))) { Select(path); return; }
            try
            {
                ProcessStartInfo i = new ProcessStartInfo(path);
                i.UseShellExecute = true;
                i.WorkingDirectory = Fs.Parent(path);
                Process.Start(i);
            }
            catch (Exception) { Select(path); }     // 没有关联的程序
        }

        public static void Select(string path) { Explorer("/select,\"" + path + "\""); }

        static void Explorer(string args)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = false }); }
            catch (Exception) { }
        }

        public static void Browse(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception) { }
        }

        // 通知资源管理器刷新。
        public static void Changed(string path)
        {
            try { Native.SHChangeNotify(0x1000, 0x0005, Fs.Parent(path), null); }   // SHCNE_UPDATEDIR, SHCNF_PATHW
            catch (Exception) { }
        }

        // ---------- 让资源管理器离开 ----------

        // 正停在这个文件夹（或它里面）的资源管理器窗口，退到上一级，免得占用着不让改名。
        public static void LeaveFolder(string path)
        {
            bool moved = false;
            Thread t = new Thread(delegate () { try { moved = NavigateAway(path); } catch (Exception) { } });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            t.Join(3000);       // 资源管理器卡住时不陪它等
            if (moved) Thread.Sleep(400);
        }

        static bool NavigateAway(string path)
        {
            bool moved = false;
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true));
            object windows = Call(shell, "Windows");
            int n = (int)Get(windows, "Count");
            for (int i = 0; i < n; i++)
            {
                try
                {
                    object w = Call(windows, "Item", i);
                    if (w == null) continue;
                    string at = (string)Get(Get(Get(Get(w, "Document"), "Folder"), "Self"), "Path");
                    if (!Fs.Within(at, path)) continue;
                    Call(w, "Navigate2", Fs.Parent(path));
                    moved = true;
                }
                catch (Exception) { }       // 不是普通文件夹窗口
            }
            return moved;
        }

        static object Get(object o, string name) { return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null); }
        static object Call(object o, string name, params object[] args) { return o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args); }

        // ---------- 谁占用着 ----------

        // 返回占用着 path（或它里面的文件）的程序名字，查不到返回空列表。
        public static List<string> WhoUses(string path)
        {
            List<string> r = new List<string>();
            try
            {
                List<string> files = new List<string>();
                Collect(path, files);
                if (files.Count == 0) return r;
                uint session;
                if (Native.RmStartSession(out session, 0, new StringBuilder(64)) != 0) return r;
                try
                {
                    if (Native.RmRegisterResources(session, (uint)files.Count, files.ToArray(), 0, IntPtr.Zero, 0, null) != 0) return r;
                    uint needed, count = 32, reasons = 0;
                    Native.RmProcessInfo[] info = new Native.RmProcessInfo[count];
                    int e = Native.RmGetList(session, out needed, ref count, info, ref reasons);
                    if (e == 234)       // ERROR_MORE_DATA
                    {
                        count = needed;
                        info = new Native.RmProcessInfo[count];
                        e = Native.RmGetList(session, out needed, ref count, info, ref reasons);
                    }
                    if (e != 0) return r;
                    int me = Process.GetCurrentProcess().Id;
                    for (int i = 0; i < count; i++)
                        if (info[i].ProcessId != me && !string.IsNullOrEmpty(info[i].AppName) && !r.Contains(info[i].AppName)) r.Add(info[i].AppName);
                }
                finally { Native.RmEndSession(session); }
            }
            catch (Exception) { }
            return r;
        }

        static void Collect(string path, List<string> files)
        {
            if (files.Count >= 500 || !Fs.Exists(path)) return;
            if (!Fs.IsDir(path)) { files.Add(path); return; }
            foreach (FindEntry f in Fs.List(path)) if (!f.IsLink) Collect(Fs.Join(path, f.Name), files);
        }

        // ---------- “最近使用” ----------

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLink        // 只用到第一个方法，后面的不必声明
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, IntPtr findData, uint flags);
        }

        // 开始菜单和“最近使用”里指向这个位置的快捷方式：隐藏后已经失效，却会暴露名字，所以删掉。
        // 只处理“最近使用”文件夹里的 .lnk，其他地方的快捷方式一律不动。
        public static void ForgetRecent(string path)
        {
            Thread t = new Thread(delegate ()
            {
                try
                {
                    string dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
                    if (string.IsNullOrEmpty(dir)) return;
                    foreach (string lnk in Directory.GetFiles(dir, "*.lnk"))
                    {
                        try { if (Fs.Within(TargetOf(lnk), path)) File.Delete(lnk); }
                        catch (Exception) { }
                    }
                }
                catch (Exception) { }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        static string TargetOf(string lnk)
        {
            object o = new ShellLink();
            try
            {
                ((IPersistFile)o).Load(lnk, 0);
                StringBuilder sb = new StringBuilder(1024);
                ((IShellLink)o).GetPath(sb, sb.Capacity, IntPtr.Zero, 4);       // SLGP_RAWPATH：只读出来，不去磁盘上找
                return Environment.ExpandEnvironmentVariables(sb.ToString());
            }
            finally { Marshal.FinalReleaseComObject(o); }
        }

        // ---------- 右键菜单 ----------

        const string Classes = @"Software\Classes\", Verb = @"\shell\HideBox";

        static readonly string[][] verbs =
        {
            new[] { "*", "用隐匣隐藏", "/hide \"%1\"" },
            new[] { "Directory", "用隐匣隐藏", "/hide \"%1\"" },
            new[] { @"Directory\Background", "打开这里隐藏的项目", "/show \"%V\"" }
        };

        static string Command(string args) { return "\"" + Assembly.GetExecutingAssembly().Location + "\" " + args; }

        public static bool MenuInstalled
        {
            get
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Classes + "Directory" + Verb)) return k != null;
            }
        }

        // 只写当前用户自己的注册表，不需要管理员权限。
        public static void SetMenu(bool on)
        {
            foreach (string[] v in verbs)
            {
                string key = Classes + v[0] + Verb;
                if (!on) { Registry.CurrentUser.DeleteSubKeyTree(key, false); continue; }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(key))
                {
                    k.SetValue(null, v[1]);
                    k.SetValue("Icon", "\"" + Assembly.GetExecutingAssembly().Location + "\"");
                    using (RegistryKey c = k.CreateSubKey("command")) c.SetValue(null, Command(v[2]));
                }
            }
        }

        // 程序换了位置之后，把右键菜单里的路径改过来。
        public static void RepairMenu()
        {
            try
            {
                if (!MenuInstalled) return;
                using (RegistryKey c = Registry.CurrentUser.OpenSubKey(Classes + verbs[1][0] + Verb + @"\command"))
                    if (c == null || (string)c.GetValue(null) != Command(verbs[1][2])) SetMenu(true);
            }
            catch (Exception) { }
        }
    }
}
