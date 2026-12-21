from pathlib import Path
import subprocess
folder=Path("Temp/SpatialTake")
out=Path("Captures_Phase48")
out.mkdir(exist_ok=True)
times=[float(x) for x in (folder/'time.txt').read_text(encoding='utf-8').splitlines()]
result=(folder/'result.txt').read_text(encoding='utf-8')
print(len(times),times[-1],result[-160:])
assert times[-1]>=37.95
assert "Final Revealed 44000" in result
assert result.count('WRAP')>0 and 'weight=1.000' in result and 'paused=True' in result
duration=38
fps=30
assert len(times)>=fps*duration*.95
with subprocess.Popen(['ffmpeg','-hide_banner','-loglevel','error','-y','-f','image2pipe','-framerate',str(fps),'-c:v','mjpeg','-i','-','-vf','scale=in_range=full:out_range=tv:out_color_matrix=bt709,format=yuv420p','-colorspace','bt709','-color_trc','bt709','-color_primaries','bt709','-vcodec','libx264','-preset','veryfast','-crf','15','-movflags','+faststart',str(out/'SpatialMotion.mp4')],stdin=subprocess.PIPE) as p:
    for frame in range(fps*duration):
        i=min(range(len(times)),key=lambda i:abs(times[i]-frame/fps))
        p.stdin.write((folder/f'{i:04d}.jpg').read_bytes())
    p.stdin.close()
    assert p.wait()==0
(out/"timeline.txt").write_text(result,encoding='utf-8',newline='\n')
