import csv, io, os, re, subprocess as sp, tempfile, time, traceback
from pathlib import Path
out=Path.cwd()/'ux-audit-output/pull';out.mkdir(parents=True,exist_ok=True)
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
        if (row.get('text') or '').strip():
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
git('config','core.editor','false')
(repo/'settings.txt').write_text('port=1000\n');git('add','.');git('commit','-qm','Initial configuration')
remote=root/'origin.git'
cmd('git','init','--bare','-q','--initial-branch=main',str(remote))
git('remote','add','origin',str(remote));git('push','-q','-u','origin','main')
git('switch','-q','-c','feature/login')
git('branch','--set-upstream-to=origin/main')
(repo/'settings.txt').write_text('port=2000\n');git('commit','-qam','Set development port')
(repo/'login.txt').write_text('Login feature\n');git('add','.');git('commit','-qm','Add login feature')
before=git('rev-parse','HEAD')
other=root/'other'
cmd('git','clone','-q',str(remote),str(other))
def othergit(*args):return run('git','-C',str(other),*args)
othergit('config','user.name','UX Tester');othergit('config','user.email','ux@example.invalid')
(other/'settings.txt').write_text('port=3000\n');othergit('commit','-qam','Set production port');othergit('push','-q','origin','main')
git('fetch','-q','origin')
remote_head=git('rev-parse','origin/main')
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
        x,y,w,h=geom()
        cmd('xdotool','mousemove',str(x+572),str(y+16),'click','1')
        p=snap('02-pull-menu')
        click(p,r'^Rebase$',(250,220,x+400,y+20))
        p=snap('03-conflict-banner')
        assert git('ls-files','-u'), 'Pull rebase did not pause on real conflict'
        visible=' '.join(t[0] for t in lines(p,(w,180,x,y)))
        log('Conflict banner: '+visible)
        assert not any('Pull needs attention' in t[0] for t in lines(p)), 'Duplicate blocking modal'
        assert 'Git Console' not in ' '.join(t[0] for t in lines(p)), 'Unexpected console auto-open'
        click(p,'Use replayed commit',(220,35,x+4,y+108))
        p=snap('04-selected-local-version')
        assert (repo/'settings.txt').read_text()=='port=2000\n'
        cmd('xdotool','mousemove',str(x+478),str(y+124),'click','1')
        p=snap('05-staged')
        assert not git('ls-files','-u')
        cmd('xdotool','mousemove',str(x+w-137),str(y+60),'click','1')
        time.sleep(3)
        p=snap('06-continued')
        assert git('branch','--show-current')=='feature/login'
        assert not git('status','--porcelain')
        assert git('rev-parse','HEAD')!=before
        assert git('merge-base','HEAD','origin/main')==remote_head
        assert (repo/'settings.txt').read_text()=='port=2000\n'
        assert (repo/'login.txt').read_text()=='Login feature\n'
        assert int(git('rev-list','--count','origin/main..HEAD'))==2
        log('PULL REBASE: PASS conflict, local/replayed choice, stage, continue despite core.editor=false')
    finally:
        try:
            proc.terminate();proc.wait(timeout=8)
        except Exception: proc.kill()
        (out/'ocr-temp.png').unlink(missing_ok=True)
