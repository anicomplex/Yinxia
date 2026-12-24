# 在真正的 Windows 上编译、测试，并实际操作一遍界面。
# 只给 GitHub Actions 的临时机器用：会建临时用户和虚拟磁盘，不要在自己的电脑上运行。
# $Part：engine 引擎测试（管理员和普通用户各一遍）；fault0、fault1、fault2 断电和出错测试的三分之一；ui 界面
param([string]$Part, [string]$Out = 'C:\hb-out')
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ACTIONS) { throw '这个脚本会建用户和虚拟磁盘，只能在 GitHub 的临时机器上运行。' }
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
$repo = Split-Path $PSScriptRoot; $bin = 'C:\hb-bin'; $root = 'C:\hb-t'; $bad = @()
New-Item -ItemType Directory -Force $Out, $bin, $root, "$Out\shots" | Out-Null
function Head($t) { Write-Host ''; Write-Host "===== $t  [$([int]((Get-Date) - $began).TotalSeconds) 秒]" }
$began = Get-Date

Head '环境'
$os = Get-CimInstance Win32_OperatingSystem
$net = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full').Version
Write-Host "$($os.Caption) $($os.Version)，$env:PROCESSOR_ARCHITECTURE，.NET Framework $net，$((Get-Culture).Name)，用户 $(whoami)，会话 $((Get-Process -Id $PID).SessionId)，资源管理器在运行：$([bool](Get-Process explorer -ErrorAction SilentlyContinue))"
Get-PSDrive -PSProvider FileSystem | ForEach-Object { Write-Host "  $($_.Root) 剩余 $([int]($_.Free / 1GB)) GB" }

Head '用系统自带的编译器编译'
Push-Location $repo
cmd /c "build.bat 2>&1" | Out-Host; if ($LASTEXITCODE) { throw '程序没有编译成功' }
cmd /c "build.bat tests 2>&1" | Out-Host; if ($LASTEXITCODE) { throw '测试没有编译成功' }
Pop-Location
Move-Item "$repo\EngineTests.exe" $bin -Force; Copy-Item "$repo\src\words.txt" $bin; Move-Item "$repo\HideBox.exe" "$bin\HideBox-csc5.exe" -Force

