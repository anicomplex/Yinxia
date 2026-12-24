# 在真正的 NTFS 映像上测试附加数据流、硬链接；再隐藏一批文件，直接扫描磁盘原始字节找残留。三项同时跑，约 20 秒。
# 用法: ntfs.sh [ntfs-full] [ntfs-quick] [leave]
. "$(dirname "$0")/env.sh"; ALL=${*:-ntfs-full ntfs-quick leave}; lane base
one() {
  lane $1; D=/dev/shm/hb-disk-$1; mountpoint -q $D/mnt && umount $D/mnt; mkdir -p $D/mnt; rm -f $D/img
  truncate -s 400M $D/img; mkntfs -F -Q -L TEST $D/img >/dev/null 2>&1
  ntfs-3g -o streams_interface=windows,permissions,big_writes $D/img $D/mnt 2>&1 | grep -v "default user mapping"
  ln -sfn $D/mnt $LANE/dosdevices/e:; rm -rf $LANE/drive_c/hb-*
  WINEPREFIX=$LANE timeout 100 wine "$ET" 'C:\hb-n' $1 2>&1 | head -c 2500; [ ${PIPESTATUS[0]} = 0 ]; r=$?
  WINEPREFIX=$LANE timeout 20 $WS -w; sync; umount $D/mnt; [ $1 = leave ] && python3 -I "$T/scan.py" $D/img
  rm -rf $D; echo "[$1 退出码 $r]"
}
for m in $ALL; do one $m > "$SP/t/$m.txt" 2>&1 & done; wait
for m in $ALL; do cat "$SP/t/$m.txt"; done
