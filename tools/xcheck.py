# 用 Python 的加密库独立核对：scrypt（含 RFC 7914 官方向量）和加密文件格式。用法: . tools/env.sh; $SP/venv/bin/python tools/xcheck.py
import subprocess,hashlib,os,sys,glob
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
ET=os.environ['ET']
def run(*a): return subprocess.run(['wine',ET,r'C:\hb-x',*map(str,a)],capture_output=True,text=True).stdout.strip()
# RFC 7914 官方测试向量 + 随机参数，对照 Python 自带的 OpenSSL scrypt
cases=[(b'',b'',4,1,1,64),(b'password',b'NaCl',10,8,16,64),(b'pleaseletmein',b'SodiumChloride',14,8,1,64)]
import random; random.seed(5)
for i in range(4): cases.append((os.urandom(random.randint(1,90)),os.urandom(random.randint(1,70)),random.randint(1,12),random.randint(1,9),random.randint(1,3),random.randint(1,100)))
cases.append(('密码123'.encode(),os.urandom(32),17,8,1,32))   # 正式使用的参数
rfc={0:'77d6576238657b203b19ca42c18a0497',1:'fdbabe1c9d3472007856e7190d01e9fe',2:'7023bdcb3afd7348461c06cd81fd38eb'}
for i,(p,s,n,r,q,l) in enumerate(cases):
    out,ms=run('scrypt',p.hex() or '-',s.hex() or '-',n,r,q,l).split()
    want=hashlib.scrypt(p,salt=s,n=1<<n,r=r,p=q,dklen=l,maxmem=1<<30).hex()
    assert out==want,(i,out,want)
    if i in rfc: assert out.startswith(rfc[i])
    print('scrypt N=2^%d r=%d p=%d 一致  %s ms'%(n,r,q,ms))
run('blob')
d=os.environ['WINEPREFIX']+'/drive_c/hb-x/'
for f in sorted(glob.glob(d+'blob*.plain')):
    b=open(f[:-6],'rb').read(); key=open(f[:-6]+'.key','rb').read(); plain=open(f,'rb').read()
    C=1<<20; out=b''; i=0; n=max(1,-(-len(plain)//C)); at=0
    while i<n:
        c=min(C,len(plain)-i*C)+16; nonce=i.to_bytes(8,'little')+(1 if i==n-1 else 0).to_bytes(4,'little')
        out+=AESGCM(key).decrypt(nonce,b[at:at+c],None); at+=c; i+=1
    assert out==plain and at==len(b); print('AES-256-GCM 文件 %d 字节：Python 能独立解开，内容一致'%len(plain))
