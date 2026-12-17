"""Build the subtitled master from the Unity take. Run from the project root."""
from pathlib import Path
import subprocess, numpy as np, sys
dest=Path("DreamFilm")
src=dest/"Source"
fps=30
duration=68
cues=[
(1.08,3.48,"昨晚，我做了个梦。"),
(3.97,5.78,"这是……哪儿？"),
(5.91,7.90,"这架梯子……"),
(8.13,11.34,"我记得，第二格踩上去会响。"),
(12.57,14.92,"等等，那张海报……"),
(15.12,17.45,"这是我大学的宿舍。"),
(17.70,20.98,"大一报到那天，行李才刚搬进来。"),
(23.27,25.18,"是你啊。"),
(26.17,28.75,"那时，我和室友才认识十分钟。"),
(28.99,31.76,"我一举起手机，他就跳了起来。"),
(32.04,33.94,"我只录了五秒。"),
(35.23,36.91,"这……是什么？"),
(38.39,41.27,"你怎么从视频里跑出来了？"),
(42.33,45.31,"我试着往旁边走了一步。"),
(46.68,49.76,"这一步，视频里没有。"),
(51.22,53.63,"从你这边看过去……"),
(54.02,56.63,"那天，我就站在那扇门前。"),
(56.97,58.31,"哎，等我一下。"),
(58.55,60.73,"这次，我跟你一起跳。"),
]
ending="要是有一天能走进回忆，你最想站在谁身边？"
def mark(t,ass=False):
    cs=round(100*t)
    if ass:return f'0:{cs//6000:02d}:{cs//100%60:02d}.{cs%100:02d}'
    return f'00:{cs//6000:02d}:{cs//100%60:02d},{cs%100:02d}0'
def save(path,data):
    path.write_text(data,encoding="utf-8",newline="\n")
save(src/"五秒以外.srt","".join(f'{i}\n{mark(a)} --> {mark(b)}\n{s}\n\n' for i,(a,b,s) in enumerate(cues+[(61.75,67.44,"五秒以外\n"+ending)],1)))
head="""[Script Info]
ScriptType: v4.00+
PlayResX: 1920
PlayResY: 1080
ScaledBorderAndShadow: yes
YCbCr Matrix: TV.709
WrapStyle: 2
[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: Voice,Microsoft YaHei,56,&H00F4FAFF,&H00FFFFFF,&H7221160C,&H60170E07,0,0,0,0,100,100,2,0,1,1.5,1.5,2,50,50,79,1
Style: Title,STZhongsong,151,&H00DCF3FF,&H00FFFFFF,&H00281912,&H00000000,0,0,0,0,100,100,22,0,1,0,0,5,0,0,0,1
Style: End,STZhongsong,53,&H00F3F7FF,&H00FFFFFF,&H00281912,&H00000000,0,0,0,0,100,100,4,0,1,0,0,5,0,0,0,1
[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
"""
events=[]
def add(a,b,s,style="Voice",layer=1):
    events.append(f'Dialogue: {layer},{mark(a,True)},{mark(b,True)},{style},,0,0,0,,{s}\n')
for a,b,s in cues:
    add(a,b,r'{\blur9\bord6\shad0\1a&HFF&\3c&H100B04&\3a&H57&\fad(200,160)}'+s,layer=0)
    add(a,b,r'{\blur0.65\fad(200,160)}'+s)
add(61.52,67.59,r'{\move(971,466,971,445,0,5400)\fad(1180,840)\blur0.45}五秒以外','Title')
add(62.98,67.46,r'{\pos(961,664)\fad(800,730)}'+ending,'End')
for i in range(5):
    x=960+40*(i-2)
    r=[3,4,7,4,3][i]
    add(61.8+i*.13,67.31,rf'{{\p1\an7\pos({x-r},548)\fad(650,720)\1c&H9BCFFF&\blur0.9}}m {r} 0 l {2*r} {r} {r} {2*r} 0 {r} {r} 0','End')
save(src/"titles.ass",head+"".join(events))

# Procedural luminance matte. The lids open unevenly and meet in a shallow arc.
def ease(a,b,t):
    u=np.clip((t-a)/(b-a),0,1)
    return u*u*(3-2*u)
def matte():
    xx=np.linspace(-1,1,480,dtype=np.float32)[None,:]
    yy=np.linspace(-1,1,270,dtype=np.float32)[:,None]
    shade=1-.135*(xx*xx+yy*yy)-.29*ease(.48,1.03,yy)
    def image(t):
        eye=ease(.2,2.25,t)*(1-ease(34.0,34.22,t)+ease(34.37,34.67,t))*(1-ease(60.59,61.05,t)+ease(61.16,62.21,t))
        dark=1-.745*ease(61.1,61.85,t)
        edge=1.65*eye-(np.abs(yy+.095-.095*xx*xx)+.23*xx*xx)
        return np.uint8(255*np.clip(shade*dark*ease(.01,.37,edge)*(1-ease(66.38,67.88,t)),0,1))
    with open("Temp/eyelids.gray","wb") as f:
        normal=image(5)
        for i in range(duration*fps):
            t=i/fps
            buf=normal if 2.26<t<33.99 or 34.7<t<60.58 else image(t)
            f.write(buf.tobytes())

if "--text" in sys.argv:sys.exit()
if "--reuse" not in sys.argv:matte()
graph="""[0:v]scale=in_range=full:out_range=tv:in_color_matrix=bt601:out_color_matrix=bt709,format=yuv420p,setsar=1,
eq=contrast=1.032:saturation=0.94:brightness=0.006,
colorbalance=rs=-0.017:gs=0.007:bs=0.042:rm=0.023:gm=0.006:bm=-0.006:rh=0.036:gh=0.018:bh=-0.030,
gblur=sigma=2:enable='lt(t,1.83)+between(t,34.05,34.74)+between(t,60.7,61.9)',
gblur=sigma=4:enable='lt(t,1.41)+between(t,34.1,34.6)+gte(t,60.85)',
gblur=sigma=10:enable='lt(t,1.07)+gte(t,61.53)',
gblur=sigma=9:enable='gte(t,62.5)',format=yuv420p[cinema];
[1:v]scale=1920:1080:flags=bilinear,format=gray,negate[matte];
color=c=0x050a10:s=1920x1080:r=30:d=68,format=yuv420p[base];
[base][matte]alphamerge[front];[cinema][front]overlay,ass=DreamFilm/Source/titles.ass,fade=t=in:st=0:d=0.5,fade=t=out:st=67.25:d=0.75,format=yuv420p[v]"""
clean = "--clean" in sys.argv
if clean:
    graph=graph.replace("ass=DreamFilm/Source/titles.ass,","")
cmd=['ffmpeg','-v','warning','-y','-framerate','30','-i','Temp/DreamTake/%04d.jpg','-f','rawvideo','-pix_fmt','gray','-s','480x270','-framerate','30','-i','Temp/eyelids.gray','-i','Temp/DreamScore.wav','-filter_complex_threads','10','-filter_complex',graph.replace('\n',''),'-map','[v]','-map','2:a','-c:v','libx264','-preset','veryfast','-crf','16','-threads','12','-c:a','aac','-b:a','256k','-color_primaries','bt709','-colorspace','bt709','-color_trc','bt709','-movflags','+faststart','-metadata','title=五秒以外','-t','68',str(dest/('五秒以外-无字幕.mp4' if clean else '五秒以外.mp4'))]
with open("Temp/dream-encode.log","w",encoding="utf-8",newline="\n") as log:
    subprocess.run(cmd,check=True,stderr=log)
