# 操作真实程序的小工具。用法: . tools/ui.sh 之后调用 start / shot / at / key / typ / stop
. "$(dirname "${BASH_SOURCE[0]}")/env.sh"
U=$SP/ui; mkdir -p "$U"; APP="Z:${SP//\//\\}\\app\\HideBox.exe"
start() { (cd "$SP/app"; wine "$APP" "$@" >"$U/out.txt" 2>&1 &) ; for i in $(seq 60); do sleep 0.25; xdotool search --name "^隐匣$" >/dev/null 2>&1 && { sleep ${WAITUI:-2}; return 0; }; done; echo "窗口没有出现"; head -c 1500 "$U/out.txt"; return 1; }
shot() { import -window root "$U/$1.png"; convert "$U/$1.png" -trim +repage ${2:--resize 50%} "$U/$1.png"; identify -format "%wx%h\n" "$U/$1.png"; }
click() { xdotool mousemove $1 $2; sleep 0.15; xdotool click ${3:-1}; sleep ${4:-0.6}; }
at() { eval $(xdotool search --name "^隐匣$" getwindowgeometry --shell); click $((X+2*$1)) $((Y+2*$2)) ${3:-1} ${4:-0.6}; }   # 用窗口内的逻辑坐标点击，等于截图上的像素
key() { xdotool key --delay 40 "$@"; sleep 0.4; }
typ() { xdotool type --delay 30 -- "$1"; sleep 0.3; }
stop() { $WS -k 2>/dev/null; sleep 0.5; }
sheet() { out=$1; shift; (cd "$U"; a=(); for i in "$@"; do a+=($i.png); done; montage "${a[@]}" -tile 2x -geometry +6+6 -background '#888' $out.png; identify -format "%wx%h\n" $out.png); }
# 录屏看动画：film 名字 秒数 列x行 命令…   一边录一边执行命令，去掉重复的画面，拼成一张图
film() {
  local n=$1 s=$2 t=$3; shift 3; eval $(xdotool search --name "^隐匣$" getwindowgeometry --shell)
  ffmpeg -loglevel error -y -f x11grab -framerate 40 -video_size ${WIDTH}x$HEIGHT -i :77+$X,$Y -t $s -c:v libx264 -preset ultrafast -qp 0 "$U/$n.mkv" & sleep 0.5
  "$@"; wait $!
  ffmpeg -loglevel error -y -i "$U/$n.mkv" -vf "mpdecimate=hi=400:lo=200:frac=0.02,scale=${FW:-470}:-1,tile=$t:padding=4:color=gray" -vsync 0 -frames:v 1 "$U/$n.png"; identify -format "%wx%h\n" "$U/$n.png"
}
# 录屏并列出每次画面变化的时间（秒）：times 名字 秒数 命令…
times() {
  local n=$1 s=$2; shift 2; eval $(xdotool search --name "^隐匣$" getwindowgeometry --shell)
  { ffmpeg -loglevel error -y -f x11grab -framerate 40 -video_size ${WIDTH}x$HEIGHT -i :77+$X,$Y -t $s -c:v libx264 -preset ultrafast -qp 0 "$U/$n.mkv" & } 2>/dev/null; local p=$!; sleep 0.6; "$@"; wait $p 2>/dev/null
  ffmpeg -hide_banner -y -i "$U/$n.mkv" -vf "mpdecimate=hi=400:lo=200:frac=0.02,showinfo" -vsync 0 -f null - 2>&1 | grep -oE "pts_time:[0-9.]+" | cut -d: -f2 | tr '\n' ' '; echo; }
