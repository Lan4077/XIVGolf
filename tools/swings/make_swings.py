"""Builds XIVGolf/Swings/swings.json, the plugin's golf swings, from motion capture.

    python make_swings.py FOLDER_WITH_BVH ../../XIVGolf/Swings/swings.json

Needs numpy and four files of subject 64 (golf) from the CMU Graphics Lab Motion Capture Database, in BVH form:
64_04, 64_08, 64_10 and 64_13 (e.g. github.com/una-dinosauria/cmu-mocap, data/064).

The result isn't tied to a skeleton: it holds how each body part turns away from a T-pose, where feet, hips and lead arm
are, and an estimate of the club's turn (the recording has no club). One full swing per club, from takeaway to finish;
SwingTake.At makes the shorter swings of softer shots from it, and SwingFitter fits them to a character.
"""
import base64, gzip, json, os, struct, sys
import numpy as np

UP=np.array([0,1.,0]);S=0.0254/0.45   # up; CMU units to metres
nz=lambda v:v/np.maximum(np.linalg.norm(v,axis=-1,keepdims=True),1e-9)

def parse(fn):
    tok=open(fn).read().split(); p=0; J=[]; st=[]
    names=[];par=[];off=[];ch=[]
    i=0
    while tok[i]!='MOTION':
        t=tok[i]
        if t in('ROOT','JOINT'): names.append(tok[i+1]);par.append(st[-1] if st else -1);off.append(None);ch.append([]);cur=len(names)-1;i+=2
        elif t=='End': names.append(names[st[-1]]+'_End');par.append(st[-1]);off.append(None);ch.append([]);cur=len(names)-1;i+=2
        elif t=='{': st.append(cur);i+=1
        elif t=='}': st.pop();i+=1
        elif t=='OFFSET': off[st[-1]]=[float(x) for x in tok[i+1:i+4]];i+=4
        elif t=='CHANNELS': n=int(tok[i+1]);ch[st[-1]]=tok[i+2:i+2+n];i+=2+n
        else:i+=1
    nf=int(tok[i+2]);dt=float(tok[i+5]);d=np.array(tok[i+6:],float).reshape(nf,-1)
    return names,par,np.array(off),ch,d,dt
def rot(ax,a):
    a=np.radians(a);c,s=np.cos(a),np.sin(a);o=np.zeros_like(a);l=np.ones_like(a)
    m={'X':[[l,o,o],[o,c,-s],[o,s,c]],'Y':[[c,o,s],[o,l,o],[-s,o,c]],'Z':[[c,-s,o],[s,c,o],[o,o,l]]}[ax]
    return np.moveaxis(np.array(m),2,0)
def fk(fn):
    names,par,off,ch,d,dt=parse(fn);F=len(d);n=len(names)
    R=np.zeros((F,n,3,3));P=np.zeros((F,n,3));k=0
    for j in range(n):
        L=np.tile(np.eye(3),(F,1,1));t=np.tile(off[j],(F,1))
        for c in ch[j]:
            v=d[:,k];k+=1
            if c.endswith('position'): t[:,'XYZ'.index(c[0])]=v if c[0]!='_' else 0
            else: L=L@rot(c[0],v)
        if par[j]<0:R[:,j]=L;P[:,j]=t
        else:R[:,j]=R[:,par[j]]@L;P[:,j]=P[:,par[j]]+np.einsum('fij,fj->fi',R[:,par[j]],t)
    return names,par,off,R,P,dt

def m2q(m):
    K=np.array([[m[0,0]-m[1,1]-m[2,2],0,0,0],[m[0,1]+m[1,0],m[1,1]-m[0,0]-m[2,2],0,0],[m[0,2]+m[2,0],m[1,2]+m[2,1],m[2,2]-m[0,0]-m[1,1],0],[m[2,1]-m[1,2],m[0,2]-m[2,0],m[1,0]-m[0,1],m[0,0]+m[1,1]+m[2,2]]])/3
    w,v=np.linalg.eigh(K);return v[:,-1]

