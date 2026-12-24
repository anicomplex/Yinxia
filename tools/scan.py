# 扫描 NTFS 映像的原始字节，看隐藏之后还能不能搜到原来的内容和文件名，残留在哪种结构里。用法: scan.py 映像文件
import sys,struct
b=open(sys.argv[1],'rb').read()
words=["完整秘密夹","快速秘密夹","私密照片","表格.xlsx","后来加的隐私","子 目录","大文件.mp4","emoji","很长的目录名字","许多小文件","readme"]
tot={}
for w in words:
    n=w.encode('utf-16-le'); i=b.find(n)
    while i>=0:
        kind='其他'
        r=i//1024*1024
        if b[r:r+4]==b'FILE':
            used=struct.unpack_from('<I',b,r+24)[0]; flags=struct.unpack_from('<H',b,r+22)[0]
            kind='MFT记录'+('(在用)' if flags&1 else '(已删)')+('有效区' if i-r<used else '缝隙')
        else:
            r=i//4096*4096
            if b[r:r+4]==b'INDX':
                used=struct.unpack_from('<I',b,r+0x1c)[0]+0x18
                kind='目录索引块'+('有效区' if i-r<used else '缝隙')
        tot.setdefault(kind,{}); tot[kind][w]=tot[kind].get(w,0)+1
        i=b.find(n,i+2)
for k,v in tot.items(): print(k,v)
if not tot: print("没有任何残留")
for w in [b"MARKER-PLAINTEXT",b"MARKER-LATER",b"MARKER-STREAM"]: print("内容",w.decode(),b.count(w))
