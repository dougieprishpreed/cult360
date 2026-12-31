#!/usr/bin/env python3
"""The console's microcode of particle.frag and particlepolar.frag against the game's own maths (in the WSL distro).

    python3 tools/check_particle_shader.py [-v]

Compiles both with the toolchain build.sh uses, runs them in xost's simulator at random points and compares colour and
discard with COTL/FX_ParticleMaster_A's pixel program, written out below from its disassembly. Run it after a change to
either shader: xost has compiled correct GLSL wrongly before.
"""
import sys, math, random, subprocess, struct
sys.path.insert(0,'/opt/ctr360-xsdk/xsdk/xenos-toolchain'); sys.path.insert(0,'/opt/ctr360-xsdk/vulkan4xenon/tools')
from pathlib import Path
import xdis.simulate as sim, build_shaders as bs
X=Path('/opt/ctr360-xsdk/xsdk/xenos-toolchain')
G='/opt/ctr360-xsdk/glslang/build-host/StandAlone/glslang'
D=str(Path(__file__).resolve().parent.parent/'console/xsdk/shaders')+'/'
def tex(slot,u,v):
    r=0.5+0.5*math.sin(3.1*u+1.7*v+slot*2.3)*math.cos(2.3*v-1.1*u+slot)
    return [r,0.5+0.5*math.sin(u*2+slot),0.5+0.5*math.cos(u*3+slot),0.6+0.4*math.sin(u*5+slot)]
sat=lambda x:max(0.0,min(1.0,x))
def ref(col,uv,bl,P,slots):
    p=[P[i*4:i*4+4] for i in range(7)]
    def place(st,polar):
        sx,sy=uv[0]*st[0],uv[1]*st[1]
        if polar:
            qx,qy=sx-p[3][0],sy-p[3][1]
            sx,sy=math.sqrt(qx*qx+qy*qy)*p[3][2],math.atan2(qx,qy)*p[3][3]
        return sx+st[2],sy+st[3]
    a=place(p[1],p[6][0]); na=tex(slots[2],a[0]+bl[2],a[1]+bl[2])[0]
    b=place(p[2],p[6][1]); nb=tex(slots[3],*b)[0]
    v=tex(slots[0],uv[0]*p[0][0]+p[0][2],uv[1]*p[0][1]+p[0][3])[0]
    for n,k in ((na,p[5][0]),(nb,p[5][1])):
        m,s=max(k,0),max(-k,0)
        if s: v=sat(v-s*2*n)
        if m: v=sat(v*(1+m*(2*n-1)))
    z=1-p[4][0]*bl[0]; w=max(p[4][1]*bl[1],1e-4); lo=z-w/2
    y=((v-lo)/w-lo)/w
    g=tex(slots[1],sat((v+p[4][3]-z)*p[4][2]),0.0)
    al=1.0 if p[6][2] else g[3]*sat(y)*col[3]
    return y,[sat(g[c]*col[c]*p[5][2])*al for c in range(3)]+[al*p[6][3]]
random.seed(5)
for name in ('particle','particlepolar'):
    spv='/tmp/%s.spv'%name; subprocess.run([G,'-V',D+name+'.frag','-o',spv],check=True,stdout=subprocess.DEVNULL)
    cont,lits,res,_=bs.lower(X,Path(spv).read_bytes(),name,True)
    if '-v' in sys.argv: print(name,len(cont),'resources',res,'literals',len(lits))
    base={r:list(v) for r,v in lits}
    push=[r for r in res if 'push' in r[0]]; smp={r[1]:r[3] for r in res if 'sampler' in r[0] or 'texture' in r[0] or 'image' in r[0]}
    if len(smp)!=4 or not push: print('resources?',res); continue
    worst=0; kills=0; badkill=0; n=0; shown=0
    for t in range(1500):
        P=[0.0]*28
        P[0:4]=[random.uniform(.5,2),random.uniform(.5,2),random.uniform(-1,1),random.uniform(-1,1)]
        P[4:8]=[random.uniform(.3,3),random.uniform(.3,3),random.random(),random.random()]
        P[8:12]=[random.uniform(.3,3),random.uniform(.3,3),random.random(),random.random()]
        P[12:16]=[random.uniform(.2,.8),random.uniform(.2,.8),2*random.uniform(.3,2),random.choice([1,2,3])*0.159236]
        P[16:20]=[random.uniform(.3,1),random.uniform(.05,1),random.uniform(.5,2),random.uniform(-.3,.3)]
        k=t%3; i1,i2=random.random(),random.random()
        P[20:24]=[[i1,-i2],[-i1,i2],[-i1,0]][k]+[random.choice([1,1,2.5]),0]
        if name=='particlepolar': P[24:26]=[[1,0],[0,1],[1,1]][(t//3)%3]
        P[26]=float(t%7==0); P[27]=float(t%5!=0)
        col=[random.random() for _ in range(4)]; bl=[random.uniform(.3,1),random.uniform(.2,1),random.uniform(0,.5),1.0]; uv=[random.random(),random.random()]
        const=dict(base)
        for r in push:   # (kind, set, binding, first register, count, ...): the block from its start, 16 bytes of viewport first
            blk=[0,0,0,0]+P
            for q in range(r[4]): const[r[3]+q]=blk[(q)*4:(q)*4+4] if len(blk)>=(q+1)*4 else [0]*4
        y,want=ref(col,uv,bl,P,[0,1,2,3])
        inv={v:s for s,v in smp.items()}
        out=sim.run(cont,{0:col,1:uv+[0,0],2:bl},const,texture_fetch=lambda s,c:tex(inv[s],c[0],c[1]))
        if abs(y-0.01)<2e-3: continue
        n+=1
        if out.killed!=(y<0.01): badkill+=1; 
        if y<0.01: kills+=1; continue
        got=list(out.exports.values())[0]
        e=max(abs(a-b) for a,b in zip(got,want))
        if e>worst: worst=e
        if e>0.01 and shown<2: shown+=1; print('  off',t,[round(x,4) for x in got],[round(x,4) for x in want])
    print(name,'points',n,'discarded',kills,'wrongly kept or discarded',badkill,'largest difference %.6f'%worst)
