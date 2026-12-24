// 程序入口：加载内嵌的界面库、保证只开一个窗口、处理命令行。
//
//   HideBox.exe                     打开主窗口
//   HideBox.exe <文件或文件夹> ...    隐藏它们（把文件拖到程序图标上也是这样）
//   HideBox.exe /hide "路径"         同上，右键菜单用
//   HideBox.exe /show "文件夹"       打开这个文件夹里隐藏的项目，右键菜单用
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace HideBox
{
    internal static class Program
    {
        static readonly Dictionary<string, Assembly> loaded = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        [STAThread]
        static int Main(string[] args)
        {
            // 界面库打包在 exe 里面，用到时从资源中加载。同一个库只能加载一次，否则类型对不上。
            AppDomain.CurrentDomain.AssemblyResolve += delegate (object s, ResolveEventArgs e)
            {
                string name = new AssemblyName(e.Name).Name;
                lock (loaded)
                {
                    Assembly a;
                    if (loaded.TryGetValue(name, out a)) return a;
                    byte[] b = Resource(name + ".dll");
                    if (b == null) return null;
                    return loaded[name] = Assembly.Load(b);
                }
            };
            return Run(args);
        }

        public static byte[] Resource(string name)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (s == null) return null;
                byte[] b = new byte[s.Length];
                for (int at = 0; at < b.Length;)
                {
                    int n = s.Read(b, at, b.Length - at);
                    if (n <= 0) return null;
                    at += n;
                }
                return b;
            }
        }

        // 不能内联：这个方法里用到的类型在界面库中，必须等上面的加载函数装好之后才能碰。
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Run(string[] args)
        {
            List<string> asks = Parse(args, Environment.CommandLine);
            string id = "HideBox-" + WindowsIdentity.GetCurrent().User.Value;
            bool first;
            using (Mutex only = new Mutex(true, @"Local\" + id, out first))
            {
                if (!first) { Forward(id, asks); return 0; }

                AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e) { Crash(e.ExceptionObject as Exception); };
                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                app.DispatcherUnhandledException += delegate (object s, DispatcherUnhandledExceptionEventArgs e) { e.Handled = true; Crash(e.Exception); };
                MainWindow w = new MainWindow(app, asks);
                Listen(id, w);
                return app.Run(w.Window);
            }
        }

        static void Crash(Exception e)
        {
            MessageBox.Show("隐匣遇到了意外错误。隐藏的文件都还在，重新启动隐匣就能继续。\n\n" + e, "隐匣", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        // 请求的格式：第一个字是 H（隐藏）或 S（打开这里的），后面是路径。
        static List<string> Parse(string[] args, string raw)
        {
            List<string> r = new List<string>();
            if (args.Length == 0) return r;
            // 右键菜单传来的 "D:\" 会被系统解析成 D:" ，所以这两种情况从原始命令行里取。
            foreach (string s in new[] { "/hide ", "/show " })
            {
                int i = raw.IndexOf(" " + s, StringComparison.OrdinalIgnoreCase);
                if (i < 0 || !args[0].Equals(s.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                string path = raw.Substring(i + s.Length + 1).Trim().Trim('"');
                if (path.Length > 0) r.Add((s == "/hide " ? "H" : "S") + path);
                return r;
            }
            foreach (string a in args) if (a.Length > 0 && a[0] != '/') r.Add("H" + Path.GetFullPath(a));
            return r;
        }

        // 已经开着一个窗口：把请求交给它，自己退出。
        static void Forward(string id, List<string> asks)
        {
            try
            {
                Native.AllowSetForegroundWindow(-1);
                using (NamedPipeClientStream p = new NamedPipeClientStream(".", id, PipeDirection.Out))
                {
                    p.Connect(8000);
                    byte[] b = Encoding.UTF8.GetBytes(string.Join("\n", asks.ToArray()));
                    p.Write(b, 0, b.Length);
                    p.Flush();
                }
            }
            catch (TimeoutException) { }
            catch (IOException) { }
        }

        static void Listen(string id, MainWindow w)
        {
            Thread t = new Thread(delegate ()
            {
                while (true)
                {
                    try
                    {
                        using (NamedPipeServerStream p = new NamedPipeServerStream(id, PipeDirection.In))
                        {
                            p.WaitForConnection();
                            string text;
                            using (StreamReader r = new StreamReader(p, Encoding.UTF8)) text = r.ReadToEnd();
                            List<string> asks = new List<string>(text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries));
                            w.Window.Dispatcher.BeginInvoke(new Action(delegate { w.Receive(asks); }));
                        }
                    }
                    catch (IOException) { Thread.Sleep(200); }     // 对方中途断开
                }
            });
            t.IsBackground = true;
            t.Start();
        }
    }
}
