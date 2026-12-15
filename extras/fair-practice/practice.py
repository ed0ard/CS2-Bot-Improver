#!/usr/bin/env python3
"""Private CS2 practice patch. Reads only known upstream releases; never runs CS2 or downloads anything."""
import argparse, hashlib, io, json, os, re, shutil, struct, subprocess, sys, tempfile, zipfile, zlib
from pathlib import Path
from collections import defaultdict
HERE=Path(__file__).resolve().parent
VERS={"effb3c9c76301f74da1582fb167b44fa12b86772c2cacc91848767c27db92e67":"v1.4.7","8f6013be680236e47ff984e85ca9f6d06224e9f6cde2a293df7296639028b515":"v1.4.10"}
BIN={"v1.4.7":"v147","v1.4.10":"v1410"}
PL="addons/counterstrikesharp/plugins/"
OFF=["BotAI","BotAimImprover","BotBuy","BotRandomizer","BotState","NadeSystem"]
OFFFILES=[PL+x+"/"+x+".dll" for x in OFF]+["addons/metamod/BotVision.vdf"]
NEW=[PL+"FairPractice/FairPractice.dll",PL+"FairPractice/FairPractice.deps.json"]
ACTIVE="overrides/botprofile.vpk"; VP=[ACTIVE]+[f"overrides/{x}/botprofile.vpk" for x in ("Low","Medium","High")]
CFG="cfg/my_bot_normal_config.cfg"
BACK=".FairPractice-backup"
CONFIG=b"""// PRIVATE 5v5: native game rules/economy. Do not use on public matchmaking.
sv_lan 1
sv_auto_adjust_bot_difficulty false
bot_difficulty 2
custom_bot_difficulty 2
bot_allow_rogues 0
bot_defense_rush_chance 0
bot_allow_grenades 1
sv_bot_buy_grenade_chance 55
sv_bot_buy_smoke_weight 4
sv_bot_buy_flash_weight 4
sv_bot_buy_hegrenade_weight 2
sv_bot_buy_molotov_weight 2
sv_bot_buy_decoy_weight 0
sv_infinite_ammo 0
mp_buy_anywhere 0
ammo_grenade_limit_total 4
ammo_grenade_limit_flashbang 2
// No infinite inventory, aim assist, synthetic projectiles or custom world reveals.
"""
FIXED=dict(aimfocusdecay="0.45",aimfocusoffsetscale="0.48",aimfocusinterval="0.15",
    lookanglemaxaccelnormal="1350",lookanglestiffnessnormal="115",lookangledampingnormal="37",
    lookanglemaxaccelattacking="1100",lookanglestiffnessattacking="115",lookangledampingattacking="37")
LINE=re.compile(rb"^([ \t]*)([A-Za-z]+)([ \t]*=[ \t]*)([^\r\n/ \t]+)(.*)$",re.DOTALL)
def digest(b):return hashlib.sha256(b).hexdigest()
def require(ok,msg):
    if not ok:raise ValueError(msg)
def hashfile(p):
    h=hashlib.sha256()
    with open(p,'rb') as f:
        for block in iter(lambda:f.read(2**20),b''):h.update(block)
    return h.hexdigest()
def profile(data):
    block=b'default';seen=defaultdict(int);out=[]
    for line in data.splitlines(keepends=True):
        pure=line.split(b'//',1)[0].strip()
        if pure and b'=' not in pure and pure.lower()!=b'end':block=pure
        m=LINE.match(line)
        if m:
            a,key,eq,val,tail=m.groups();k=key.decode('ascii').lower();q=hashlib.sha256(block+b'|'+key.lower()).digest()[0]/255
            v=FIXED.get(k)
            if k=='reactiontime':v=f'{.20+.105*q:.3f}'
            elif k=='attackdelay':v=f'{.065+.045*q:.3f}'
            elif k=='aimfocusinitial':v=f'{3.2+1.8*q:.2f}'
            elif k=='skill':v=str(min(int(float(val)),61))
            elif k=='aggression':v=str(min(int(float(val)),74))
            elif k=='teamwork':v=str(max(int(float(val)),78))
            if v is not None:
                line=a+key+eq+v.encode()+tail;seen[k]+=1
        out.append(line)
    require(all(seen[k]>0 for k in ('reactiontime','attackdelay','aimfocusinitial','lookanglemaxaccelattacking','lookanglemaxaccelnormal','skill')),"unrecognized profile schema")
    return b''.join(out),dict(seen)