def aa(ax,a):
    x,y,z=nz(np.asarray(ax,float));c,s=np.cos(a),np.sin(a);C=1-c
    return np.array([[c+x*x*C,x*y*C-z*s,x*z*C+y*s],[y*x*C+z*s,c+y*y*C,y*z*C-x*s],[z*x*C-y*s,z*y*C+x*s,c+z*z*C]])

def rv(R):
    a=np.arccos(np.clip((np.trace(R)-1)/2,-1,1));v=np.array([R[2,1]-R[1,2],R[0,2]-R[2,0],R[1,0]-R[0,1]])
    if a<1e-6:return np.zeros(3)
    if a>np.pi-1e-3:
        w,e=np.linalg.eigh((R+R.T)/2);return e[:,-1]*a
    return nz(v)*a

def rexp(v):
    a=np.linalg.norm(v);return np.eye(3) if a<1e-9 else aa(v,a)

def ortho(M):
    u,_,v=np.linalg.svd(M);return u@v if np.linalg.det(u@v)>0 else u@np.diag([1,1,-1])@v

def unwrap(vs,start):
    out=vs.copy();pi2=2*np.pi
    for rng in(range(start,len(vs)),range(start,-1,-1)):
        prev=vs[start]
        for k in rng:
            v=vs[k];a=np.linalg.norm(v)
            if a>1e-6:
                c=[v,v-v/a*pi2];v=min(c,key=lambda q:np.linalg.norm(q-prev))
            out[k]=v;prev=v
    return out

MAP=dict(j_kosi='Hips',j_sebo_a='LowerBack',j_sebo_b='Spine',j_sebo_c='Spine1',j_kubi='Neck1',j_kao='Head')
for a,b in(('l','Left'),('r','Right')):
    MAP.update({'j_sako_'+a:b+'Shoulder','j_ude_a_'+a:b+'Arm','j_ude_b_'+a:b+'ForeArm','j_asi_a_'+a:b+'UpLeg','j_asi_b_'+a:b+'Leg','j_asi_c_'+a:b+'Leg','j_asi_d_'+a:b+'Foot'})

