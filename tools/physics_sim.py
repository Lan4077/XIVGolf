# Python port of XIVGolf/Physics/Ball.cs (+ FlightModel.cs, SurfaceResolver.cs, SurfaceProfile.Defaults) for tuning
# physics offline against synthetic meshes (python3 + numpy). Keep in sync with those files when the model changes.
# Not ported: Sanitize (UI-range values pass through it unchanged) and the 90 s timeout for a ball moving without a shot.
# Run: python3 tools/physics_sim.py
import numpy as np, math

class S:
    Gravity=9.81; Radius=0.05; AirDrag=0.0047; Restitution=0.30; BounceFriction=0.80
    RollingResistance=0.15; MaxRestSlopeDegrees=8; StopSpeed=0.15; LandingSpeed=1.0
    MaxRollSlopeDegrees=60; TickRate=120; MaxLaunchSpeed=45; SpinPerLoftDegree=200; SpinPeakAngle=35; MaxSpinRpm=8000; SpinDecay=0.04; MagnusStrength=1.5; MaxLiftCoefficient=0.2; MaxSideSpinRpm=2000
    CaptureSpeed=5.0   # CourseSettings.CaptureSpeed (cup)
    MaxShotSeconds=90  # Ball.MaxShotSeconds

def V(*a): return np.array(a, dtype=float)
def norm(v): return v/np.linalg.norm(v)

class Hit:
    def __init__(s, p, n, d, mat=0): s.point=p; s.normal=n; s.distance=d; s.material=mat

class Mesh:
    def __init__(s): s.tris=[]; s.mats=[]; s.arr=None
    def quad(s, a,b,c,d, mat=0):
        s.tris.append((V(*a),V(*b),V(*c))); s.tris.append((V(*a),V(*c),V(*d))); s.mats+= [mat,mat]; s.arr=None
    def raycast(s, o, d, maxd):
        if s.arr is None:
            A=np.array([t[0] for t in s.tris]); B=np.array([t[1] for t in s.tris]); C=np.array([t[2] for t in s.tris])
            s.arr=(A,B-A,C-A)
        A,E1,E2=s.arr
        P=np.cross(d,E2); det=np.einsum('ij,ij->i',E1,P)
        ok=np.abs(det)>1e-12; inv=np.where(ok,1/np.where(ok,det,1),0)
        T=o-A; u=np.einsum('ij,ij->i',T,P)*inv
        Q=np.cross(T,E1); v=(Q@d)*inv; t=np.einsum('ij,ij->i',E2,Q)*inv
        m=ok&(u>=0)&(u<=1)&(v>=0)&(u+v<=1)&(t>=0)&(t<=maxd)
        if not m.any(): return None
        idx=np.where(m)[0]; i=idx[np.argmin(t[idx])]
        n=norm(np.cross(E1[i],E2[i]))
        if n@d>0: n=-n
        return Hit(o+d*t[i], n, t[i], s.mats[i])

def spin_rpm(launch, power):
    # Backspin grows with launch angle like a real club set (driver ~3000 rpm, wedge ~10000),
    # then fades to zero for near-vertical launches (no real club launches the ball like that).
    a=max(launch,0.0)
    f = a if a<=S.SpinPeakAngle else S.SpinPeakAngle*max(0.0,(90-a)/(90-S.SpinPeakAngle))
    return min(S.MaxSpinRpm, S.SpinPerLoftDegree*f)*power

# Surface profiles (mirror of SurfaceProfile.Defaults) and the known surface ids (low 5 bits of the material)
PROFILES={'Grass':(0.30,0.80,0.15,0.10,False),'Dirt':(0.35,0.70,0.12,0.0,False),'Stone':(0.55,0.30,0.05,0.0,False),
          'Sand':(0.05,1.50,0.80,0.70,False),'Snow':(0.10,1.20,0.45,0.50,False),'Water':(0.0,2.0,1.0,1.0,True),
          'Wood':(0.50,0.35,0.05,0.0,False),'Metal':(0.65,0.20,0.03,0.0,False),'HardFloor':(0.34,0.85,0.17,0.05,False),
          'Carpet':(0.15,1.00,0.30,0.30,False),'OutOfBounds':(0.0,2.0,1.0,1.0,True)}