def readv(b):
    require(len(b)>=28,'invalid VPK')
    sig,ver,l,n,am,om,si=struct.unpack('<7I',b[:28]);base=28+l;end=base+n
    require((sig,ver,am,om,si)==(0x55aa1234,2,0,48,0) and len(b)==end+48,'unsupported VPK format')
    md=lambda x:hashlib.md5(x).digest()
    require(b[end:]==md(b[28:base])+md(b'')+md(b[:end+32]),'VPK digest mismatch')
    st=io.BytesIO(b[28:base])
    def nt():
        ss=bytearray()
        while True:
            u=st.read(1);require(bool(u),'truncated VPK tree')
            if u==b'\0':return bytes(ss)
            ss+=u
    entries=[]
    while ext:=nt():
        while path:=nt():
            while nm:=nt():
                crc,pre,arc,off,size,term=struct.unpack('<IHHIIH',st.read(18));require(pre==0 and arc==32767 and term==65535 and off+size<=n,'unsupported VPK entry')
                body=b[base+off:base+off+size];require(zlib.crc32(body)==crc,'bad VPK entry CRC');entries.append((ext,path,nm,body))
    require(st.tell()==l,'trailing VPK tree bytes');return entries
def makev(entries):
    tree=bytearray();body=bytearray();ee=pp=None
    for e,p,n,b in entries:
        if ee!=e:
            if ee is not None:tree+=b'\0\0'
            tree+=e+b'\0'+p+b'\0';ee=e;pp=p
        elif pp!=p:
            tree+=b'\0'+p+b'\0';pp=p
        tree+=n+b'\0'+struct.pack('<IHHIIH',zlib.crc32(b),0,32767,len(body),len(b),65535);body+=b
    tree+=b'\0\0\0';h=struct.pack('<7I',0x55aa1234,2,len(tree),len(body),0,48,0)
    md=lambda x:hashlib.md5(x).digest()
    base=h+bytes(tree)+bytes(body)+md(tree)+md(b''); return base+md(base)
def patchv(b):
    e=readv(b); modified=[];nf=0
    for ext,p,n,data in e:
        if (ext,p,n)==(b'db',b' ',b'botprofile'): data,_=profile(data);nf+=1
        modified.append((ext,p,n,data))
    require(nf==1,'exactly one BotProfile database required')
    result=makev(modified);require(readv(result)==modified,'VPK readback failed')
    return result
def tagzip(archive):
    version=VERS.get(hashfile(archive));require(version,"unknown input SHA-256: expected original standard Windows v1.4.7 or v1.4.10 ZIP, not an unpacked/repacked/rules_unchanged archive")
    return version
def patched(original,version):
    results={k:patchv(original[k]) for k in VP}
    results[CFG]=CONFIG.replace(b'\n',b'\r\n')
    results.update(dict.fromkeys(OFFFILES,None))
    for k in NEW:
        product=HERE/'bin'/BIN[version]/Path(k).name
        require(product.is_file(), 'plugin not built for '+version+'; run build_plugin.py with its original ZIP first')
        results[k]=product.read_bytes()
    return results
