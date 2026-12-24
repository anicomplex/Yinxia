# 各脚本共用的设置（在 Linux 上用 Wine 编译和测试）。
# 编译结果、Wine 环境、下载的东西都放在工作目录 SP：默认是仓库下的 out/，
# 也可以用环境变量 HB_WORK 或 tools/local.sh 指定别处。两者都不进仓库。
export T=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd); export P=$(dirname "$T")
[ -f "$T/local.sh" ] && . "$T/local.sh"
export SP=${HB_WORK:-$P/out}; mkdir -p "$SP/t" "$SP/app" "$SP/dl"
export LC_ALL=C.UTF-8 LANG=C.UTF-8
export WINEPREFIX=$SP/wp WINEARCH=win64 WINEDEBUG=-all DISPLAY=:77
export WS=/usr/lib/wine/wineserver64
export REF=$SP/dl/ref48/build/.NETFramework/v4.8
export CSC=$(ls -d /usr/lib/dotnet/sdk/*/Roslyn/bincore/csc.dll 2>/dev/null | tail -1)
export ET="Z:${SP//\//\\}\\t\\EngineTests.exe"
command -v Xvfb >/dev/null && ! pgrep -f "Xvfb :77" >/dev/null && (Xvfb :77 -screen 0 2400x1600x24 >/dev/null 2>&1 &)
[ "$(id -u)" = 0 ] && mkdir -p /run/user/0 && chmod 700 /run/user/0

# 在内存盘里准备一个独立的 Wine 环境，路径放进 LANE。系统文件用硬链接共享，又快又不占地方。
# 要同时开几个时，先单独调用一次 lane base。
lane() {
  local b=/dev/shm/hb-base f; LANE=/dev/shm/hb-$1
  if [ ! -d $b ]; then
    WINEPREFIX=$SP/wp timeout 20 $WS -w; rm -rf $b.new; cp -a "$SP/wp" $b.new
    rm -rf $b.new/drive_c/h[bf]-* $b.new/drive_c/users/*/AppData/Local/.hbx; mv $b.new $b
  fi
  [ -d $LANE ] && return
  cp -al $b $LANE; for f in $LANE/*.reg; do cp $f $f.n; mv $f.n $f; done
}