KNOWN={2:'Grass',3:'Sand',4:'HardFloor',5:'Wood',6:'Metal',9:'Sand',10:'Carpet',11:'Snow',13:'Water'}
USER={}
def is_water(mat):
    # GameSurfaceResolver.IsWaterMaterial: 0x7400 (ground group 0x7000 + 0x400) also has both water bits but is ground
    idx=mat & 0x1F
    if idx==0x11: return False
    return idx==13 or ((mat & 0x2400)==0x2400 and idx==0 and (mat & 0x7000)!=0x7000)
def surface(mat):
    if is_water(mat) and (mat & 0x1F) not in USER: return ('Water',)+PROFILES['Water']+(False,)
    if mat & 0x8000 and (mat & 0x1F) not in USER and (mat & 0x1F)!=0x11: return ('Water',)+PROFILES['Water']+(False,)
    if mat & 0x200000: return ('OutOfBounds',S.Restitution,S.BounceFriction,S.RollingResistance,0.0,False,True)  # hazard only on rest
    idx=mat & 0x1F
    kind=USER.get(idx) or KNOWN.get(idx,'Default')
    if mat & 0x8000 and idx not in USER: kind='Water'
    if kind in PROFILES: return (kind,)+PROFILES[kind]+(False,)
    return ('Default',S.Restitution,S.BounceFriction,S.RollingResistance,0.0,False,False)

def slope(n): return math.degrees(math.acos(max(-1,min(1,n[1]))))
def hd(a,b): return math.hypot(b[0]-a[0], b[2]-a[2])

