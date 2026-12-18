"""Prepare the combined Unity MCP take, then check and archive its outputs."""
from pathlib import Path
import sys
import shutil
import subprocess

root = Path("Captures_AlbumPortal")
scripts = root / "Source"
qa = Path("Temp/PortalQA")
reel = Path("Temp/GateReel")

if "--prepare" in sys.argv:
    qa.mkdir(exist_ok=True)
    parts = []
    for name in ["PortalQA", "PortalLoop", "GateReel"]:
        body = (scripts / (name + ".cs")).read_text(encoding="utf-8")
        if parts:
            body = body[body.index("System.Collections.IEnumerator"):]
        parts.append(body[:body.index("p.StartCoroutine(")])
    parts.append("""
System.Collections.IEnumerator All()
{
    yield return Test();
    yield return Run();
    yield return Take();
}
p.StartCoroutine(All());
return "Portal checks started";
""")
    Path("Temp/PortalAll.cs").write_text("\n".join(parts), encoding="utf-8", newline="\n")
    sys.exit()

loop = (qa / "loop.txt").read_text(encoding="utf-8")
result = (qa / "status.txt").read_text(encoding="utf-8")
take = (reel / "result.txt").read_text(encoding="utf-8")
assert "loop=True" in loop and "outside=Gate" in loop
assert "entered Explore" in result
for key in ("album Album", "gate Gate", "angle Gate"):
    assert "edgeA=0 " in next(s for s in result.splitlines() if s.startswith(key))
assert "Final Revealed 22000 samples" in take
for name in ("album", "split", "gate", "angle", "entered"):
    shutil.copyfile(qa / (name + ".png"), root / (name + ".png"))
(root / "checks.txt").write_text(result + loop, encoding="utf-8", newline="\n")
subprocess.run([sys.executable, str(scripts / "packGate.py")], check=True)