def pack(archive,dest):
    version=tagzip(archive);require(not dest.exists(),"output exists; WILL NOT overwrite")
    with zipfile.ZipFile(archive) as z:
        update=patched({k:z.read(k) for k in VP},version)
        # Backup-free fresh package only: do not overlay this ZIP onto a modded game.
        # Use the guarded apply operation for an existing private installation.
        with tempfile.NamedTemporaryFile(dir=dest.parent,prefix='.fairpack-',delete=False) as f:tmp=Path(f.name)
        try:
            with zipfile.ZipFile(tmp,'w',zipfile.ZIP_DEFLATED,compresslevel=3) as zout:
                for name in z.namelist():
                    if any(name.startswith(PL+d+'/') for d in OFF) or name==OFFFILES[-1]:continue
                    zout.writestr(name,update[name] if name in update else z.read(name))
                for k in NEW:zout.writestr(k,update[k])
            with zipfile.ZipFile(tmp) as checked:
                require(checked.testzip() is None,'rebuilt ZIP CRC failure')
                for k,v in update.items():
                    if v is None:require(k not in checked.namelist(),f'unwanted module left: {k}')
                    else:require(checked.read(k)==v,f'readback mismatch: {k}')
            # Exclusive open even if another process created dest during verification.
            try:out=open(dest,'xb')
            except FileExistsError:raise ValueError("output appeared during verification; not overwritten")
            try:
                with out,open(tmp,'rb') as f:shutil.copyfileobj(f,out)
                require(hashfile(dest)==hashfile(tmp),'final file checksum mismatch')
            except BaseException:
                dest.unlink(missing_ok=True);raise
        finally:tmp.unlink(missing_ok=True)
    print(f'{version}: verified fresh practice package {dest}  SHA256 {hashfile(dest)}')
def linksafe(p):
    for k in (p,*p.parents):
        if k.exists() or k.is_symlink():
            st=k.lstat();require(not k.is_symlink() and not (getattr(st,'st_file_attributes',0)&0x400),"symlink/junction not allowed: "+str(k))
def join(root,key):
    require(not Path(key).is_absolute() and '..' not in Path(key).parts,'invalid relative path')
    p=root/key;linksafe(p);return p
def rootok(root):
    require(root.name.lower()=='csgo' and root.parent.name.lower()=='game',"pass the private copy's game/csgo folder")
    linksafe(root);require(root.is_dir(),'missing private game directory')
def procguard():
    if os.name!='nt':return
    t=subprocess.run(['tasklist','/FI','IMAGENAME eq cs2.exe','/FO','CSV','/NH'],stdout=subprocess.PIPE,stderr=subprocess.PIPE,check=True)
    require(b'"cs2.exe"' not in t.stdout.lower(),'close all CS2 clients and private servers before changing files')
def refs():return json.loads((HERE/'stock-sha256.json').read_text('utf-8'))
def staged(root,version):
    stock=refs()[version];paths=stock['files'];got={}
    for k,h in paths.items():
        p=join(root,k);require(p.is_file(),"missing expected upstream file: "+k)
        s=hashfile(p)
        if k==ACTIVE:require(s in {paths[k] for k in VP},'active botprofile is not a known stock difficulty')
        else:require(s==h,'changed or wrong version: '+k)
        got[k]=s
    # Refuse to claim fairness with other active plugins, even if unrelated.
    for pattern,expected in ((PL+'*/*.dll',stock['plugins']),('addons/metamod/*.vdf',stock['vdfs'])):
        actual={p.relative_to(root).as_posix() for p in root.glob(pattern)}
        require(actual==set(expected),f'active plugin set differs from official package ({pattern}); use fresh private copy')
    for k in NEW:require(not join(root,k).exists(),"existing FairPractice or conflicting file: "+k)
    return patched({k:join(root,k).read_bytes() for k in VP},version)
def detect(root):
    rootok(root);k='addons/counterstrikesharp/shared/BotControllerApi/BotControllerApi.dll';old=join(root,k)
    require(old.is_file(),'no stock BotControllerApi assembly; use the official Windows private-server release')
    s=hashfile(old)
    tags=[t for t,x in refs().items() if x['files'][k]==s];require(len(tags)==1,'unknown stock BotControllerApi; this build is unsupported')
    return tags[0]
def atomic(p,data):
    p.parent.mkdir(parents=True,exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=p.parent,prefix='.fairwrite-',delete=False) as f:
        f.write(data);f.flush();os.fsync(f.fileno());q=Path(f.name)
    try:os.replace(q,p)
    finally:q.unlink(missing_ok=True)