# 测试需要 D 盘和 E 盘，都是 NTFS。没有的话用虚拟磁盘代替。
function Add-Disk($letter) {
    if (Test-Path "${letter}:\") { return }
    $f = "C:\hb-disk-$letter.vhdx"
    "create vdisk file=$f maximum=1500 type=expandable", "select vdisk file=$f", 'attach vdisk', 'create partition primary', 'format fs=ntfs label=TEST quick', "assign letter=$letter" | Set-Content "$env:TEMP\disk.txt" -Encoding Ascii
    diskpart /s "$env:TEMP\disk.txt" | Select-Object -Last 3 | Out-Host
}
if ($Part -notlike 'fault*') { Add-Disk D; Add-Disk E }

# 同时运行一批引擎测试，每个是一个独立进程。返回失败的名字。
function Test-Engine([string[]]$jobs, $tag, $limit, $seconds, $cred) {
    $wait = New-Object System.Collections.Queue (, $jobs); $run = @(); $fail = @()
    while ($wait.Count -or $run.Count) {
        while ($wait.Count -and $run.Count -lt $limit) {
            $j = $wait.Dequeue(); $name = "$tag-" + ($j -replace '[ ,]', '-')
            $a = @{ FilePath = "$bin\EngineTests.exe"; ArgumentList = "$root\$name $j"; PassThru = $true; WorkingDirectory = $bin; RedirectStandardOutput = "$Out\$name.txt"; RedirectStandardError = "$Out\$name.err" }
            if ($cred) { $a.Credential = $cred; $a.LoadUserProfile = $true } else { $a.WindowStyle = 'Hidden' }
            $p = Start-Process @a; $null = $p.Handle
            $run += [pscustomobject]@{ Name = $name; Proc = $p; Began = Get-Date }
        }
        Start-Sleep -Milliseconds 100
        foreach ($r in $run) { if (-not $r.Proc.HasExited -and ((Get-Date) - $r.Began).TotalSeconds -gt $seconds) { $r.Proc.Kill(); Add-Content "$Out\$($r.Name).txt" '  超时' } }
        foreach ($r in @($run | Where-Object { $_.Proc.HasExited })) { if ($r.Proc.ExitCode -ne 0) { $fail += $r.Name } }
        $run = @($run | Where-Object { -not $_.Proc.HasExited })
    }
    $fail
}
function Show($pattern) { Get-ChildItem "$Out\$pattern" | ForEach-Object { Get-Content $_.FullName -Encoding UTF8 | Select-Object -First 40 | ForEach-Object { Write-Host $_ } } }
$suites = 'round', 'single', 'password,spaces', 'damage', 'links', 'busy', 'misc', 'selfcheck', 'ntfs-full,ntfs-quick', 'real-full', 'real-quick'

if ($Part -eq 'engine') {
    Head '引擎测试：管理员'
    $bad += Test-Engine $suites 'admin' 6 240; Show 'admin-*.txt'

    Head '引擎测试：普通用户'
    $pw = ConvertTo-SecureString ('Hb!' + [guid]::NewGuid().ToString('N')) -AsPlainText -Force
    New-LocalUser hbtester -Password $pw | Out-Null
    Add-LocalGroupMember -SID S-1-5-32-545 -Member hbtester
    Get-ChildItem E:\ -Filter '测试*' | Remove-Item -Recurse -Force      # 管理员建的，普通用户删不掉
    icacls $root /grant 'hbtester:(OI)(CI)M' | Out-Null
    $cred = New-Object System.Management.Automation.PSCredential 'hbtester', $pw
    $bad += Test-Engine $suites 'user' 6 240 $cred; Show 'user-*.txt'
}

if ($Part -like 'fault*') {
    Head '断电和出错测试'
    $third = $Part.Substring(5)
    $jobs = foreach ($kind in 'crash', 'fail') { foreach ($op in 'hide', 'open', 'rehide', 'unhide', 'stash', 'hide-merge', 'rehide-merge', 'stash-merge') { foreach ($mode in 'full', 'quick') { "$kind $op $mode $third 3" } } }
    $jobs += foreach ($kind in 'crash', 'fail') { foreach ($op in 'make', 'delete', 'return', 'alarm', 'tries', 'wrong', 'hint', 'password', 'clear', 'set') { "$kind space-$op full $third 3" } }      # 伪装空间、密码和提示的改动
    $f = Test-Engine $jobs 'fault' 8 600; $bad += $f
    Show 'fault-*.txt'; Write-Host "任务 $($jobs.Count) 个，失败 $(@($f).Count) 个"
}

if ($Part -eq 'ui') {
    Head '编译正式版'
    # 编译器和引用程序集的版本固定（和 tools/setup.sh 一致），得到的 exe 与发布的逐字节相同
    Add-Type -AssemblyName System.IO.Compression.FileSystem; $ProgressPreference = 'SilentlyContinue'
    foreach ($x in @('microsoft.net.compilers.toolset', '5.0.0'), @('microsoft.netframework.referenceassemblies.net48', '1.0.3')) {
        Invoke-WebRequest -UseBasicParsing "https://api.nuget.org/v3-flatcontainer/$($x[0])/$($x[1])/$($x[0]).$($x[1]).nupkg" -OutFile "$bin\$($x[0]).zip"
        [IO.Compression.ZipFile]::ExtractToDirectory("$bin\$($x[0]).zip", "$bin\$($x[0])")
    }
    $ref = "$bin\microsoft.netframework.referenceassemblies.net48\build\.NETFramework\v4.8"
    Push-Location $repo
    cmd /c "`"$bin\microsoft.net.compilers.toolset\tasks\net472\csc.exe`" -noconfig -lib:$ref,$ref\Facades @src/release.rsp -out:$bin\HideBox.exe 2>&1" | Out-Host; if ($LASTEXITCODE) { throw '正式版没有编译成功' }
    Pop-Location
    Write-Host "HideBox.exe SHA-256: $((Get-FileHash "$bin\HideBox.exe").Hash.ToLower())"

    Head '界面'
    try { . "$PSScriptRoot\windows-ui.ps1" } catch { Write-Host "界面测试没有通过：$_`n$($_.ScriptStackTrace)"; $bad += 'ui' }
}

Head '结果'
Write-Host "失败：$(@($bad).Count) $($bad -join ' ')"
exit [int](@($bad).Count -gt 0)
