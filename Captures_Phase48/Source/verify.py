"""Prepare a Unity MCP eval file, then check the two paths against the GPU snapshot."""
from pathlib import Path
import sys,shutil,subprocess,re
root=Path("Captures_Phase48")
src=root/"Source"
tmp=Path("Temp")
short,held=tmp/"MotionShort",tmp/"SpatialMotion"
def read(p):return p.read_text(encoding="utf-8")
def write(p,s):p.write_text(s,encoding="utf-8",newline="\n")
if "--prepare" in sys.argv:
    chunks=[]
    for script,name in [(src/"Short.cs","Short"),(src/"Hold.cs","Hold"),(Path("Captures_Gallery/Source/InteractionCheck.cs"),"TestAll")]:
        code=read(script)
        if chunks:code=code[code.index("System.Collections.IEnumerator"):]
        chunks.append(code[:code.index("p.StartCoroutine(")].replace("IEnumerator Run()",f"IEnumerator {name}()").replace("Captures_Gallery/interactions.txt","Captures_Phase48/interactions.txt"))
    chunks.append("""
System.Collections.IEnumerator All(){
    yield return Short();
    yield return Hold();
    yield return TestAll();
}
p.StartCoroutine(All());
return "started motion checks";""")
    write(tmp/"MotionCheck.cs","\n".join(chunks))
    sys.exit()
import numpy as np
report=read(held/"test.txt")
assert "wrapped=True" in report and "held gate=Collect" in report and "result=Revealed count=44000" in report
assert "weight=1.000" in report
rows=read(root/"interactions.txt")
assert 'FAIL' not in rows and rows.count("PASS")==52
write(root/"interactions.txt",rows)
checks=[read(short/"done.txt")]
a,b=map(int,checks[0].split("frames ")[1].split(" -> "))
assert min(a,b)>=0 and a!=b
for folder,n in ((short,4),(short,15),(held,8),(held,15)):
    s=np.fromfile(folder/f"{n}_snapshot.bin",dtype="<f4").reshape(-1,8)
    p=np.fromfile(folder/f"{n}_particles.bin",dtype="<f4").reshape(-1,16)
    assert len(p)==len(s)==44000 and np.isfinite(p).all()
    rgb=abs(p[:,12:15]-s[:,4:7]).max()
    dst=abs(p[:,8:11]-s[:,:3]).max()
    residual=abs(p[:,:3]-s[:,:3]).max()
    assert rgb==0 and dst==0 and (n!=15 or residual<1e-5)
    checks.append(f"{folder.name} sample {n}: RGB max error {rgb}, target max error {dst}, distance to final position (max component) {residual}")
checks.append(report)
write(root/"validation.txt","\n".join(checks))
for folder,names in [(short,["gate40","gate50","gate100","p7","p12","end"]),(held,["window89","hold8","hold11"])]:
    for name in names:shutil.copyfile(folder/(name+".png"),root/(name+".png"))
# The probe captures every frame around the first wrap.
tt=[float(t) for t in re.findall(r"seam\d+ t=([0-9.]+)",report)]
i=next(j for j in range(1,len(tt)) if tt[j]<tt[j-1])
subprocess.run(["ffmpeg","-v","error","-y","-start_number",str(i-1),"-i",str(held/"seam%02d.png"),"-vf","crop=408:610:483:110,tile=3x1","-frames:v","1",str(root/"seam.png")],check=True)
print(*checks,sep="\n")