def hash_if_file(p):
    if not p.exists():return None
    require(p.is_file(),f'expected file: {p}');return hashfile(p)
def saved(root):
    b=join(root,BACK)
    m=json.loads(join(b,'manifest.json').read_text('utf-8'))
    require(m['version'] in BIN and set(m['files'])==set(VP+[CFG]+OFFFILES+NEW),'invalid backup manifest')
    for k,row in m['files'].items():
        if row['before'] is not None:require(hash_if_file(join(b,k))==row['before'],'backup mismatch: '+k)
    return b,m
def state(root):
    rootok(root);b,m=saved(root);drift=[k for k,row in m['files'].items() if hash_if_file(join(root,k)) not in ({m['files'][v]['after'] for v in VP} if k==ACTIVE else {row['after']})]
    if drift:print('Not fully patched (or restored); mismatches:',', '.join(drift))
    else:print(m['version']+': patched files match manifest; runtime still requires fp_status verification')
    return not drift
def restore(root):
    rootok(root);procguard();b,m=saved(root)
    for k,row in m['files'].items():require(hash_if_file(join(root,k)) in ({row['before'],row['after']}|({m['files'][v]['after'] for v in VP} if k==ACTIVE else set())),'outside edit detected, refusing rollback: '+k)
    for k,row in m['files'].items():
        p=join(root,k)
        if hash_if_file(p)==row['before']:continue
        if row['before'] is None:p.unlink()
        else:atomic(p,join(b,k).read_bytes())
    require(all(hash_if_file(join(root,k))==x['before'] for k,x in m['files'].items()),'rollback readback failed')
    parent=join(root,PL+'FairPractice')
    if parent.exists() and not list(parent.iterdir()):parent.rmdir()
    print('Restored every affected original byte; verified. Backup retained at '+str(b))
def apply(root):
    procguard();ver=detect(root);upd=staged(root,ver);b=join(root,BACK)
    require(not b.exists(),'existing backup; refuse to overwrite it; use status/restore')
    b.mkdir();rows={}
    # Precopy/validate 100% before changing the first live-copy file.
    for k,v in upd.items():
        p=join(root,k);before=hash_if_file(p);rows[k]={'before':before,'after':None if v is None else digest(v)}
        if before is not None:
            bp=join(b,k);bp.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(p,bp)
            require(hashfile(bp)==before,'backup validation failed: '+k)
    atomic(join(b,'manifest.json'),json.dumps({'version':ver,'files':rows},indent=2).encode())
    try:
        for k,v in upd.items():
            p=join(root,k);require(hash_if_file(p)==rows[k]['before'],'concurrent edit detected: '+k)
            if v is None:p.unlink()
            else:atomic(p,v)
        require(state(root),'apply readback failed')
    except BaseException:
        restore(root);raise
    print('Ready for private competitive mode only. No game or server was started.')
def main():
    p=argparse.ArgumentParser(description=__doc__);sub=p.add_subparsers(dest='action',required=True)
    for op in ('check','apply','restore','status'):
        a=sub.add_parser(op);a.add_argument('csgo',type=Path)
        if op=='apply':a.add_argument('--private-copy',required=True,action='store_true',help='confirm a local/private practice installation, never public')
    q=sub.add_parser('build');q.add_argument('official_zip',type=Path);q.add_argument('--out',type=Path)
    a=p.parse_args()
    if a.action=='build':
        src=a.official_zip.absolute();out=a.out.absolute() if a.out else src.parent/('CS2-FairPractice-'+tagzip(src)+'.zip');pack(src,out);return
    root=a.csgo.absolute()
    if a.action=='check':v=detect(root);staged(root,v);print(v+': clean, supported Windows private installation; no file changed')
    elif a.action=='apply':apply(root)
    elif a.action=='status':sys.exit(0 if state(root) else 2)
    else:restore(root)
if __name__=='__main__':
    try:main()
    except (OSError,ValueError,KeyError,subprocess.SubprocessError,zipfile.BadZipFile) as e:sys.exit('STOP: '+str(e))
