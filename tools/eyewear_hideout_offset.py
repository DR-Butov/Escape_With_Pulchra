"""Where glasses go on her hideout model: the EFT head bone of her raid model (pulchra.mesh) expressed in the Bip001 Head
of her hideout model (pulchra_hideout.mesh), found by matching their head vertices by UV (the same ZZZ face).
Prints the constants for EyewearFit.HideoutHead.  Usage: eyewear_hideout_offset.py <model folder>
"""
import struct, sys, numpy as np
sys.path.insert(0, __import__('os').path.dirname(__import__('os').path.abspath(__file__)))
import eyewear_fit
def hideout(path):
    f=open(path,'rb'); assert f.read(4)==b'PLHM'; struct.unpack('<i',f.read(4))
    ints=lambda n: struct.unpack(f'<{n}i',f.read(4*n)); fl=lambda n: np.frombuffer(f.read(4*n),'<f4').astype(float)
    nb=ints(1)[0]; bones=[];binds=[]
    for _ in range(nb):
        bones.append(f.read(ints(1)[0]).decode()); binds.append(fl(16).reshape(4,4))
    n=ints(1)[0]; v=fl(3*n).reshape(-1,3); fl(3*n); uv=fl(2*n).reshape(-1,2)
    w=np.frombuffer(f.read(32*n),'<i4').reshape(n,8); idx=w[:,:4]; wt=w[:,4:].view('<f4')
    return bones,binds,v,uv,idx,wt
# raid reader without bpy: copy of read_model
def raid(path):
    f=open(path,'rb'); assert f.read(4)==b'PLCH'
    ints=lambda n: struct.unpack(f'<{n}i',f.read(4*n)); fl=lambda n: np.frombuffer(f.read(4*n),'<f4').astype(float)
    text=lambda: f.read(ints(1)[0]).decode()
    ver,count,nb=ints(3); bones=[];binds=[]
    for _ in range(nb): bones.append(text()); binds.append(fl(16).reshape(4,4))
    for _ in range(ints(1)[0]): text(); fl(1)
    for _ in range(ints(1)[0] if ver>=5 else 0): text(); fl(3)
    v=fl(count*3).reshape(-1,3); fl(count*3); uv=fl(count*2).reshape(-1,2)
    d=np.frombuffer(f.read(32*count),'<i4').reshape(count,8); return bones,binds,v,uv,d[:,:4],d[:,4:].view('<f4')
M=sys.argv[1].rstrip('/')+'/'
rb,rbi,rv,ruv,ri,rw=raid(M+'pulchra.mesh'); hb,hbi,hv,huv,hi,hw=hideout(M+'pulchra_hideout.mesh')
print('raid',len(rv),'hideout',len(hv))
rh=[i for i,b in enumerate(rb) if b.split('/')[-1]=='Base HumanHead'][0]; hh=[i for i,b in enumerate(hb) if b.split('/')[-1]=='Bip001 Head'][0]
def head(idx,wt,h): return np.where(((idx==h)*wt).sum(1)>0.98)[0]
ra=head(ri,rw,rh); ha=head(hi,hw,hh); print('head verts',len(ra),len(ha))
key=lambda uv,i: (round(uv[i,0],4),round(uv[i,1],4))
hk={}
for i in ha: hk.setdefault(key(huv,i),[]).append(i)
P=[];Q=[]
for i in ra:
    c=hk.get(key(ruv,i))
    if c and len(c)==1: P.append(rv[i]); Q.append(hv[c[0]])
P=np.array(P);Q=np.array(Q); print('pairs',len(P))
mp,mq=P.mean(0),Q.mean(0); A=(Q-mq).T@(P-mp); U,s,Vt=np.linalg.svd(A); d=np.sign(np.linalg.det(U@Vt))
D=np.diag([1,1,d]); R=U@D@Vt; sc=(s*np.diag(D)).sum()/((P-mp)**2).sum()
T=np.eye(4); T[:3,:3]=sc*R; T[:3,3]=mq-sc*R@mp
err=np.linalg.norm((P@T[:3,:3].T+T[:3,3])-Q,axis=1)
print('det',d,'scale',sc,'err mm median/max',np.median(err)*1000,err.max()*1000)
O=np.linalg.inv(np.linalg.inv(hbi[hh]))@T@np.linalg.inv(rbi[rh])
np.set_printoptions(suppress=True,precision=6); print('offset (EFT head local -> Bip001 Head local)\n',O)
p, q, sc = eyewear_fit.decompose(O)
print("position", " ".join(f"{v:.6f}f" for v in p)); print("rotation", " ".join(f"{v:.7f}f" for v in q)); print("scale", " ".join(f"{v:.6f}f" for v in sc))
