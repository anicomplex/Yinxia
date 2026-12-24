# 像用户那样把 HideBox.exe 完整操作一遍，每一步截图。由 windows.ps1 调用。
# 点按钮、填密码走 Windows 的 UI 自动化接口，和读屏软件用的是同一套。
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes, PresentationCore
Add-Type -ReferencedAssemblies System.Drawing @"
using System; using System.Collections.Generic; using System.Diagnostics; using System.Drawing; using System.Drawing.Imaging; using System.Runtime.InteropServices; using System.Text;
public static class Win
{
    delegate bool Each(IntPtr h, IntPtr l);
    [DllImport("user32")] static extern bool EnumWindows(Each e, IntPtr l);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32")] public static extern IntPtr SendMessageTimeoutW(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);
    public static IntPtr[] Of(int pid)
    {
        List<IntPtr> r = new List<IntPtr>();
        EnumWindows(delegate (IntPtr h, IntPtr l) { int p; GetWindowThreadProcessId(h, out p); if (p == pid) r.Add(h); return true; }, IntPtr.Zero);
        return r.ToArray();
    }
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32")] static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    // 在标题是 title 的系统对话框里按“确定”（打印窗口里它叫“打印”）
    public static bool Ok(string title, bool press)
    {
        bool found = false;
        EnumWindows(delegate (IntPtr h, IntPtr l)
        {
            StringBuilder s = new StringBuilder(200); GetWindowTextW(h, s, 200);
            if (!IsWindowVisible(h) || s.ToString() != title) return true;
            found = true; if (press) PostMessageW(h, 0x111, (IntPtr)1, IntPtr.Zero);
            return false;
        }, IntPtr.Zero);
        return found;
    }
    [DllImport("user32")] static extern bool EnumChildWindows(IntPtr h, Each e, IntPtr l);
    [DllImport("user32")] static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageW(IntPtr h, uint msg, IntPtr w, string l);
    // 在标题是 title 的选择窗口里填上名字。输入框的编号：选文件夹时是 1152，选文件时是 1148
    public static bool Fill(string title, string text)
    {
        bool done = false;
        EnumWindows(delegate (IntPtr h, IntPtr l)
        {
            StringBuilder s = new StringBuilder(200); GetWindowTextW(h, s, 200);
            if (IsWindowVisible(h) && s.ToString() == title) EnumChildWindows(h, delegate (IntPtr c, IntPtr m)
            {
                StringBuilder k = new StringBuilder(50); GetClassNameW(c, k, 50); int id = GetDlgCtrlID(c);
                if (k.ToString() != "Edit" || !IsWindowVisible(c) || (id != 1152 && id != 1148)) return true;
                SendMessageW(c, 0xC, IntPtr.Zero, text); done = true;
                return false;
            }, IntPtr.Zero);
            return !done;
        }, IntPtr.Zero);
        return done;
    }
    [StructLayout(LayoutKind.Sequential)] struct HighContrast { public int Size, Flags; public IntPtr Scheme; }
    [DllImport("user32")] static extern bool SystemParametersInfoW(uint what, uint n, ref HighContrast c, uint how);
    [DllImport("user32")] static extern bool SystemParametersInfoW(uint what, uint n, IntPtr v, uint how);
    public static bool Contrast(bool on) { HighContrast c = new HighContrast(); c.Size = Marshal.SizeOf(c); c.Flags = on ? 1 : 0; return SystemParametersInfoW(0x43, (uint)c.Size, ref c, 2); }
    [DllImport("user32")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] static extern void mouse_event(uint flags, int x, int y, int data, IntPtr extra);
    public static void Mouse(int x, int y, uint flags) { SetCursorPos(x, y); mouse_event(flags, 0, 0, 0, IntPtr.Zero); }     // 1 移动，2 按下，4 松开
    [DllImport("user32")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int height, bool paint);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
    // 一直放在最上面，或者恢复平常。机器自己弹出来的窗口就挡不住它了
    public static bool Top(IntPtr h, bool on) { return SetWindowPos(h, (IntPtr)(on ? -1 : -2), 0, 0, 0, 0, 0x13); }
    [StructLayout(LayoutKind.Sequential)] struct Box { public int Left, Top, Right, Bottom; public Rectangle All { get { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } } }
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out Box r);
    [DllImport("user32")] static extern bool SystemParametersInfoW(uint what, uint n, out Box r, uint how);
    // 窗口的位置，以及屏幕上除了任务栏以外能用的区域
    public static Rectangle[] Place(IntPtr h) { Box a, b; GetWindowRect(h, out a); SystemParametersInfoW(0x30, 0, out b, 0); return new[] { a.All, b.All }; }
    [DllImport("user32")] static extern int ChangeDisplaySettingsW(byte[] mode, uint flags);
    // 临时换屏幕分辨率，返回 0 表示成功。宽是 0 时恢复原来的
    public static int Resize(int w, int h)
    {
        if (w == 0) return ChangeDisplaySettingsW(null, 0);
        byte[] m = new byte[220];       // DEVMODEW
        BitConverter.GetBytes((short)m.Length).CopyTo(m, 68); BitConverter.GetBytes(0x180000).CopyTo(m, 72);        // 只说明了宽和高
        BitConverter.GetBytes(w).CopyTo(m, 172); BitConverter.GetBytes(h).CopyTo(m, 176);
        return ChangeDisplaySettingsW(m, 0);
    }
    public static bool Animation(bool on) { return SystemParametersInfoW(0x1043, 0, (IntPtr)(on ? 1 : 0), 2); }
    // 在 ms 毫秒里不停地截下屏幕中间一块，返回画面每次变化的时间
    public static int[] Frames(int x, int y, int w, int h, int ms)
    {
        List<int> at = new List<int>(); int last = 0; int[] p = new int[w * h]; Stopwatch t = Stopwatch.StartNew();
        using (Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppRgb)) using (Graphics g = Graphics.FromImage(b))
            while (t.ElapsedMilliseconds < ms)
            {
                g.CopyFromScreen(x, y, 0, 0, b.Size);
                BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, b.PixelFormat);
                Marshal.Copy(d.Scan0, p, 0, p.Length); b.UnlockBits(d);
                int sum = 17; foreach (int v in p) sum = unchecked(sum * 31 + v);
                if (sum != last) { at.Add((int)t.ElapsedMilliseconds); last = sum; }
            }
        return at.ToArray();
    }
}
"@
$AE = [System.Windows.Automation.AutomationElement]; $Scope = [System.Windows.Automation.TreeScope]; $shots = 0
$docs = [Environment]::GetFolderPath('MyDocuments'); $album = "$docs\私人相册"; $video = 'D:\影视'; $scene = "$docs\家庭账本"
$alarm = 'Alarm pass 7'

