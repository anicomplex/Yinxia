// 测试用的挂钩。正式运行时这些字段都是 null，不起任何作用。
// 崩溃测试会在每一次改动磁盘之前“断电”，以此证明任意时刻中断都不会丢文件。
using System;
using System.Collections.Generic;

namespace HideBox
{
    internal static class Fault
    {
        public static Action<string> Hook = null;
        public static Func<string, bool> FakeLink = null;      // 把某个目录假装成目录联接
        public static Func<string, bool> RefuseMove = null;    // 假装某个路径正被占用，不让改名
        public static bool KeepListing = false;                 // 不去掉保险箱的“列目录”权限：Wine 打不开没有这个权限的文件夹，Windows 可以
        public static Func<string, List<KeyValuePair<string, long>>> Streams = null;    // 测试环境没有“列出附加数据流”的功能时用来代替

        public static void At(string step)
        {
            Action<string> h = Hook;
            if (h != null) h(step);
        }
    }
}
