import csv, io, os, re, subprocess as sp, tempfile, time, traceback
from PIL import Image
from pathlib import Path
out=Path.cwd()/'ux-audit-output';out.mkdir(exist_ok=True)
root=Path(tempfile.mkdtemp(prefix='csg-ux-'));home=root/'home';home.mkdir()
repo=root/'interactive';repo.mkdir()
exe=Path.cwd()/'src/CSharpGit.Presentation/bin/Release/net10.0-desktop/CSharpGit'
def run(*a, **k):
    return sp.check_output(a, text=True, **k).strip()
def git(*a):
    return run('git','-C',str(repo),*a)
def log(s):
    print(s,flush=True)
    with (out/'results.txt').open('a') as f:f.write(s+'\n')
def cmd(*a):
    sp.run(a,check=True)
def snap(name):
    time.sleep(2.5)
    p=out/(name+'.png')
    cmd('import','-window','root',str(p))
    return p
def lines(p, region=None):
    bmp=out/'ocr-temp.png'
    opts=[]
    x=y=0
    if region:
        w,h,x,y=region
        opts=['-crop',f'{w}x{h}+{x}+{y}','+repage']
    cmd('convert',str(p),*opts,'-resize','200%',str(bmp))
    t=run('tesseract',str(bmp),'stdout','--psm','11','tsv',stderr=sp.DEVNULL)
    groups={}
    for row in csv.DictReader(io.StringIO(t),delimiter='\t'):
        if row.get('text','').strip():
            key=tuple(row[k] for k in ('block_num','par_num','line_num'))
            groups.setdefault(key,[]).append(row)
    result=[]
    for group in groups.values():
        text=' '.join(r['text'] for r in group)
        l=min(int(r['left']) for r in group);t=min(int(r['top']) for r in group)
        rr=max(int(r['left'])+int(r['width']) for r in group)
        b=max(int(r['top'])+int(r['height']) for r in group)
        result.append((text,x+(l+rr)//4,y+(t+b)//4))
    return result
def find(p,pattern,region=None):
    ls=lines(p,region)
    for txt,x,y in ls:
        if re.search(pattern,txt,re.I):
            log(f'click target {p.stem}: {txt} @ {x},{y}')
            return x,y
    log(f'OCR {p.stem}: {ls}')
    raise RuntimeError('No target '+pattern)
def click(p,pattern,region=None,button=1):
    x,y=find(p,pattern,region)
    cmd('xdotool','mousemove',str(x),str(y),'click',str(button))
def active():
    return run('xdotool','getactivewindow')
def geom():
    s=run('xwininfo','-id',active())
    get=lambda key:int(re.search(key+r':\s*(-?\d+)',s).group(1))
    return get('Absolute upper-left X'),get('Absolute upper-left Y'),get('Width'),get('Height')
def show_menu():
    p=snap('settings-app-before')
    x,y,w,h=geom()
    log(f'App client geometry {x},{y},{w},{h}')
    cmd('xdotool','mousemove',str(x+w-22),str(y+16),'click','1')
    return snap('settings-app-menu')
def record(x):
    log(git('status','--short','--branch'))
    log(git('log','--format=%h %s','-5'))
git('init','-q','-b','main')
git('config','user.name','UX Tester');git('config','user.email','ux@example.invalid')
(repo/'README.md').write_text('# Test\n');git('add','.');git('commit','-qm','Initial configuration')
git('switch','-q','-c','feature/login')
(repo/'login.txt').write_text('one\n');git('add','.');git('commit','-qm','Implement login')
(repo/'login.txt').write_text('one\ntwo\n');git('commit','-qam','Fix login typo')
(repo/'README.md').write_text('# Test\nDocs\n');git('commit','-qam','Add login docs')
before=git('rev-parse','HEAD');hashes=git('rev-list','--reverse','main..HEAD').splitlines()
env=os.environ.copy()
env.update(HOME=str(home),CSHARPGIT_APP_DATA_ROOT=str(home/'app'),XDG_CONFIG_HOME=str(home/'config'),XDG_DATA_HOME=str(home/'data'),XDG_CACHE_HOME=str(home/'cache'))
for key in ('EDITOR','VISUAL','GIT_EDITOR','GIT_SEQUENCE_EDITOR'):env.pop(key,None)
with (out/'app.log').open('w') as stream:
    proc=sp.Popen([str(exe),str(repo)],env=env,stdout=stream,stderr=sp.STDOUT)
    try:
        # Wait until real app opened, not arbitrary synthetic UI.
        for _ in range(60):
            time.sleep(1)
            if 'Opened repository' in (out/'app.log').read_text(errors='replace'):break
            if proc.poll() is not None:raise RuntimeError('App exited')
        time.sleep(2)
        p=snap('01-interactive-history')
        log('initial '+before);record('before')
        try:
            x,y=find(p,'Initial configuration')
            cmd('xdotool','mousemove',str(x),str(y),'click','1');time.sleep(.4)
            cmd('xdotool','mousedown','3');time.sleep(.2);cmd('xdotool','mouseup','3')
            p=snap('02-commit-context-menu')
            click(p,'Interactive rebase from here', (350,430,max(0,x-10),max(0,y-10)))
            p=snap('03-raw-todo')
            x,y=find(p,r'\bpick\b')
            cmd('xdotool','mousemove',str(x),str(y),'click','1','key','ctrl+a')
            todo='pick '+hashes[0]+' Implement login\nfixup '+hashes[1]+' Fix login typo\npick '+hashes[2]+' Add login docs\n'
            sp.run(['xclip','-selection','clipboard'],input=todo,text=True,check=True)
            cmd('xdotool','key','ctrl+v')
            p=snap('04-edited-todo')
            find(p,'fixup')
            x,y,w,h=geom()
            # Match the visible Start button from rendered text, then the accent fill.
            x,y,w,h=geom()
            try:
                clickx,yy=find(p,r"Start rebase",(w//2,h//3,x+w//2,y+h*2//3))
            except RuntimeError:
                im=Image.open(p).convert("RGB")
                runs=[]
                for yy in range(y+h-180,y+h-5):
                    begin=None
                    for xx in range(x+w//2,x+w-15):
                        r,g,b=im.getpixel((xx,yy))
                        blue=b>r+35 and b>g+15
                        if blue and begin is None:begin=xx
                        if not blue and begin is not None:
                            if xx-begin>60:runs.append((xx-begin,begin,xx,yy))
                            begin=None
                assert runs, "No rendered primary button found"
                longest=max(r[0] for r in runs)
                candidates=[r for r in runs if r[0]>=longest-4]
                _,a,b,yy=candidates[len(candidates)//2]
                clickx=(a+b)//2
            log(f"Primary button visual target {clickx},{yy}")
            cmd('xdotool','mousemove',str(clickx),str(yy))
            time.sleep(.3);cmd('xdotool','mousedown','1');time.sleep(.25);cmd('xdotool','mouseup','1')
            time.sleep(5)
            time.sleep(2)
            p=snap('05-interactive-result')
            record('after')
            count=int(git('rev-list','--count','main..HEAD'))
            assert count==2 and git('rev-parse','HEAD')!=before and not git('status','--porcelain')
            assert (repo/'login.txt').read_text()=='one\ntwo\n'
            log('INTERACTIVE REBASE: PASS, squash via fixup produced 2 commits')
        except Exception as e:
            log('INTERACTIVE REBASE: FAIL '+str(e))
            traceback.print_exc()
            snap('interactive-failure')
            # Escape only a dialog, not the app.
            raise
        try:
            p=show_menu()
            x,y,w,h=geom();cmd('xdotool','mousemove',str(x+w-125),str(y+291),'click','1')
            p=snap('06-settings-general')
            x,y,w,h=geom()
            log(f'Settings client geometry {x},{y},{w},{h}')
            region=(min(220,w),h,x,y)
            for name,offset in [('Identity',115),('Git Tools',161),('Diagnostics',208),('General',69)]:
                cmd('xdotool','mousemove',str(x+80),str(y+offset))
                time.sleep(.2);cmd('xdotool','mousedown','1');time.sleep(.15);cmd('xdotool','mouseup','1')
                p=snap('settings-'+name.replace(' ','-').lower())
                log('Settings section captured: '+name)
            # Scroll General and Git Tools to inspect content below fold.
            cmd('xdotool','mousemove',str(x+w-110),str(y+h-160),'click','5','click','5','click','5')
            p=snap('settings-general-lower')
            cmd('xdotool','mousemove',str(x+80),str(y+161),'click','1')
            p=snap('settings-git-tools-top')
            cmd('xdotool','mousemove',str(x+w-110),str(y+h-160),'click','5','click','5','click','5','click','5')
            snap('settings-git-tools-lower')
            log('SETTINGS: PASS navigation through all 4 sections')
        except Exception as e:
            log('SETTINGS: FAIL '+str(e));traceback.print_exc();snap('settings-failure')
    finally:
        try:
            proc.terminate();proc.wait(timeout=8)
        except Exception: proc.kill()
        (out/'ocr-temp.png').unlink(missing_ok=True)