BODY=['j_kosi','j_sebo_a','j_sebo_b','j_sebo_c','j_kubi','j_kao']+[x+s for s in('_l','_r') for x in('j_sako','j_ude_a','j_ude_b','j_asi_a','j_asi_b','j_asi_d')]
#        name      take   lie putt
CLIPS=[('putter','64_13',70,True),('driver','64_10',52,False),('iron','64_04',59,False),('wedge','64_08',62,False)]
STEP=2   # every 2nd frame of the 120 Hz capture
def prep(take,lie,putt,cock=32,wrap=62):
    n,p,o,R,P,dt=fk(os.path.join(sys.argv[1],take+'.bvh'));ix=n.index;P=P*S;R0=R[0].copy();P0=P[0].copy();L_,R_=ix('LeftHand'),ix('RightHand')
    A=60;fl=P[A,ix('LeftFoot')]-P[A,ix('RightFoot')];fl[1]=0;fl=nz(fl);Y=np.array([fl,UP,np.cross(fl,UP)])
    cen=(P[A,ix('LeftFoot')]+P[A,ix('RightFoot')])/2;cen[1]=0
    # takeaway, top of the backswing, impact
    mid=(P[:,L_]+P[:,R_])/2;v=np.linalg.norm(np.gradient(mid,axis=0),axis=1)/dt;v[:12]=0;dst=np.linalg.norm(mid-mid[A],axis=1)
    if putt:x=(mid-mid[A])@fl;top=20+x[20:].argmin();imp=top+np.where(x[top:]>=0)[0][0]
    else:pk=v.argmax();imp=pk-30+dst[pk-30:pk+30].argmin();top=imp-60+mid[imp-60:imp,1].argmax()
    mv=np.where(dst[20:top]<(.012 if putt else .04))[0];tk=20+(mv[-1] if len(mv) else 0)
    top-=(imp-top)%STEP;tk-=(imp-tk)%STEP;end=min(len(P)-1,imp+int(1.05/dt));fr=np.arange(tk,end+1,STEP)
    delta=lambda f,b:Y@R[f,b]@R0[b].T
    rec={b:np.array([delta(f,ix(MAP[b])) for f in fr]) for b in BODY}
    gnd=min(P[A,ix('LeftFoot'),1],P[A,ix('RightFoot'),1])
    def pt(f,b):r=Y@(P[f,ix(b)]-cen);r[1]=P[f,ix(b)][1]-gnd;return r
    fp=[np.array([pt(f,b) for f in fr]) for b in('LeftUpLeg','RightUpLeg','LeftFoot','RightFoot','LeftArm','LeftHand','RightHand')]
    la=np.linalg.norm(P0[ix('LeftForeArm')]-P0[ix('LeftArm')])+np.linalg.norm(P0[L_]-P0[ix('LeftForeArm')])
    ext=np.array([min(np.linalg.norm(P[f,L_]-P[f,ix('LeftArm')])/la,.985) for f in fr])
    # the club: rigid in the average of both hands, smoothed, with more wrist at the top and finish than the hands show
    rng=range(tk-4,end+1);hs=[]
    for f in rng:
        Rl,Rr=[rexp(rv(delta(f,h)@delta(A,h).T)) for h in(L_,R_)];hs.append(Rl@rexp(rv(Rl.T@Rr)*.5))
    hs=np.array(hs);ker=np.hanning(9)[1:-1];ker/=ker.sum()
    hs=np.array([ortho(m) for m in np.stack([np.stack([np.convolve(np.pad(hs[:,i,j],3,'edge'),ker,'valid') for j in range(3)],1) for i in range(3)],1)])
    cl=np.array([hs[f-(tk-4)] for f in fr]);a=np.radians(lie)
    if not putt:
        nrm=np.array([0,-np.cos(a),-np.sin(a)]);tt=(fr-top)*dt;t=(fr-imp)*dt
        w1=np.where(tt<0,np.exp(-(tt/.3)**2),np.exp(-(tt/.13)**2));u=np.clip(t/.55-.12,0,1);w2=u*u*(3-2*u)
        cl=np.array([m@rexp(nrm*np.radians(cock*x-wrap*z)) for m,x,z in zip(cl,w1,w2)])
    leg=np.linalg.norm(P0[ix('LeftUpLeg')]-P0[ix('LeftFoot')])
    return dict(F=len(fr),top=(top-tk)//STEP,imp=(imp-tk)//STEP,lie=lie,leg=leg,rot=rec,fp=fp,ext=ext,club=cl,putt=putt)
def f16(x):return np.asarray(x,'<f2').tobytes()
def quats(ms):
    q=np.array([m2q(m) for m in ms])
    for i in range(1,len(q)):
        if q[i]@q[i-1]<0:q[i]=-q[i]
    return f16(q)
if __name__=='__main__':
    o=struct.pack('<4sBB',b'GSW2',len(BODY),len(CLIPS))
    for b in BODY:o+=bytes([len(b)])+b.encode()
    for name,take,lie,putt in CLIPS:
        c=prep(take,lie,putt);print(name,'frames',c['F'],'top',c['top'],'impact',c['imp'])
        o+=struct.pack('<HHHBff',c['F'],c['top'],c['imp'],c['putt'],lie,c['leg'])
        for b in BODY:o+=quats(c['rot'][b])
        for q in c['fp']:o+=f16(q)
        o+=f16(c['ext'])+quats(c['club'])
    json.dump({'about':'Golf swings for XIV Golf, made by tools/swings/make_swings.py. Motion: CMU Graphics Lab Motion Capture Database, subject 64.','data':base64.b64encode(gzip.compress(o,9,mtime=0)).decode()},open(sys.argv[2],'w',newline='\n'),indent=1);print(len(o),len(gzip.compress(o,9)))
