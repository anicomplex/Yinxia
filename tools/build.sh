# 编译。只用 C# 5 语法，这样 Windows 自带的编译器也能编译。
# 用法: build.sh app [输出.exe]   正式程序，默认 $SP/app/HideBox.exe
#       build.sh tests            引擎测试，$SP/t/EngineTests.exe
. "$(dirname "$0")/env.sh"; set -o pipefail; S=$P/src; L=$P/lib
ENGINE="$S/Native.cs $S/Fault.cs $S/Crypto.cs $S/Fs.cs $S/Blob.cs $S/Vault.cs $S/Session.cs $S/Engine.cs $S/SelfCheck.cs"
csc() {
  dotnet "$CSC" -nologo -noconfig -nostdlib -langversion:5 -codepage:65001 -unsafe -optimize+ -platform:x64 -warnaserror+ -nowarn:1685,0649,9236 \
    -lib:"$REF" -r:mscorlib.dll -r:System.dll -r:System.Core.dll "$@" | { grep -v CS9236; true; }
}
case $1 in
  tests) csc -target:exe -out:"$SP/t/EngineTests.exe" $ENGINE "$P/tests/EngineTests.cs" ;;
  app)
    R="-resource:$S/ui.xaml,ui.xaml -resource:$S/icon.ico,icon.ico"; for d in $L/*.dll; do R="$R -resource:$d,$(basename $d)"; done
    csc -r:System.Xml.dll -r:System.Xaml.dll -r:WindowsBase.dll -r:PresentationCore.dll -r:PresentationFramework.dll \
      -r:"$REF/Facades/netstandard.dll" -r:"$REF/Facades/System.Runtime.dll" -r:$L/Wpf.Ui.dll -r:$L/Wpf.Ui.Abstractions.dll $R \
      -win32icon:$S/icon.ico -win32manifest:$S/app.manifest -target:winexe -out:"${2:-$SP/app/HideBox.exe}" \
      $ENGINE $S/Shell.cs $S/MainWindow.cs $S/Program.cs $S/AssemblyInfo.cs ;;
  *) sed -n 2,4p "$0"; exit 1 ;;
esac