function Shot($name) {
    $script:shots++; $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $i = New-Object System.Drawing.Bitmap $b.Width, $b.Height; $g = [System.Drawing.Graphics]::FromImage($i)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size); $i.Save(('{0}\shots\{1:00}-{2}.png' -f $Out, $script:shots, $name)); $g.Dispose(); $i.Dispose()
}
function Wait-For($what, $sec, [scriptblock]$test) {
    $t = Get-Date
    while ($true) {
        try { $r = & $test } catch { $r = $null }      # 界面正在变化，控件刚好没了
        if ($r) { return $r }
        if (((Get-Date) - $t).TotalSeconds -gt $sec) { throw "等了 $sec 秒还没有：$what" }
        Start-Sleep -Milliseconds 100
    }
}
# 程序当前显示着的所有控件（菜单是单独的窗口，也算在内），按从上到下的顺序。$all：滚动到外面的也要
function Elements($prop, $value, [switch]$all) {
    $mine = New-Object System.Windows.Automation.PropertyCondition $AE::ProcessIdProperty, $app.Id
    $want = New-Object System.Windows.Automation.PropertyCondition $prop, $value
    foreach ($w in $AE::RootElement.FindAll($Scope::Children, $mine)) { foreach ($e in $w.FindAll($Scope::Descendants, $want)) { if ($all -or -not $e.Current.IsOffscreen) { $e } } }
}
function Named($name, $sec = 20) { Wait-For "界面上的「$name」" $sec { @(Elements $AE::NameProperty $name | Where-Object { $_.Current.IsEnabled })[0] } }
function Id($id, $sec = 20) { Wait-For "控件 $id" $sec { @(Elements $AE::AutomationIdProperty $id | Where-Object { $_.Current.IsEnabled })[0] } }
# 设置页上的控件，可能要滚动才看得到
function Reach($id) {
    Wait-For "设置页上的 $id" 20 { $e = @(Elements $AE::AutomationIdProperty $id -all | Where-Object { $_.Current.IsEnabled })[0]; if ($e) { $e.SetFocus(); if (-not $e.Current.IsOffscreen) { $e } } }
}
function Press($e) { $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Choose($e) { $e.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
function Toggle($e) { $e.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() }
function Enter($id, $text) { (Id $id).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($text) }
# 点对话框底部的按钮
function Answer($text) { Press (Wait-For "对话框里的「$text」" 60 { @(Elements $AE::NameProperty $text | Where-Object { $_.Current.IsEnabled -and $_.Current.AutomationId -match '^(Card|Sheet)\d$' })[0] }) }
function Texts { (Elements $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::Text) | ForEach-Object { $_.Current.Name }) -join ' | ' }
function Says($text, $sec = 20) { Wait-For "界面上出现「$text」" $sec { (Texts).Contains($text) } | Out-Null; Write-Host "  对：显示了「$text」" }
# 列表里某一项的按钮：0 是主按钮，1 是「…」
function RowButton($name, $which) {
    Wait-For "列表里的「$name」" 20 {
        $rows = @(Elements $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::Text) | Where-Object { $_.Current.Name -in '私人相册', '影视', '家庭账本', '拖进来的文件夹', '选的文件夹', '选的文件一.txt', '选的文件二.txt' } | ForEach-Object { $_.Current.Name } | Select-Object -Unique)
        $buttons = @(if ($which) { Elements $AE::NameProperty '更多操作' } else { Elements $AE::AutomationIdProperty 'Main' })
        $i = [Array]::IndexOf($rows, $name); if ($i -ge 0 -and $buttons.Count -eq $rows.Count) { $buttons[$i] }
    }
}
function Start-App($arguments) { $a = @{ FilePath = "$bin\HideBox.exe"; PassThru = $true }; if ($arguments) { $a.ArgumentList = $arguments }; Start-Process @a }
function Open-App($exe = "$bin\HideBox.exe", $ready = 'Pass1') {
    $t = Get-Date; $script:app = Start-Process $exe -PassThru
    Wait-For '窗口' 60 { $app.Refresh(); $app.MainWindowHandle -ne 0 } | Out-Null; $a = ((Get-Date) - $t).TotalSeconds
    Id $ready 60 | Out-Null; $b = ((Get-Date) - $t).TotalSeconds
    Write-Host ('  启动：{0:0.0} 秒出现窗口，{1:0.0} 秒可以操作，处理器用时 {2:0.0} 秒' -f $a, $b, $app.TotalProcessorTime.TotalSeconds)
}
# 像点窗口右上角的叉那样关闭
function Close-App { $app.Refresh(); [void]$app.CloseMainWindow(); if (-not $app.WaitForExit(60000)) { throw '关闭窗口以后，程序没有退出' } }
function Try-Password($pw) { Enter 'Pass1' $pw; Press (Id 'LockButton') }
function Unlock($pw) { Try-Password $pw; Id 'SettingsButton' | Out-Null }
function Lock { Press (Id 'LockNowButton'); Id 'Pass1' | Out-Null }
function Digest($dir) { (Get-ChildItem -LiteralPath $dir -Recurse -Force -File | Sort-Object FullName | ForEach-Object { $_.FullName + ' ' + (Get-FileHash -LiteralPath $_.FullName).Hash }) -join "`n" }
function Must($ok, $what) { if (-not $ok) { throw "不对：$what" }; Write-Host "  对：$what" }
function Fits($when) {
    $app.Refresh(); $w, $a = [Win]::Place($app.MainWindowHandle)
    Must $a.Contains($w) "${when}，窗口整个在屏幕上（窗口 $($w.Width)×$($w.Height)，左上角 $($w.X),$($w.Y)；屏幕能用 $($a.Width)×$($a.Height)）"
}
function Timed($what, [scriptblock]$body) { $t = Get-Date; & $body; Write-Host "  $what 用了 $([Math]::Round(((Get-Date) - $t).TotalSeconds, 1)) 秒" }
# 做一个动作，看动画顺不顺：这段时间里画面变了几次，最长停顿多久
function Smooth($what, [scriptblock]$body, $ms = 700) {
    $r = (Get-Process -Id $app.Id | ForEach-Object { $AE::FromHandle($_.MainWindowHandle).Current.BoundingRectangle }); & $body
    $f = [Win]::Frames([int]($r.X + $r.Width / 2 - 160), [int]($r.Y + $r.Height / 2 - 100), 320, 200, $ms); $gap = 0
    for ($i = 2; $i -lt $f.Count; $i++) { $gap = [Math]::Max($gap, $f[$i] - $f[$i - 1]) }
    Write-Host "  动画「$what」：$($f.Count) 帧，从 $(if ($f.Count -gt 1) { $f[1] }) 到 $($f[-1]) 毫秒，最长间隔 $gap 毫秒"
}
# 等一项操作彻底做完：进度窗口关了，列表里这一项的按钮变成 $action
function Settled($name, $action) { Wait-For "「$name」变成可以「$action」" 90 { -not @(Elements $AE::AutomationIdProperty 'WorkBar').Count -and (RowButton $name 0).Current.Name -eq $action } | Out-Null }
function Gone($path) { Wait-For "「$path」消失" 60 { -not (Test-Path -LiteralPath $path) } | Out-Null }
function Hidden($path) { Gone $path; Settled (Split-Path $path -Leaf) '打开' }
function Back($path) { Wait-For "「$path」出现" 60 { Test-Path -LiteralPath $path } | Out-Null; Settled (Split-Path $path -Leaf) '重新隐藏' }
function PutBack($path, [switch]$photo) {
    $n = Split-Path $path -Leaf; Press (RowButton $n 1); $m = Named '永久放回原处'; if ($photo) { Start-Sleep 1; Shot '更多菜单' }
    Press $m; Answer '放回原处'; Wait-For "「$path」放回" 60 { (Test-Path -LiteralPath $path) -and -not @(Elements $AE::NameProperty $n | Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Text }).Count } | Out-Null
}
# 点添加按钮，在系统的选择窗口里依次填 $texts，每填一次按一下「选择」
function Pick($button, $title, [string[]]$texts) {
    Press (Id $button)
    foreach ($name in $texts) { Wait-For '选择窗口' 30 { [Win]::Fill($title, $name) } | Out-Null; Start-Sleep 1; Shot '选择窗口'; [void][Win]::Ok($title, $true); Start-Sleep 2 }
    if ([Win]::Ok($title, $true)) { Start-Sleep 1 }      # 填文件夹的完整路径时，第一下「选择」只是进到里面，再按一下才是选它
}
# 从外面找，返回哪个工具找到了什么
function Outside {
    $ErrorActionPreference = 'Continue'; $7z = 'C:\Program Files\7-Zip\7z.exe'; $see = @{}
    $see['dir'] = cmd /c "chcp 65001 >nul & dir /a /s /b $docs & dir /a /b D:\ & dir /a /s /b D:\影视 & dir /a /s /b D:\.hbx & dir /a /s /b $env:LOCALAPPDATA\.hbx" 2>$null
    $see['列目录'] = Get-ChildItem $docs, 'D:\', $video, 'D:\.hbx', "$env:LOCALAPPDATA\.hbx" -Recurse -Depth 3 -Force -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }
    & $7z a -mx0 -bso0 -bse0 -bsp0 "$Out\out.7z" $docs $video 'D:\.hbx' "$env:LOCALAPPDATA\.hbx" 2>$null | Out-Null
    $see['7-Zip'] = & $7z l -sccUTF-8 "$Out\out.7z" 2>$null; Remove-Item "$Out\out.7z" -ErrorAction SilentlyContinue
    foreach ($tool in $see.Keys) { foreach ($n in '私人相册', '日记.txt', '2024 旅行', '影视', '毕业录像') { if (($see[$tool] -join "`n").Contains($n)) { "${tool}:$n" } } }
}

