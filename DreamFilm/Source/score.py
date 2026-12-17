"""Original score and Foley for Beyond Five Seconds. Run from project root."""
import numpy as np
from scipy.signal import butter,sosfilt,fftconvolve
from scipy.io.wavfile import write
from pathlib import Path
sr=48000
rng=np.random.default_rng(4189)
out=np.zeros((sr*68,2),np.float32)
pi=np.pi
def time(d):return np.arange(int(d*sr))/sr
def noise(t,low,high):
    b=butter(2,[low,high],btype='bandpass',fs=sr,output='sos')
    a=sosfilt(b,rng.standard_normal(len(t)))
    return a/(np.std(a)+1e-8)
def put(start,x,g,pan=0):
    n=int(start*sr)
    size=min(len(x),len(out)-n)
    if size>0:
        out[n:n+size]+=x[:size,None]*(g*np.array([np.cos((pan+1)*pi/4),np.sin((pan+1)*pi/4)]))
def hz(n):return 440*2**((n-69)/12)
def key(at,n,g=.1,pan=0,bell=False):
    f=hz(n)
    dur=5 if bell else min(9,6.8*(360/f)**.37)
    t=time(dur)
    x=t*0
    for k,a in enumerate([1,.44,.25,.153,.087,.034,.017,.008]):
        if f*(k+1)>15000:break
        h=f*((k+1)*np.sqrt(1+.00014*(k+1)**2) if not bell else [1,2.003,2.71,4.13,5.01,6.24,7.1,8][k])
        x+=a*np.sin(2*pi*h*t+.13*k)*np.exp(-(3.8+1.42*k)*t/dur)*(.81+.19*np.cos(t*(k+2)*2.9))
    x+=noise(t,200,2600)*.032*np.exp(-55*t)
    x*=(1-np.exp(-t*(235 if bell else 105)))*np.minimum((dur-t)*6,1)
    put(at,x,g,pan)
    put(at+.012,x,.24*g,-pan)
def cloud(at,notes,d,g):
    t=time(d)
    env=np.sin(pi*t/d)**1.75
    for i,n in enumerate(notes):
        f=hz(n)
        for offset in [-1,1]:
            ph=2*pi*f*(1+offset*.00154)*t+rng.uniform(0,6)+.17*np.sin(4*t+i)
            s=np.sin(ph)+.23*np.sin(2*ph+.5)+.10*np.sin(3*ph+.1)+.05*np.sin(5*ph)
            put(at,s*env*(1+.16*np.sin(t*1.8+i)),g/(1+.22*i),offset*.68)
def breath(at,d,lo,hi,g,pan=0):
    t=time(d)
    put(at,noise(t,lo,hi)*np.sin(pi*t/d)**2,g,pan)
def chord(at,bass,notes,g=.08):
    key(at,bass,g*1.12,-.18)
    for i,n in enumerate(notes):key(at+.055+.129*i,n,g*(.89-.06*i),-.38+.24*i)

# An empty hallway. Two distant bell pitches become the five-note piano motif.
for side in (-1,1):
    breath(0,15,130,890,.005,side)
    for at in np.arange(0,62,6.7):
        breath(at,11.8,54,315,.008,side)
        breath(at,11.8,720,4350,.002,side)
for at,p,g in [(.21,76,.033),(.91,71,.032),(9.86,76,.026),(10.57,71,.02),(61.31,76,.045),(62.02,71,.029)]:
    key(at,p,g,-.56,True)
cloud(0,[38,57,64],12,.020)
cloud(5,[35,50,54,61],11,.017)
cloud(11.3,[31,47,54,59],11,.023)
cloud(16.85,[38,45,54,64],10,.023)
cloud(21.4,[35,50,57,62],9,.024)
cloud(26,[31,50,59,66],8,.026)
for at,n,g in [(2.6,62,.054),(5.85,69,.046),(6.7,66,.034),(12.72,62,.083),(13.6,69,.072),(14.4,71,.071),(15.9,66,.064),(17.62,64,.083),(18.55,62,.058)]:
    key(at,n,g,(n-65)*.053)
chord(15.18,43,[50,59,62],.059)
chord(19.89,38,[57,62,66],.064)
chord(23.83,35,[54,62,66],.062)
chord(26.96,43,[50,57,59],.079)
chord(30.16,45,[52,59,62],.076)
for i,n in enumerate([74,69,71,66,64,62,66,69,74,76,78,74,71,69,66]):
    key(21.47+i*.8,n,.042 if i%2 else .061,.26)
for i in range(8):
    key(26.26+i*.801,[50,54,57,62,47,54,59,64][i],.036,-.32)