class Ball:
    def __init__(s, world):
        s.w=world; s.state='None'; s.pos=V(0,0,0); s.vel=V(0,0,0); s.hasc=False; s.cn=V(0,1,0)
        s.shot=None; s.lie=None; s.log=[]; s.spin=V(0,0,0); s.wind=V(0,0,0); s.surf='Default'; s.cup=None; s.lastpull=V(0,0,0)
    def place(s, p, snap=True):
        s.vel=V(0,0,0); s.spin=V(0,0,0); s.shot=None; s.hasc=False; s.lastpull=V(0,0,0)
        # From just above the point first (so a spot under a table doesn't snap onto its top), then from higher up.
        g=(s.w.raycast(p+V(0,0.5,0), V(0,-1,0), 100.5) or s.w.raycast(p+V(0,2,0), V(0,-1,0), 102)) if snap else None
        if g: s.hasc=True; s.cn=g.normal; s.pos=g.point+g.normal*S.Radius; s.state='Rolling'
        else: s.pos=p.copy(); s.state='Flying'
        s.lie=s.pos.copy()
    def hit(s, bearing, loft, power, side=0.0):
        if s.state!='Resting': return False
        b=math.radians(bearing); l=math.radians(loft)
        d=V(math.sin(b),0,-math.cos(b))*math.cos(l)+V(0,1,0)*math.sin(l)
        s.vel=d*power*S.MaxLaunchSpeed; s.state='Flying'; s.hasc=False; s.lastpull=V(0,0,0)
        rpm=spin_rpm(loft,power)
        h=V(math.sin(b),0,-math.cos(b)); s.spin=np.cross(h,V(0,1,0))*(rpm*2*math.pi/60)
        s.spin=s.spin+V(0,-side*S.MaxSideSpinRpm*power*2*math.pi/60,0)
        s.shot=dict(start=s.pos.copy(),carry=None,bounces=0,apex=0,dur=0,fin=False,air=0)
        return True
    def step(s, dt):
        if s.state not in ('Rolling','Flying'): return
        g=V(0,-S.Gravity,0)
        if s.state=='Flying': s.lastpull=V(0,0,0)
        if s.state=='Rolling': s.roll(dt,g)
        if s.state in ('Rolling','Flying'):
            if s.state=='Flying':
                s.vel=s.vel+s.accel(g)*dt
                s.spin=s.spin*math.exp(-S.SpinDecay*dt)
                if s.shot and s.shot['carry'] is None: s.shot['air']+=dt
            s.move(s.vel*dt)
        if s.shot and not s.shot['fin']:
            s.shot['dur']+=dt; s.shot['apex']=max(s.shot['apex'], s.pos[1]-s.shot['start'][1]); s.shot['total']=hd(s.shot['start'],s.pos)
        if s.cup and s.try_capture(): return
        if s.pos[1] < s.lie[1]-300: raise Exception('lost')   # Ball.LoseBall; here a failed test
        if s.shot and not s.shot['fin'] and s.shot['dur']>S.MaxShotSeconds:
            s.vel=V(0,0,0)
            if s.hasc: s.rest()
            else: s.lose()   # never rest in mid-air
    def accel(s, g):   # FlightModel.Acceleration
        v=s.vel-s.wind; sp=np.linalg.norm(v); a=g-S.AirDrag*sp*v
        w=np.linalg.norm(s.spin)
        if w>1e-3 and sp>0.5:
            m=np.cross(s.spin,v); ml=np.linalg.norm(m)
            if ml>1e-6:
                S_=0.0214*w/sp; cl=min(S.MaxLiftCoefficient, S.MagnusStrength*S_)
                a=a+(m/ml)*(0.01869*cl*sp*sp)
        return a
    def roll(s, dt, g):
        r=S.Radius; pd=-s.cn if s.hasc else V(0,-1,0)
        gr=s.w.raycast(s.pos, pd, r+0.03)
        if gr is None or slope(gr.normal)>S.MaxRollSlopeDegrees:
            s.state='Flying'; s.hasc=False; s.lastpull=V(0,0,0); return
        s.hasc=True; s.cn=gr.normal; n=gr.normal
        surf=surface(gr.material); s.surf=surf[0]; s.onrest=surf[6]
        if surf[5]: s.hazard(); return
        s.pos=gr.point+n*r
        v=s.vel-(s.vel@n)*n
        ng=-(g@n); sg=g+ng*n
        pull=np.linalg.norm(sg)*5/7; slow=np.linalg.norm(v)<S.StopSpeed
        # pull flipped under a slow ball that moved WITH the old pull: bottom of a V-shaped dip (against it = over a ridge)
        valley=slow and float(s.lastpull@sg)<0 and float(s.lastpull@s.vel)>0; s.lastpull=sg
        hold=valley or slope(n)<=S.MaxRestSlopeDegrees or pull<=surf[3]*ng
        if slow and hold:
            s.vel=V(0,0,0); s.rest(); return
        v=v+sg*(5/7)*dt
        res=surf[3]*ng*dt; sp=np.linalg.norm(v)
        v=V(0,0,0) if sp<=res else v*((sp-res)/sp)
        s.vel=v
    def move(s, disp):
        r=S.Radius; rem=disp
        for i in range(4):
            L=np.linalg.norm(rem)
            if L<1e-6: return
            d=rem/L; h=s.w.raycast(s.pos,d,L+r)
            if h is None: s.pos=s.pos+rem; return
            c=h.point+h.normal*r; tr=min(np.linalg.norm(c-s.pos),L); s.pos=c
            sb=np.linalg.norm(s.vel); s.collide(h)
            left=L-tr
            rem=s.vel*(left/sb) if sb>1e-6 and left>0 else V(0,0,0)
            if not s.vel.any(): return
    def collide(s,h):
        n=h.normal; vn=s.vel@n
        if vn>=0: return
        s.spin=V(0,0,0)
        surf=surface(h.material); s.surf=surf[0]; s.onrest=surf[6]
        if surf[5]: s.hasc=True; s.cn=n; s.hazard(); return
        e,bf,rr,soft=surf[1],surf[2],surf[3],surf[4]
        cap=2/7+min(max(soft,0),1)*(5/7)
        vt=s.vel-vn*n; rollable=slope(n)<=S.MaxRollSlopeDegrees
        if s.state=='Rolling' and rollable and s.hasc and n@s.cn>0.866:
            sp=np.linalg.norm(s.vel); tl=np.linalg.norm(vt)
            s.vel=vt*(sp/tl) if tl>1e-6 else V(0,0,0); s.cn=n; s.hasc=True; return
        if s.state=='Flying' and s.shot and s.shot['carry'] is None: s.shot['carry']=hd(s.shot['start'],s.pos)
        if -vn<S.LandingSpeed and rollable:
            ts=np.linalg.norm(vt)
            if ts>1e-6: vt=vt*((ts-min(ts*cap,bf*-vn))/ts)
            s.vel=vt; s.state='Rolling'; s.hasc=True; s.cn=n; return
        if s.shot: s.shot['bounces']+=1
        ts=np.linalg.norm(vt)
        if ts>1e-6:
            loss=min(ts*cap,bf*(1+e)*-vn); vt=vt*((ts-loss)/ts)
        s.vel=vt+n*(-vn*e); s.state='Flying'; s.hasc=False; s.lastpull=V(0,0,0)
    def try_capture(s):
        c,r,cap=s.cup; d=s.pos-c; h=d[1]; lat=math.hypot(d[0],d[2])
        if not (s.shot and not s.shot['fin']): return False
        if lat>r or h>S.Radius+0.2 or h<-1: return False
        if math.hypot(s.vel[0],s.vel[2])>cap: return False
        s.vel=V(0,0,0); s.state='InHole'; s.pos=c-V(0,0.05,0)
        if s.shot and not s.shot['fin']: s.shot['fin']=True; s.shot['holed']=True
        return True
    def hazard(s):
        s.vel=V(0,0,0); s.spin=V(0,0,0)
        if s.shot and not s.shot['fin']:
            if s.shot['carry'] is None: s.shot['carry']=hd(s.shot['start'],s.pos)
            s.shot['fin']=True; s.shot['hazard']=s.pos.copy(); s.shot['total']=0
            s.pos=s.lie.copy(); s.state='Rolling'; s.hasc=False; s.lastpull=V(0,0,0)
        else:
            s.state='Resting'; s.lie=s.pos.copy()
    def lose(s):
        if s.shot and not s.shot['fin']: s.shot['fin']=True; s.shot['lost']=True; s.shot['total']=0
        s.pos=s.lie.copy(); s.vel=V(0,0,0); s.spin=V(0,0,0); s.state='Rolling'; s.hasc=False; s.lastpull=V(0,0,0)
    def rest(s):
        if s.hasc and getattr(s,'onrest',False): s.hazard(); return
        s.state='Resting'; s.lie=s.pos.copy()
        if s.shot and not s.shot['fin']:
            s.shot['fin']=True; s.shot['total']=hd(s.shot['start'],s.pos)
            if s.shot['carry'] is None: s.shot['carry']=s.shot['total']
    def run(s, maxt=120):
        dt=1/S.TickRate; t=0; miny=1e9
        while s.state in ('Rolling','Flying') and t<maxt:
            s.step(dt); t+=dt; miny=min(miny,s.pos[1])
        return t, miny

