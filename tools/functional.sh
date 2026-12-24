# 功能测试：8 组同时跑，约 10 秒。用法: functional.sh [每组显示几行]
. "$(dirname "$0")/env.sh"; cd "$SP/t"; ALL="round single password,spaces damage links busy misc selfcheck"
rm -rf "$SP"/wp/drive_c/hb-* "$SP/driveD/.hbx"
for t in $ALL; do (timeout 110 wine "$ET" "C:\\hb-$t" $t > out-$t.txt 2>&1; echo "[$t 退出码 $?]" >> out-$t.txt) & done; wait
for t in $ALL; do tail -n ${1:-30} out-$t.txt | cut -c1-700; done
! grep -L '退出码 0\]' $(printf 'out-%s.txt ' $ALL) | grep .
