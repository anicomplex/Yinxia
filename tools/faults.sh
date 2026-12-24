# 断电 + 出错测试：在每一步写盘之后“断电”，或让每一步失败，再检查有没有丢东西。
# 全部约 3 分钟；用 OPS="hide open" 之类可以只跑一部分。space- 开头的是伪装空间、密码和提示的改动。
. "$(dirname "$0")/env.sh"; cd "$SP/t"; mkdir -p faults; rm -f faults/*
LANES=5; lane base; for i in $(seq 1 $LANES); do lane f$i; rm -rf $LANE/drive_c/hf-*; done
OPS=${OPS:-"hide open rehide unhide stash hide-merge rehide-merge stash-merge space-make space-delete space-return space-alarm space-tries space-wrong space-hint space-password space-clear space-set"}
for part in 0 1 2; do for kind in crash fail; do for op in $OPS; do for mode in full quick; do
  [[ $op = space-* && $mode = quick ]] || echo "$kind $op $mode $part 3"
done; done; done; done > jobs.txt
run() { while :; do
    job=$(flock jobs.lock sh -c 'head -1 jobs.txt; sed -i 1d jobs.txt'); [ -z "$job" ] && break
    n=$(echo "$job" | tr ' ' '-')
    WINEPREFIX=/dev/shm/hb-f$1 timeout 110 wine "$ET" "C:\\hf-$n" $job > faults/$n.txt 2>&1; echo "退出码 $?" >> faults/$n.txt
  done; }
for i in $(seq 1 $LANES); do run $i & done; wait
ok=$(grep -l '^退出码 0' faults/* | wc -l); all=$(ls faults | wc -l); echo "任务数: $all，成功: $ok"
cat faults/*.txt | grep -E "^  (断电|出错) " | sed -E 's/ \[[0-9]\/[0-9]\]：(共 [0-9]+ 步，)?测了 ([0-9]+) 个.*/ \2/' | awk '{n[$1" "$2]+=$3; t[$1]+=$3} END {for (k in n) print "  " k, n[k]; for (k in t) print "合计", k, t[k]}' | sort
for f in $(grep -L '^退出码 0' faults/*); do echo "== $f"; head -c 1200 $f; echo; done
rm -rf /dev/shm/hb-f?/drive_c/hf-*
[ $ok = $all ]