def tessellated_plane(m, x0,x1,z0,z1, h, n=20):
    xs=np.linspace(x0,x1,n+1); zs=np.linspace(z0,z1,n+1)
    for i in range(n):
        for j in range(n):
            a=(xs[i],h(xs[i],zs[j]),zs[j]); b=(xs[i],h(xs[i],zs[j+1]),zs[j+1])
            c=(xs[i+1],h(xs[i+1],zs[j+1]),zs[j+1]); d=(xs[i+1],h(xs[i+1],zs[j]),zs[j])
            m.quad(a,b,c,d)

def flat_world():
    m=Mesh(); m.quad((-400,0,-400),(-400,0,400),(400,0,400),(400,0,-400)); return m

def report(name, b, t, miny):
    sh=b.shot or {}
    print(f"{name:38s} state={b.state:8s} t={t:6.2f}s pos=({b.pos[0]:7.2f},{b.pos[1]:6.3f},{b.pos[2]:8.2f}) "
          f"carry={sh.get('carry') or 0:6.1f} total={sh.get('total',0) or 0:6.1f} apex={sh.get('apex',0):5.1f} bounces={sh.get('bounces',0)} minY={miny:.3f}")

# 1 flat placement
b=Ball(flat_world()); b.place(V(0,5,0)); t,my=b.run(); report("place on flat", b,t,my)
# 2 drive
for loft,pw in [(12,1.0),(20,1.0),(45,0.5),(60,0.3)]:
    b=Ball(flat_world()); b.place(V(0,0,0)); b.run(); b.hit(0,loft,pw); t,my=b.run(); report(f"shot loft {loft} power {pw}", b,t,my)
