# 从零准备编译和测试环境（Debian / Ubuntu，需要 root）。已经有的会跳过。
# 用法: bash tools/setup.sh       全部
#       bash tools/setup.sh lib   只下载程序要用到的 6 个 DLL，放进 lib/
set -e; . "$(dirname "$0")/env.sh"
get() { [ -s "$2" ] || { curl -fsSL --retry 3 -o "$2.part" "$1"; mv "$2.part" "$2"; }; }
nuget() { get https://api.nuget.org/v3-flatcontainer/$1/$2/$1.$2.nupkg "$SP/dl/$1.$2.nupkg"; }

# 第三方库（版本和校验值见 lib/packages.txt）
while read -r name ver dir dll sum; do
  echo "$sum  $P/lib/$dll" | sha256sum -c --status 2>/dev/null && continue
  nuget $name $ver; unzip -o -j -q "$SP/dl/$name.$ver.nupkg" "$dir/$dll" -d "$P/lib"
  echo "$sum  $P/lib/$dll" | sha256sum -c
done < "$P/lib/packages.txt"
[ "$1" = lib ] && exit 0

need="wine wine64 libwine winbind dotnet-sdk-10.0 mono-mcs xvfb xdotool x11-utils imagemagick ntfs-3g fonts-noto-cjk unzip python3-venv"
dpkg -s $need >/dev/null 2>&1 || { apt-get update -q; DEBIAN_FRONTEND=noninteractive apt-get install -y -q --no-install-recommends $need; }
. "$T/env.sh"      # 刚装好的工具这时才找得到

# 编译器和 .NET Framework 4.8 的引用程序集：版本固定，和 tests/windows.ps1 里的一致
R=microsoft.netframework.referenceassemblies.net48; nuget $R 1.0.3
[ -d "$REF" ] || unzip -q -o "$SP/dl/$R.1.0.3.nupkg" -d "$SP/dl/ref48"
R=microsoft.net.compilers.toolset; nuget $R 5.0.0
[ -f "$CSC" ] || unzip -q -o "$SP/dl/$R.5.0.0.nupkg" -d "$SP/dl/roslyn"

# Wine 环境：wine-mono 顶替 .NET Framework，200% 缩放，另有一个 D 盘
M=wine-mono-8.1.0-x86.msi; [ -s /usr/share/wine/mono/$M ] || { mkdir -p /usr/share/wine/mono; get https://github.com/wine-mono/wine-mono/releases/download/wine-mono-8.1.0/$M /usr/share/wine/mono/$M; }
if [ ! -d "$SP/wp/drive_c/windows/mono" ]; then
  wine wineboot -i >/dev/null 2>&1
  wine reg add 'HKCU\Control Panel\Desktop' /v LogPixels /t REG_DWORD /d 192 /f >/dev/null 2>&1
  mkdir -p "$SP/driveD"; ln -sfn "$SP/driveD" "$SP/wp/dosdevices/d:"
  wine reg add 'HKLM\Software\Wine\Drives' /v 'd:' /d hd /f >/dev/null 2>&1; $WS -w
fi

# 测试用字体：Wine 里没有微软雅黑和 Segoe UI，用开源字体改名顶替。只供本机看界面，不随程序发布。
[ -x "$SP/venv/bin/pip" ] || python3 -m venv "$SP/venv"
"$SP/venv/bin/python" -c 'import fontTools, cryptography' 2>/dev/null || "$SP/venv/bin/pip" -q install fonttools cryptography
F=/usr/share/fonts/hbtest
if [ ! -d $F ]; then
  get https://github.com/microsoft/Selawik/releases/download/1.01/Selawik_Release.zip "$SP/dl/selawik.zip"
  unzip -q -o "$SP/dl/selawik.zip" -d "$SP/dl/selawik"; mkdir -p $F
  "$SP/venv/bin/python" "$T/testfonts.py" "$SP/dl/selawik" $F; fc-cache -f $F
fi
echo "准备好了，工作目录: $SP"
