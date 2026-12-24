# 以普通用户身份再跑一遍功能测试和 NTFS 测试（root 不受文件权限限制，有的问题只有这样才暴露）。约 40 秒。
# “保险箱不许列目录”这一项要关掉：Wine 打不开没有这个权限的文件夹，而 Windows 可以按路径存取。
. "$(dirname "$0")/env.sh"; N=hbtester; ALL="round single password,spaces damage links busy misc selfcheck ntfs-full ntfs-quick"
id $N >/dev/null 2>&1 || useradd -m $N; I=$(id -u $N); mkdir -p /run/user/$I; chown $N /run/user/$I; chmod 700 /run/user/$I
lane base; L=/dev/shm/hb-user; D=/dev/shm/hb-user-disk
as() { setpriv --reuid=$N --regid=$N --clear-groups env HOME=/home/$N WINEPREFIX=$L XDG_RUNTIME_DIR=/run/user/$I DISPLAY= HB_KEEP_LISTING=1 "$@"; }
if [ ! -d $L ]; then cp -a /dev/shm/hb-base $L; mkdir -p $L-d; ln -sfn $L-d $L/dosdevices/d:; chown -hR $N $L $L-d; (cd $L; as timeout 60 wine wineboot -u >/dev/null 2>&1); fi
mountpoint -q $D/mnt && umount $D/mnt; rm -rf $D $L/drive_c/hb-* $L-d/.hbx; mkdir -p $D/mnt; truncate -s 900M $D/img; mkntfs -F -Q -L TEST $D/img >/dev/null 2>&1
ntfs-3g -o streams_interface=windows,permissions,big_writes,allow_other $D/img $D/mnt 2>&1 | grep -v "default user mapping"; chown $N $D/mnt
ln -sfn $D/mnt $L/dosdevices/e:; cp "$SP/t/EngineTests.exe" "$SP/t/words.txt" $L/drive_c/; cd $L/drive_c; O=$SP/t
one() { as timeout 110 wine 'C:\EngineTests.exe' "C:\\hb-$1" $1 > $O/user-$1.txt 2>&1; echo "[$1 退出码 $?]" >> $O/user-$1.txt; }
for t in $ALL; do [ $t = ntfs-quick ] && continue; { one $t; [ $t = ntfs-full ] && one ntfs-quick; } & done; wait
echo "身份: $(as id -un)"; for t in $ALL; do tail -n ${1:-30} $O/user-$t.txt | cut -c1-900; done
as timeout 20 $WS -w; umount $D/mnt; rm -rf $D
! grep -L '退出码 0\]' $(printf "$O/user-%s.txt " $ALL) | grep .