# 3 putt
for pw in [0.02,0.05,0.1]:
    b=Ball(flat_world()); b.place(V(0,0,0)); b.run(); b.hit(90,0,pw); t,my=b.run()
    v=pw*S.MaxLaunchSpeed; report(f"putt {pw} (theory {v*v/(2*0.15*9.81):.1f})", b,t,my)
# 4 slopes: ramp of given angle along +x rising
for ang in [5,10,11,13,15,25]:
    m=Mesh(); k=math.tan(math.radians(ang))
    tessellated_plane(m,-20,40,-10,10, lambda x,z: max(0,x)*k, n=30)
    m.quad((-400,-0.001,-400),(-400,-0.001,400),(-20,-0.001,400),(-20,-0.001,-400))
    b=Ball(m); b.place(V(20,50,0)); t,my=b.run(); report(f"placed on {ang} deg slope at x=20", b,t,my)
# 5 bumpy terrain putt/roll
m=Mesh(); tessellated_plane(m,-60,60,-60,60, lambda x,z: 0.3*math.sin(x*0.3)+0.2*math.cos(z*0.25), n=60)
b=Ball(m); b.place(V(-40,5,0)); b.run(); report("bumpy settle", b, 0, 0); b.hit(90,0,0.15); t,my=b.run(); report("bumpy roll", b,t,my)
b=Ball(m); b.place(V(-40,5,0)); b.run(); b.hit(90,30,0.4); t,my=b.run(); report("bumpy chip", b,t,my)
# 6 wall
m=flat_world(); m.quad((10,0,-50),(10,5,-50),(10,5,50),(10,0,50))
b=Ball(m); b.place(V(0,0,0)); b.run(); b.hit(90,5,0.3); t,my=b.run(); report("hit into wall at x=10", b,t,my)
# 7 hard hit straight down / tunnelling check
b=Ball(flat_world()); b.place(V(0,0,0)); b.run(); b.hit(0,-80,1.0); t,my=b.run(); report("hit into ground", b,t,my)
# 8 drop from height
b=Ball(flat_world()); b.place(V(0,30,0), snap=False); t,my=b.run(); report("drop from 30y", b,t,my)

# 9 surfaces: strips of different material along -Z (north) after an 80y grass fairway (20deg/80% carries ~88y)
def strip_world(mat_after):
    m=Mesh(); m.quad((-400,0,-80),(-400,0,400),(400,0,400),(400,0,-80),mat=2)       # grass
    m.quad((-400,0,-600),(-400,0,-80),(400,0,-80),(400,0,-600),mat=mat_after)       # test surface
    return m
for name,mat in [('grass',2),('default',0x7001),('sand 0x7009',0x7009),('wood 0x7005',0x7005),('metal 0x7006',0x7006),('floor 0x7004',0x7004),('carpet 0x700A',0x700A),('fishable',0x8000|1),('unlandable',0x200000|0x7004),('snow 0x700B',0x700B)]:
    b=Ball(strip_world(mat)); b.place(V(0,0,0)); b.run(); b.hit(0,20,0.8); t,my=b.run()
    sh=b.shot
    print(f"20deg/80% landing on {name:14s}: carry {sh['carry']:6.1f} total {sh.get('total',0):6.1f} bounces {sh['bounces']} hazard={'hazard' in sh}")