try {
    New-Item -ItemType Directory -Force "$album\2024 旅行", $video | Out-Null
    'SECRET-MARKER 今天的秘密' | Set-Content "$album\日记.txt" -Encoding UTF8
    $r = New-Object Random 7
    1..8 | ForEach-Object { $b = New-Object byte[] 300000; $r.NextBytes($b); [IO.File]::WriteAllBytes("$album\2024 旅行\IMG_100$_.jpg", $b) }
    $b = New-Object byte[] 50MB; $r.NextBytes($b); [IO.File]::WriteAllBytes("$video\毕业录像.mp4", $b)
    $want1 = Digest $album; $want2 = Digest $video
    $d = Get-MpComputerStatus -ErrorAction SilentlyContinue; Write-Host "Defender 实时保护：$($d.RealTimeProtectionEnabled)，病毒库 $($d.AntivirusSignatureVersion)（$($d.AntivirusSignatureLastUpdated)）"
    $ErrorActionPreference = 'Continue'; $scan = & "$env:ProgramFiles\Windows Defender\MpCmdRun.exe" -Scan -ScanType 3 -File "$bin\HideBox.exe" -DisableRemediation 2>&1; $ErrorActionPreference = 'Stop'
    Write-Host "Defender 扫描 HideBox.exe：退出码 $LASTEXITCODE，$($scan -join ' ')"
    # Windows 11 的机器上，首次登录的隐私设置页会盖住整个屏幕
    Get-Process WWAHost, CloudExperienceHost*, UserOOBEBroker -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "关掉 $($_.Name)"; Stop-Process $_ -Force }; Start-Sleep 2
    Get-Process StartMenuExperienceHost -ErrorAction SilentlyContinue | Stop-Process -Force      # 随后自己弹出来的「开始」菜单
    Write-Host "屏幕 $([System.Windows.Forms.Screen]::PrimaryScreen.Bounds)，显卡加速级别 $([System.Windows.Media.RenderCapability]::Tier -shr 16)（0 是全靠处理器画）"
    [void][Win]::Animation($true)       # 服务器版默认关着系统的动画效果
    # 一台直接打印成文件的打印机
    $paper = "$Out\card.pdf"; $printer = $false
    try { Start-Service Spooler; Add-PrinterPort -Name $paper; Add-Printer -Name 'HB test' -DriverName 'Microsoft Print To PDF' -PortName $paper; (New-Object -ComObject WScript.Network).SetDefaultPrinter('HB test'); $printer = $true }
    catch { Write-Host "没有能用的虚拟打印机，跳过打印：$_" }
    $found = @(Outside); Must ($found.Count -eq 15) "隐藏之前，三种工具都能找到五个名字（共 $($found.Count) 处）"

    Write-Host '--- 启动'
    Open-App; Write-Host "  内存 $([int]((Get-Process -Id $app.Id).WorkingSet64 / 1MB)) MB"; $app.Kill(); $app.WaitForExit()
    Open-App "$bin\HideBox-csc5.exe"; Shot '自带编译器编译的'; $app.Kill(); $app.WaitForExit()
    Open-App; Start-Sleep 1; Shot '设置密码'; Fits '平常的屏幕'
    # 背景动画太费处理器的话，几秒后会自己停下
    foreach ($when in '刚开始', '几秒以后') {
        $app.Refresh(); $t = $app.TotalProcessorTime; Start-Sleep 4; $app.Refresh()
        Write-Host ('  停在锁定页，{0}：处理器占用一个核心的 {1:0}%' -f $when, (($app.TotalProcessorTime - $t).TotalSeconds * 25)); Start-Sleep 4
    }

    Write-Host '--- 生成密码、复制、打印、提示'
    Smooth '打开生成器' { Press (Id 'MakeLink') }; Id 'MakeAgain' | Out-Null; Start-Sleep 1; Shot '生成密码'
    $first = (Id 'MadeText').Current.Name; Press (Id 'MakeAgain'); Start-Sleep 1; $second = (Id 'MadeText').Current.Name
    Must ($first -ne $second -and $first -match '^[a-z]+(-[a-z]+){3}-\d\d$') "换一个：$first → $second"
    Choose (Id 'KindRandom'); Start-Sleep 1; $third = (Id 'MadeText').Current.Name; Must ($third.Length -eq 16) "随机字符：$third"; Shot '随机字符'
    Choose (Id 'KindPhrase'); Start-Sleep 1; $password = (Id 'MadeText').Current.Name
    Press (Id 'MakeCopy'); Start-Sleep 1; $copied = Get-Date
    Must ((Get-Clipboard) -eq $password) '复制到了剪贴板'
    Must ([System.Windows.Forms.Clipboard]::GetDataObject().GetFormats() -contains 'ExcludeClipboardContentFromMonitorProcessing') '并且标明了不要进剪贴板历史'
    Answer '打印密码卡'; Id 'PrintName' | Out-Null; Start-Sleep 1; Shot '密码卡'; Must (-not (Texts).Contains('复制好了')) '刚才那条提示没有挡着打印按钮'
    if ($printer) {
        Answer '打印'
        Wait-For '系统的打印窗口' 40 { [Win]::Ok('Print', $false) } | Out-Null; Start-Sleep 2; Shot '系统的打印窗口'; [void][Win]::Ok('Print', $true)
        Wait-For '打印出来的文件' 60 { (Test-Path $paper) -and (Get-Item $paper).Length -gt 1000 -and -not @(Get-PrintJob -PrinterName 'HB test').Count } | Out-Null
        Must $true "密码卡打印出来了，$((Get-Item $paper).Length) 字节"
    }
    else { Answer '取消' }
    Answer '使用这个密码'; Says '填好了。'
    Enter 'HintBox' "就是 $password"; Press (Id 'LockButton'); Says '提示里写着密码'
    Enter 'HintBox' '第一只猫的名字'; Shot '填好密码'
    Timed '创建保险箱和自检' { Press (Id 'LockButton'); Id 'AddFolder2' 90 | Out-Null }; Start-Sleep 1; Shot '空列表'

    Write-Host '--- 隐藏、打开'
    Start-App "/hide `"$album`"" | Out-Null; Named '开始隐藏' | Out-Null; Start-Sleep 1; Shot '选择方式'
    Timed '隐藏相册（完整加密）' { Answer '开始隐藏'; Hidden $album }; Shot '藏好相册'
    Start-App "/hide `"$video`"" | Out-Null; Named '开始隐藏' | Out-Null
    Choose (Id 'ModeQuick'); Start-Sleep 1; Shot '选快速'
    Timed '隐藏 50 MB 视频（快速，含 D 盘自检）' { Answer '开始隐藏'; Hidden $video }; Shot '藏好视频'
    $found = @(Outside); Must ($found.Count -eq 0) "隐藏之后，dir、列目录、7-Zip 都找不到 $($found -join '、')"

    Timed '打开相册' { Press (RowButton '私人相册' 0); Back $album }
    Must ((Digest $album) -eq $want1) '相册回到原位，内容一致'
    Start-Sleep 3; Shot '打开相册'
    $shell = New-Object -ComObject Shell.Application
    $w = Wait-For '资源管理器窗口' 15 { @($shell.Windows() | Where-Object { $_.Document.Folder.Self.Path -eq $album })[0] }
    $w.Navigate2("$album\2024 旅行"); Start-Sleep 2
    '后来加的 SECRET-MARKER' | Set-Content "$album\新日记.txt" -Encoding UTF8; $want1 = Digest $album
    Timed '重新隐藏（资源管理器正停在它的子文件夹里）' { Press (RowButton '私人相册' 0); Hidden $album }; Start-Sleep 1; Shot '资源管理器退出来'
    Must ((Texts).Contains('「私人相册」藏好了'.Replace('「', [string][char]0x201C).Replace('」', [string][char]0x201D))) '藏好之后有提示'
    Lock; $t = Texts; Shot '刚藏好就锁定'; Must (-not ($t -match '私人相册|影视')) '马上锁定的话，锁定页上不留名字'; Unlock $password

    Press (RowButton '私人相册' 0); Back $album
    $holder = Start-Process powershell -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command', "`$f=[IO.File]::Open('$album\日记.txt','Open','Read','Read'); Start-Sleep 120"; Start-Sleep 3
    Press (RowButton '私人相册' 0); Named '重试' 40 | Out-Null; Start-Sleep 1; Shot '被占用'; Write-Host "  提示：$(Texts)"
    Must ((Digest $album) -eq $want1) '被占用时原样留在原位'
    $holder.Kill(); $holder.WaitForExit(); Answer '重试'; Hidden $album; Must $true '占用的程序关掉后，重试成功'

    Write-Host '--- 拖进来、在选择窗口里挑'
    $drag = "$docs\拖放"; New-Item -ItemType Directory -Force "$drag\拖进来的文件夹", "$drag\选的文件夹" | Out-Null
    foreach ($n in '拖进来的文件夹\一.txt', '选的文件夹\二.txt', '选的文件一.txt', '选的文件二.txt') { $n | Set-Content "$drag\$n" -Encoding UTF8 }
    $want3 = Digest $drag; Start-Process explorer.exe "`"$drag`""
    $w = Wait-For '资源管理器窗口' 20 { @($shell.Windows() | Where-Object { $_.Document.Folder.Self.Path -eq $drag })[0] }
    $me = $AE::FromHandle($app.MainWindowHandle).Current.BoundingRectangle; [void][Win]::Top($app.MainWindowHandle, $true); [void][Win]::Top([IntPtr]$w.HWND, $true)
    [void][Win]::MoveWindow([IntPtr]$w.HWND, 0, 100, [int]($me.X + $me.Width / 2), 500, $true); $w.Document.CurrentViewMode = 4; Start-Sleep 2      # 4：详细信息
    $r = (Wait-For '资源管理器里的文件夹' 20 {
        $AE::FromHandle([IntPtr]$w.HWND).FindAll($Scope::Descendants, (New-Object System.Windows.Automation.PropertyCondition $AE::NameProperty, '拖进来的文件夹')) | Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::ListItem } | Select-Object -First 1
    }).Current.BoundingRectangle
    $x = $r.X + 50; $y = $r.Y + $r.Height / 2; $dx = $me.X + $me.Width * 0.8 - $x; $dy = $me.Y + $me.Height * 0.8 - $y
    [Win]::Mouse($x, $y, 1); Start-Sleep 1; [Win]::Mouse($x, $y, 2); Start-Sleep 1
    1..30 | ForEach-Object { [Win]::Mouse($x + $dx * $_ / 30, $y + $dy * $_ / 30, 1); Start-Sleep -Milliseconds 40 }
    Start-Sleep 1; Shot '拖到窗口上'; [Win]::Mouse($x + $dx, $y + $dy, 4); [void][Win]::Top($app.MainWindowHandle, $false)
    Answer '开始隐藏'; Hidden "$drag\拖进来的文件夹"; Must $true '从资源管理器拖进来，藏好了'; $w.Quit()
    PutBack "$drag\拖进来的文件夹"
    Pick 'AddFolder' '选择要隐藏的文件夹' "$drag\选的文件夹"; Answer '开始隐藏'; Hidden "$drag\选的文件夹"; PutBack "$drag\选的文件夹"; Must $true '在选择窗口里挑文件夹'
    Pick 'AddFile' '选择要隐藏的文件' $drag, '"选的文件一.txt" "选的文件二.txt"'; Answer '开始隐藏'; Hidden "$drag\选的文件一.txt"; Hidden "$drag\选的文件二.txt"; Says '2 个项目都藏好了'; Shot '两个文件'
    PutBack "$drag\选的文件一.txt"; PutBack "$drag\选的文件二.txt"; Must ((Digest $drag) -eq $want3) '在选择窗口里一次挑两个文件，放回后内容都一致'

    Write-Host '--- 配色和动效'
    Smooth '进入设置页' { Press (Id 'SettingsButton') }; Start-Sleep 1; Shot '设置'
    foreach ($s in 'ocean', 'forest', 'sakura', 'violet', 'gold', 'graphite', 'windows', 'sunset') { Smooth "换配色 $s" { Choose (Reach "Scheme-$s") } 900 }
    Shot '落日'; Smooth '换成深色' { Choose (Reach 'Shade-2') } 900; Shot '落日-深色'
    Press (Id 'BackButton'); Start-Sleep 1; Shot '落日-深色-列表'
    $r = (Id 'LockNowButton').Current.BoundingRectangle; [Win]::Mouse($r.X + $r.Width / 2, $r.Y + $r.Height / 2, 2); Start-Sleep 1; Shot '按住按钮'; [Win]::Mouse(5, 5, 1); Start-Sleep 1; [Win]::Mouse(5, 5, 4); Start-Sleep 1
    Must (-not @(Elements $AE::AutomationIdProperty 'Pass1').Count) '按住再移开，不算点了'
    Lock; Start-Sleep 1; Shot '落日-深色-锁定'; Unlock $password
    Press (Id 'SettingsButton'); Toggle (Reach 'MotionSwitch'); Smooth '关掉动效后换配色' { Choose (Reach 'Scheme-indigo') } 900; Toggle (Reach 'MotionSwitch'); Choose (Reach 'Shade-0'); Start-Sleep 1

    Write-Host '--- 改密码、改提示'
    Press (Reach 'ChangePassword'); Enter 'OldPass' 'not-this-one'; Enter 'NewPass1' 'Demo-pass 9'; Enter 'NewPass2' 'Demo-pass 9'; Answer '修改'; Says '当前密码不对'; Shot '修改密码'
    Enter 'NewPass1' '第一只猫的名字'; Enter 'NewPass2' '第一只猫的名字'; Answer '修改'; Says '密码提示里就写着它'
    Enter 'OldPass' $password; Enter 'NewPass1' 'Demo-pass 9'; Enter 'NewPass2' 'Demo-pass 9'; Answer '修改'; Says '密码改好了'; $old = $password; $password = 'Demo-pass 9'
    Press (Reach 'EditHint'); Enter 'HintEdit' "密码：$password"; Answer '保存'; Says '这里面写着密码'
    Enter 'HintEdit' '外婆家的门牌号'; Answer '保存'; Says '密码提示改好了'
    Press (Reach 'PrintCard'); Enter 'OldPass' $password; Answer '下一步'; Id 'PrintName' | Out-Null; Start-Sleep 1; Shot '密码卡-设置页'; Answer '取消'

    Write-Host '--- 伪装空间'
    Press (Reach 'MakeDecoy'); Answer '建立'; Says '请输入警报密码'; Enter 'NewPass1' $password; Enter 'NewPass2' $password; Answer '建立'; Says '这个密码已经用过了'
    Enter 'NewPass1' $alarm; Enter 'NewPass2' $alarm; Start-Sleep 1; Shot '设置伪装空间'
    Timed '建立伪装空间并编好文件' { Answer '建立'; Named '进去布置' 60 | Out-Null }; Start-Sleep 1; Shot '伪装空间建好了'
    Answer '进去布置'; Press (RowButton '家庭账本' 0); Back $scene; Start-Sleep 2; Shot '布置伪装空间'
    Get-ChildItem $scene -Recurse -File | ForEach-Object { Write-Host "    $($_.FullName)  $($_.Length)  $($_.LastWriteTime.ToString('yyyy-MM-dd HH:mm'))" }
    Press (Id 'ArrangeDone'); Gone $scene; Reach 'CloseDecoy' | Out-Null; Shot '设置页-有伪装空间'
    Press (Reach 'ChangePassword'); Enter 'OldPass' $password; Answer '修改'; Says '有伪装空间时不能没有密码'; Shot '有伪装空间时清除密码'; Answer '取消'
    Press (Id 'BackButton'); Lock
    Unlock $alarm; RowButton '家庭账本' 0 | Out-Null; Start-Sleep 1; $t = Texts; Shot '警报密码'
    Must (-not ($t -match '私人相册|影视|伪装')) '用警报密码进去，只看得到准备好的东西'
    Press (Id 'SettingsButton'); Reach 'MakeDecoy' | Out-Null; $t = Texts; Must ($t.Contains('没有设置。别人逼你说出密码时') -and -not $t.Contains('警报密码以后')) '那里的设置页显示没有伪装空间'; Shot '警报密码-设置页'
    Press (Reach 'ChangePassword'); Enter 'OldPass' $alarm; Answer '修改'; Answer '清除密码'; Says '现在不能清除密码'; Answer '知道了'
    Press (Id 'BackButton'); Lock
    Try-Password $old; Says '密码不对'; Says '外婆家的门牌号'; Start-Sleep 1; Shot '密码不对'
    Try-Password 'guess-2'; Start-Sleep 3; Must (@(Elements $AE::AutomationIdProperty 'Pass1').Count -eq 1) '第二次输错，还在锁定页'
    Unlock 'guess-3'; RowButton '家庭账本' 0 | Out-Null; Start-Sleep 1; Shot '输错三次'; Must $true '连续输错三次，进的是伪装空间'
    Lock; Unlock 'guess-3'; RowButton '家庭账本' 0 | Out-Null; Must $true '同一个错误密码再输一次，还是进伪装空间'; Lock
    Unlock $password; Says '伪装空间被打开过 3 次'; RowButton '私人相册' 0 | Out-Null; Start-Sleep 1; Shot '有人进去过'
    Press (Id 'VisitSeen'); Wait-For '提示条收起' 10 { -not @(Elements $AE::AutomationIdProperty 'VisitSeen').Count } | Out-Null
    $left = 75 - ((Get-Date) - $copied).TotalSeconds; if ($left -gt 0) { Start-Sleep $left }; Must (-not (Get-Clipboard)) '复制的密码已经从剪贴板里清掉'

    Write-Host '--- 右键菜单、跟随系统深色'
    Press (Id 'SettingsButton'); Toggle (Reach 'MenuSwitch'); Start-Sleep 1
    Write-Host "  右键菜单命令：$((Get-ItemProperty 'HKCU:\Software\Classes\Directory\shell\HideBox\command' -ErrorAction SilentlyContinue).'(default)')"; Shot '设置-打开右键菜单'
    Press (Id 'BackButton'); New-Item -ItemType Directory -Force "$docs\试试右键" | Out-Null; 'x' | Set-Content "$docs\试试右键\a.txt"
    $verb = @($shell.NameSpace($docs).ParseName('试试右键').Verbs() | Where-Object { $_.Name -like '*隐匣*' })[0]
    Must $verb "资源管理器的右键菜单里有「$($verb.Name)」"
    $verb.DoIt(); Named '开始隐藏' | Out-Null; Start-Sleep 1; Shot '右键菜单'; Write-Host "  弹出：$(Texts)"; Answer '取消'

    New-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' AppsUseLightTheme -Value 0 -PropertyType DWord -Force | Out-Null
    foreach ($h in [Win]::Of($app.Id)) { $x = [IntPtr]::Zero; $s = [Runtime.InteropServices.Marshal]::StringToHGlobalUni('ImmersiveColorSet'); [void][Win]::SendMessageTimeoutW($h, 0x1A, [IntPtr]::Zero, $s, 2, 3000, [ref]$x) }
    Start-Sleep 2; Shot '深色'

    [void][Win]::Contrast($true); Start-Sleep 5; Shot '高对比度'; Press (Id 'SettingsButton'); Start-Sleep 1; Shot '高对比度-设置'; Press (Id 'BackButton')
    [void][Win]::Contrast($false); Start-Sleep 5; Shot '高对比度-关掉以后'

    Write-Host '--- 关机、接着处理'
    # 关机：系统会给每个窗口发这两条消息
    Press (RowButton '私人相册' 0); Back $album; Start-Sleep 1; $t = Get-Date
    foreach ($m in 0x11, 0x16) { foreach ($h in [Win]::Of($app.Id)) { $x = [IntPtr]::Zero; [void][Win]::SendMessageTimeoutW($h, $m, [IntPtr][int]($m -eq 0x16), [IntPtr]0x80000000L, 2, 8000, [ref]$x) } }
    Gone $album; Write-Host "  关机时 $([Math]::Round(((Get-Date) - $t).TotalSeconds, 1)) 秒内收好了"
    Must $app.WaitForExit(10000) '程序随后自己退出'
    Open-App; Shot '重新打开'; Unlock $password; Start-Sleep 1; Shot '接着处理'; Settled '私人相册' '打开'
    Timed '打开视频（快速）' { Press (RowButton '影视' 0); Back $video }; Must ((Digest $video) -eq $want2) '视频内容一致'
    Press (Id 'HideAll'); Hidden $video

    Write-Host '--- 放回、关闭伪装空间、移除'
    PutBack $album -photo; PutBack $video
    Must ((Digest $album) -eq $want1 -and (Digest $video) -eq $want2) '永久放回后，两项内容都一致'
    Press (Id 'SettingsButton'); Press (Reach 'CloseDecoy'); Start-Sleep 1; Shot '关闭伪装空间'; Answer '放回原来的位置'
    Wait-For '伪装空间里的东西放回' 60 { Test-Path $scene } | Out-Null; Must (@(Get-ChildItem $scene).Count -ge 3) '伪装空间关掉，里面的东西放回了原处'
    Press (Reach 'RemoveAll'); Start-Sleep 1; Shot '移除'
    Answer '移除'; Answer '退出'; Must $app.WaitForExit(10000) '移除后退出'
    Must (-not (Test-Path 'D:\.hbx') -and -not (Test-Path "$env:LOCALAPPDATA\.hbx") -and -not (Test-Path 'HKCU:\Software\Classes\Directory\shell\HideBox') -and -not (Test-Path 'HKCU:\Software\HideBox')) '保险箱、右键菜单和外观设置都清干净了'

    Write-Host '--- 不设密码、清除密码'
    Open-App; Press (Id 'LockButton'); Named '不设密码' | Out-Null; Start-Sleep 1; Shot '不设密码'
    Answer '回去设一个'; Must ((Id 'LockButton').Current.Name -eq '开始使用') '可以反悔，回去设一个'
    Press (Id 'LockButton'); Answer '不设密码'; Id 'AddFolder2' 90 | Out-Null; Start-Sleep 1; Shot '没有密码的空列表'
    Must (-not @(Elements $AE::AutomationIdProperty 'LockNowButton').Count) '没有密码，就没有「锁定」按钮'
    Close-App
    $app = Start-App "/hide `"$album`""; Named '开始隐藏' 60 | Out-Null; Must ((Texts).Contains('普通软件找不到，也打不开')) '程序没开着时从右键菜单隐藏，不用密码，直接问怎么藏'
    Answer '开始隐藏'; Hidden $album; $found = @(Outside); Must (-not ($found -match '相册|日记|旅行')) "没有密码时藏起来的，dir、列目录、7-Zip 也都找不到 $($found -match '相册|日记|旅行')"
    Press (RowButton '私人相册' 0); Back $album; Must ((Digest $album) -eq $want1) '点一下就在原位打开，内容一致'
    Close-App; Must (-not (Test-Path $album)) '关闭窗口时，打开着的自动藏回去'
    Open-App -ready 'SettingsButton'; RowButton '私人相册' 0 | Out-Null; Must (-not @(Elements $AE::AutomationIdProperty 'LockButton').Count) '再打开，直接就是列表'; Start-Sleep 1; Shot '没有密码-直接进列表'
    Press (Id 'SettingsButton'); Reach 'MenuSwitch' | Out-Null; $t = Texts; Must ($t.Contains('没有设置。谁打开隐匣') -and $t.Contains('要先设置密码，才能用') -and -not $t.Contains('密码卡')) '设置页说明了没有密码'; Shot '没有密码-设置页'
    Press (Reach 'ChangePassword'); Answer '设置'; Says '请输入密码'; Enter 'NewPass1' 'short'; Enter 'NewPass2' 'short'; Answer '设置'; Says '密码至少要 6 位'
    Enter 'NewPass1' $password; Enter 'NewPass2' $password; Start-Sleep 1; Shot '重新设密码'; Answer '设置'; Says '密码设好了'
    Press (Id 'BackButton'); Lock; Press (Id 'LockButton'); Says '请输入密码'; Try-Password 'not-this-one'; Says '密码不对'; Unlock $password; RowButton '私人相册' 0 | Out-Null; Must $true '设好以后要输对密码才能进去'
    Press (Id 'SettingsButton'); Press (Reach 'ChangePassword'); Answer '修改'; Says '请输入当前密码'; Enter 'OldPass' 'not-this-one'; Answer '修改'; Says '当前密码不对'
    Enter 'OldPass' $password; Answer '修改'; Named '保留密码' | Out-Null; Start-Sleep 1; Shot '清除密码'; Answer '保留密码'
    Must (-not (Texts).Contains('没有设置。谁打开隐匣')) '选「保留密码」，密码还在'
    Press (Reach 'ChangePassword'); Enter 'OldPass' $password; Answer '修改'; Answer '清除密码'; Says '密码清除了'; Says '没有设置。谁打开隐匣'; Shot '清除密码以后'
    Close-App; Open-App -ready 'SettingsButton'; Press (RowButton '私人相册' 0); Back $album; Must ((Digest $album) -eq $want1) '清除密码以后，打开隐匣不用再输入，内容一致'
    PutBack $album; Must ((Digest $album) -eq $want1) '放回以后内容一致'
    Press (Id 'SettingsButton'); Press (Reach 'RemoveAll'); Answer '移除'; Answer '退出'; Must $app.WaitForExit(10000) '没有密码的保险箱也能移除'

    Write-Host '--- 很小的屏幕'
    # 相当于 1080p 的笔记本用 175% 以上的缩放
    $r = [Win]::Resize(800, 600); Start-Sleep 3
    if ($r) { Write-Host "  这台机器换不了分辨率（返回 $r），跳过" }
    else { Open-App; Start-Sleep 1; Shot '小屏幕'; Fits '屏幕只有 800×600'; $app.Kill(); $app.WaitForExit(); [void][Win]::Resize(0, 0) }
}
catch {
    Shot '出错'; Write-Host "  出错时界面上的字：$(Texts)"; throw
}
