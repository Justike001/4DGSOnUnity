from pathlib import Path
import shutil,sys,subprocess
out=Path("Captures_Gallery")
src=out/"Source"
files=['GalleryQA','InteractionCheck','GalleryTake']
if '--prepare' in sys.argv:
    parts=[]
    for name in files:
        body=(src/(name+'.cs')).read_text(encoding='utf-8')
        if parts:
            body=body[body.index("System.Collections.IEnumerator"):]
        parts.append(body[:body.index("p.StartCoroutine(")])
    parts.append("""
System.Collections.IEnumerator All(){
    yield return Test();
    yield return TestAll();
    yield return Take();
}
p.StartCoroutine(All());
return "Started gallery tests";
""")
    Path("Temp/GalleryAll.cs").write_text("\n".join(parts),encoding='utf-8',newline='\n')
    sys.exit()
qa=Path('Temp/SpatialQA')
checks=(out/'interactions.txt').read_text(encoding='utf-8')
assert 'FAIL' not in checks and checks.count('PASS')==52, (checks.count('PASS'), [l for l in checks.splitlines() if l.startswith('FAIL')])
log=(qa/'log.txt').read_text(encoding='utf-8')
assert 'paused=True' in log and 'inside LookAround' in log
rows={row.split()[0]:row for row in log.splitlines() if row and not row.startswith('paused=')}
outside=['main','pause','filmstrip','switch','portrait','grid','sunset','tall','rise','split','door','side']
for stage in outside:
    assert 'outside=0 ' in rows[stage], rows[stage]
assert 'inside LookAround' in rows['inside']
assert 'room Room' in rows['room'] and 'album=False' in rows['room']
assert 'roomRise Browse' in rows['roomRise']
assert 'roomAlbum Browse' in rows['roomAlbum'] and 'album=True' in rows['roomAlbum']
assert 'roomTarget Browse' in rows['roomTarget'] and 'target=True' in rows['roomTarget']
assert 'roomExtract Transforming' in rows['roomExtract'] and 'extract=True' in rows['roomExtract'] and 'parts=22000' in rows['roomExtract']
assert 'roomGather Transforming' in rows['roomGather'] and 'parts=22000' in rows['roomGather'] and 'extract=True' in rows['roomGather']
assert 'roomFly Transforming' in rows['roomFly'] and 'parts=22000' in rows['roomFly']
assert 'roomReveal Transforming' in rows['roomReveal'] and 'seq=Revealing' in rows['roomReveal'] and 'parts=22000' in rows['roomReveal']
assert 'roomActor Browse' in rows['roomActor'] and 'album=True' in rows['roomActor'] and 'seq=Revealed' in rows['roomActor']
assert 'paused=True' in rows['roomPaused']
assert 'roomClosed Revealed' in rows['roomClosed'] and 'album=False' in rows['roomClosed']
assert 'roomAgain Browse' in rows['roomAgain'] and 'album=True' in rows['roomAgain'] and 'seq=Revealed' in rows['roomAgain']
assert 'roomAgainTarget Browse' in rows['roomAgainTarget'] and 'target=True' in rows['roomAgainTarget']
copy=['main','filmstrip','portrait','grid','sunset','tall','split','side','door',
      'inside','room','roomRise','roomAlbum','roomTarget','roomExtract','roomGather','roomFly',
      'roomReveal','roomActor','roomPaused','roomClosed','roomAgain','roomAgainTarget']
for stage in copy:
    shutil.copyfile(qa/(stage+'.png'),out/(stage+'.png'))
(out/'stages.txt').write_text(log,encoding='utf-8',newline='\n')
subprocess.run([sys.executable, str(src/'encode.py')],check=True)