for name,mat in [('grass',2),('wood',0x7005),('metal',0x7006),('carpet',0x700A),('sand',0x7009)]:
    m=Mesh(); m.quad((-400,0,-400),(-400,0,400),(400,0,400),(400,0,-400),mat=mat)
    b=Ball(m); b.place(V(0,0,0)); b.run(); b.hit(0,0,0.1); b.run()
    print(f"10% putt on {name:7s}: {b.shot['total']:5.1f} y")

# OOB strip only partly under the landing zone: ball lands on OOB then rolls off it onto grass -> no miss
m=Mesh(); m.quad((-400,0,-80),(-400,0,400),(400,0,400),(400,0,-80),mat=0x7002)
m.quad((-400,0,-95),(-400,0,-80),(400,0,-80),(400,0,-95),mat=0x200000|0x7004)
m.quad((-400,0,-600),(-400,0,-95),(400,0,-95),(400,0,-600),mat=0x7002)
b=Ball(m); b.place(V(0,0,0)); b.run(); b.hit(0,20,0.8); b.run(); print("lands on OOB strip, rolls off:", 'hazard' in b.shot, round(b.shot['total'],1), b.surf)
# OOB plateau: ball stops on it -> miss
b=Ball(strip_world(0x200000|0x7002)); b.place(V(0,0,0)); b.run(); b.hit(0,20,0.8); b.run(); print("stops on OOB:", 'hazard' in b.shot, b.state, b.pos.round(2))

# 10 cup: putts from 10 y at different power / aim offsets (cup radius 0.15, capture S.CaptureSpeed y/s)
print("putts from 10y at a cup r=0.15:")
for pw in [0.12,0.13,0.14,0.16,0.18]:
    row=[]
    for off in [0.0,0.1,0.2]:
        m=Mesh(); m.quad((-400,0,-400),(-400,0,400),(400,0,400),(400,0,-400),mat=0x7002)
        b=Ball(m); b.cup=(V(0,0,-10),0.15,S.CaptureSpeed); b.place(V(off,0,0)); b.run(); b.hit(0,0,pw); b.run()
        row.append('IN ' if b.state=='InHole' else f"{-b.pos[2]:4.1f}")
    print(f"  power {pw:.2f}: offsets 0/0.1/0.2y ->", row)
# chip landing directly in the cup
m=Mesh(); m.quad((-400,0,-400),(-400,0,400),(400,0,400),(400,0,-400),mat=0x7002)
b=Ball(m); b.place(V(0,0,0)); b.run(); b.hit(0,60,0.3); b.run(); land=b.shot['carry']
b=Ball(m); b.cup=(V(0,0,-land),0.15,S.CaptureSpeed); b.place(V(0,0,0)); b.run(); b.hit(0,60,0.3); b.run()
print(f"chip 60deg/30% landing on the cup at {land:.1f}y:", b.state, "(fast impact bounces out unless slow)")

# 11 water flags: user-reported water materials must be water, ground must not
for m in [0x606400,0xA06400,0x20700D,0xB400,0xBC00]:
    assert surface(m)[0]=='Water', hex(m)
for m in [0x7002,0x7003,0x7004,0x7005,0x6005,0x200000|0x7004,0x207011,0x206406]:
    assert surface(m)[0]!='Water', hex(m)
print("water flag classification ok")

# 12 V-shaped dips: sides too steep to hold the ball on their own; it must still come to rest at the bottom
for deg in [13,15,18]:
    k=math.tan(math.radians(deg)); m=Mesh()
    m.quad((-20,20*k,-20),(-20,20*k,20),(0,0,20),(0,0,-20)); m.quad((0,0,-20),(0,0,20),(20,20*k,20),(20,20*k,-20))
    b=Ball(m); b.place(V(1.0,1,0)); t,my=b.run(); report(f"placed in a {deg} deg V-dip", b,t,my)
