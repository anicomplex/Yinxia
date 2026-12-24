# 操作真实程序的小工具。用法: . tools/ui.sh 之后调用 start / shot / at / key / typ / stop
. "$(dirname "${BASH_SOURCE[0]}")/env.sh"
U=$SP/ui; mkdir -p "$U"; APP="Z:${SP//\//\\}\\app\\HideBox.exe"
start() { (cd "$SP/app"; wine "$APP" "$@" >"$U/out.txt" 2>&1 &) ; for i in $(seq 60); do sleep 0.25; xdotool search --name "^隐匣$" >/dev/null 2>&1 && { sleep ${WAITUI:-2}; return 0; }; done; echo "窗口没有出现"; head -c 1500 "$U/out.txt"; return 1; }
shot() { import -window root "$U/$1.png"; convert "$U/$1.png" -trim +repage ${2:--resize 50%} "$U/$1.png"; identify -format "%wx%h\n" "$U/$1.png"; }
click() { xdotool mousemove $1 $2; sleep 0.15; xdotool click ${3:-1}; sleep ${4:-0.6}; }
at() { click $((280+2*$1)) $((120+2*$2)) ${3:-1} ${4:-0.6}; }   # 用窗口内的逻辑坐标点击，等于截图上的像素
key() { xdotool key --delay 40 "$@"; sleep 0.4; }
typ() { xdotool type --delay 30 -- "$1"; sleep 0.3; }
stop() { $WS -k 2>/dev/null; sleep 0.5; }
sheet() { out=$1; shift; (cd "$U"; a=(); for i in "$@"; do a+=($i.png); done; montage "${a[@]}" -tile 2x -geometry +6+6 -background '#888' $out.png; identify -format "%wx%h\n" $out.png); }