# Soft sole on tile, cloth, and the faintly resonant bunk ladder.
for i,at in enumerate([1.49,2.21,2.93,3.68,4.35,5.18,6.02,10.33,14.9,16.43,19.86,20.77,22.15,23.1,36.25,40.74,41.55,42.41,43.22,44.19,45.2,46.07,47.32,48.93,50.66,52.01,53.51,55.11]):
    p=.25*(-1)**i
    amp=.059 if at<7 else .039
    t=time(.42)
    env=(1-np.exp(-280*t))*np.exp(-24*t)
    put(at,(noise(t,61,215)*.72+np.sin(2*pi*(109*t-53*t*t))*.45)*env,amp,p)
    put(at+.055,noise(t,310,2300)*env,amp*.41,-p)
    breath(at-.092,.19,1600,6300,amp*.078,p)
for at in (6.65,6.83):
    t=time(1.1)
    put(at,(np.sin(2*pi*752*t+.7*np.sin(66*t))+.42*np.sin(2*pi*1935*t))*np.exp(-11*t)*(1-np.exp(-280*t)),.024,.41)
    put(at,noise(t,415,3660)*np.exp(-38*t),.019,.45)
breath(17.23,.9,740,5500,.009,-.4)
breath(20.27,2.95,650,3150,.012,-.17)
key(25.48,86,.065,.24,True)
breath(25.36,1.13,215,1330,.022,.5)
# Sudden hush as the eye shuts.
for i in range(2):
    out[int(33.15*sr):,i]*=np.clip(1-(np.arange(len(out)-int(33.15*sr))/sr)/.96,0,1)
breath(33.89,.31,80,824,.032)
breath(34.3,1.8,135,3820,.041,.25)
breath(34.76,2.9,1550,9200,.014,-.25)
for j in range(63):
    at=34.46+rng.uniform(0,2.66)
    key(at,int(rng.choice([76,78,81,86,88,90,93,98])),rng.uniform(.002,.012),rng.uniform(-.8,.8),True)
t=time(3.8)
put(34.45,np.sin(2*pi*(55*t+17*(1-np.exp(-4*t))))*np.sin(pi*t/3.8)**1.5,.098)
for i,n in enumerate([62,69,71,78,81]):key(34.44+i*.47,n,.064,.47-.18*i,True)
# A wider stereo answer with low strings. Beat becomes audible when the viewer joins in.
parts=[(36.46,38,[50,57,61,66]),(39.74,33,[52,57,61,64]),(43.02,35,[54,57,62,66]),
       (46.3,31,[50,54,59,62]),(49.58,40,[52,55,59,66]),(52.86,45,[52,57,62,64]),
       (56.14,43,[50,54,59,62]),(58.87,45,[52,57,61,64]),(61.55,38,[50,57,62,66])]
for j,(at,b,notes) in enumerate(parts):
    chord(at,b,notes,.072 if j<8 else .066)
    cloud(at-2.3,[b]+notes,7.76,.037 if j!=3 else .021)
    if j!=3 and j<8:
        for k in range(1,8):
            key(at+k*.405,notes[[0,1,3,2,1,2,0][k-1]],.023+.012*(k%2),-.4)
for i,n in enumerate([74,81,83,78,76,74,73,69,71,78,76,74,0,0,69,0,71,74,78,81,76,73,69,64,66,69,71,74,76,81,78,74]):
    if n:key(37.23+i*.804,n,.054 if i%2 else .069,.25)
for i in range(7):
    at=56.88+.674*i
    t=time(.34)
    put(at,np.sin(2*pi*(72*t+1.52*(1-np.exp(-53*t))))*np.exp(-14*t)*(1-np.exp(-520*t)),.124)
    breath(at+.314,.128,4200,10400,.008,(-1)**i*.25)
    if i%2:breath(at,.115,550,4350,.024,-.1)
breath(59.55,1.65,100,2150,.024)
key(63.96,69,.042,.24)
key(64.81,74,.045,-.15,True)
# Stereo early reflections and a long diffuse tail.
dry=out.copy()
for i in range(2):
    t=time(4.55)
    ir=noise(t,170,5400)*np.exp(-t*1.95)*(1-np.exp(-t*41))
    ir*=.41/np.linalg.norm(ir)
    for dt,g in [(.031,.097),(.068,.079),(.148,.058),(.331,.04)]:ir[int((dt+.012*i)*sr)]+=g
    out[:,i]+=fftconvolve(dry[:,i]*.8+dry[:,1-i]*.2,ir,mode='full')[:len(out)]
t=time(68)
out*=np.minimum(np.clip(t*4,0,1),np.clip((68-t)/2.52,0,1))[:,None]
out=np.tanh(out*2.2)
print("Peak",np.abs(out).max(),"RMS",np.mean(out**2)**.5)
Path("Temp").mkdir(exist_ok=True)
write("Temp/DreamScore.wav",sr,(out*30100).astype(np.int16))
