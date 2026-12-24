# 编译。只用 C# 5 语法，这样 Windows 自带的编译器也能编译（见 build.bat）。
# 用法: build.sh app [文件夹]     正式程序 HideBox.exe，默认放在 $SP/app
#       build.sh tests            引擎测试，$SP/t/EngineTests.exe
. "$(dirname "$0")/env.sh"; set -o pipefail; cd "$P"
csc() { dotnet "$CSC" -noconfig -lib:"$REF","$REF/Facades" "$@" | { grep -v CS9236; true; }; }
case $1 in
  app) mkdir -p "${2:-$SP/app}"; csc @src/release.rsp -out:"${2:-$SP/app}/HideBox.exe" ;;
  tests)
    csc -nologo -nostdlib -langversion:5 -codepage:65001 -unsafe -optimize+ -platform:x64 -warnaserror+ -nowarn:1685,0649,9236 -target:exe \
      -r:mscorlib.dll -r:System.dll -r:System.Core.dll -r:System.IO.Compression.dll -out:"$SP/t/EngineTests.exe" \
      src/{Native,Fault,Crypto,Fs,Blob,Vault,Session,Engine,SelfCheck,Maker,Scene}.cs tests/EngineTests.cs; cp src/words.txt "$SP/t/" ;;
  *) sed -n 2,4p "$P/tools/build.sh"; exit 1 ;;
esac
