@echo off
rem Builds HideBox with the C# compiler that is part of Windows 10 and 11. Nothing to install.
rem   build.bat         creates HideBox.exe next to this file
rem   build.bat tests   creates EngineTests.exe (automatic tests, see tests\windows.ps1)
cd /d "%~dp0"
setlocal enabledelayedexpansion
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
set "GAC=%WINDIR%\Microsoft.NET\assembly\GAC_MSIL"
if not exist "%FW%\csc.exe" echo Not found: %FW%\csc.exe& goto bad

set "OPT=/nologo /noconfig /codepage:65001 /unsafe /optimize+ /platform:x64 /nowarn:0649,1685 /r:System.dll /r:System.Core.dll /r:System.IO.Compression.dll"
set "ENGINE="
for %%f in (Native Fault Crypto Fs Blob Vault Session Engine SelfCheck Maker Scene) do set "ENGINE=!ENGINE! src\%%f.cs"
if /i "%~1"=="tests" goto tests

rem The user interface library is not part of the source. Versions and checksums: lib\packages.txt
for /f "tokens=4" %%f in (lib\packages.txt) do if not exist "lib\%%f" set "FETCH=1"
if defined FETCH call :fetch || goto bad

set "RES=/resource:src\ui.xaml,ui.xaml /resource:src\icon.ico,icon.ico /resource:src\words.txt,words.txt"
for /f "tokens=4" %%f in (lib\packages.txt) do set "RES=!RES! /resource:lib\%%f,%%f"
set "REF=/r:System.Xml.dll /r:System.Xaml.dll /r:WindowsBase.dll /r:PresentationCore.dll /r:PresentationFramework.dll"
for %%n in (netstandard System.Runtime) do (
  set "HIT="
  for /d %%d in ("%GAC%\%%n\*") do if exist "%%d\%%n.dll" set "HIT=%%d\%%n.dll"
  if exist "%FW%\%%n.dll" set "HIT=%FW%\%%n.dll"
  if not defined HIT echo Not found: %%n.dll ^(.NET Framework 4.8 is required^)& goto bad
  set REF=!REF! /r:"!HIT!"
)
"%FW%\csc.exe" %OPT% /lib:"%FW%","%FW%\WPF" %REF% /r:lib\Wpf.Ui.dll /r:lib\Wpf.Ui.Abstractions.dll %RES% ^
  /win32icon:src\icon.ico /win32manifest:src\app.manifest /target:winexe /out:HideBox.exe ^
  %ENGINE% src\Shell.cs src\Look.cs src\Parts.cs src\PasswordCard.cs src\MainWindow.cs src\Settings.cs src\Program.cs src\AssemblyInfo.cs || goto bad
echo Done: %CD%\HideBox.exe
goto end

:tests
"%FW%\csc.exe" %OPT% /target:exe /out:EngineTests.exe %ENGINE% tests\EngineTests.cs || goto bad
echo Done: %CD%\EngineTests.exe
goto end

:fetch
echo Downloading the libraries listed in lib\packages.txt from nuget.org ...
powershell -NoProfile -Command "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue';" ^
  "[Net.ServicePointManager]::SecurityProtocol='Tls12'; Add-Type -AssemblyName System.IO.Compression.FileSystem;" ^
  "foreach($l in Get-Content lib\packages.txt){ $id,$ver,$dir,$dll,$sum=$l -split ' '; $to=Join-Path $PWD ('lib\'+$dll);" ^
  " if((Test-Path $to) -and (Get-FileHash $to).Hash -eq $sum){continue};" ^
  " $zip=Join-Path $env:TEMP ($id+'.'+$ver+'.zip');" ^
  " Invoke-WebRequest -UseBasicParsing ('https://api.nuget.org/v3-flatcontainer/'+$id+'/'+$ver+'/'+$id+'.'+$ver+'.nupkg') -OutFile $zip;" ^
  " $z=[IO.Compression.ZipFile]::OpenRead($zip);" ^
  " try{ [IO.Compression.ZipFileExtensions]::ExtractToFile($z.GetEntry($dir+'/'+$dll),$to,$true) } finally { $z.Dispose() };" ^
  " Remove-Item $zip;" ^
  " if((Get-FileHash $to).Hash -ne $sum){ Remove-Item $to; throw ('Wrong checksum: '+$dll) } }"
exit /b %errorlevel%

:bad
echo FAILED.
if not defined CI pause
exit /b 1

:end
if not defined CI pause
exit /b 0
