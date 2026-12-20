"""Exercises the user-facing Python CLI against both actual, pinned Windows archives."""
from pathlib import Path
import sys,subprocess,tempfile,zipfile,hashlib,os,re
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
import practice as p
def run(*args,ok=True):
 a=subprocess.run([sys.executable,str(p.HERE/'practice.py'),*map(str,args)],capture_output=True,text=True)
 if (a.returncode==0)!=ok:raise RuntimeError(f'CLI {args}: {a.returncode} {a.stderr} {a.stdout}')
 return a.stdout+a.stderr
def ck(b,m):
 if not b:raise AssertionError(m)
 print('PASS '+m,flush=True)
def auditv(old,new):
 for (e,x,n,b0),(ee,xx,nn,b) in zip(p.readv(old),p.readv(new)):
  assert (e,x,n)==(ee,xx,nn)
  if e!=b'db':
   assert b==b0;continue
  for s in b.splitlines():
   m=p.LINE.match(s)
   if not m:continue
   key=m[2].decode().lower();v=m[4]
   if key=='skill':assert float(v)<=61
   if key=='reactiontime':assert .1999<=float(v)<=.3051
   if key=='attackdelay':assert .064<=float(v)<=.111
   if key=='aimfocusinitial':assert 3.19<=float(v)<=5.01
   if key in p.FIXED:assert v.decode()==p.FIXED[key]
  assert [m for m in b0.splitlines() if b'WeaponPreference =' in m]==[m for m in b.splitlines() if b'WeaponPreference =' in m]
def suite(arc):
 tag=p.tagzip(arc);print('FIXTURE',tag, 'stock ZIP SHA-256',p.hashfile(arc),flush=True)
 with tempfile.TemporaryDirectory(prefix='fairpractice-fixture-') as tmp,zipfile.ZipFile(arc) as orig:
  d=Path(tmp);root=d/'game'/'csgo';root.mkdir(parents=True)
  # Exact real files; do not run the game's, installer's or panel's binaries.
  stock=p.refs()[tag]['files']
  for f in stock:
   path=root/f;path.parent.mkdir(parents=True,exist_ok=True);path.write_bytes(orig.read(f))
  initial={f:p.hashfile(root/f) for f in stock}
  ck(tag in run('check',root),f'{tag} clean original detected with no writes')
  cfg=root/p.CFG;bak=cfg.read_bytes();cfg.write_bytes(bak+b'// custom');run('apply',root,'--private-copy',ok=False)
  ck(not(root/p.BACK).exists() and all((root/f).exists() for f in p.OFFFILES),f'{tag} modified local configuration rejected before writes')
  cfg.write_bytes(bak)
  add=root/p.PL/'Extra'/'Extra.dll';add.parent.mkdir();add.write_bytes(b'fixture');run('check',root,ok=False);add.unlink();add.parent.rmdir()
  ck(not(root/p.BACK).exists(),f'{tag} extra plugin refused before writes')
  ck('patched files match manifest' in run('apply',root,'--private-copy'),f'{tag} guarded real-package apply + readback')
  ck(all(not(root/f).exists() for f in p.OFFFILES) and all((root/f).is_file() for f in p.NEW),f'{tag} incompatible aim, fake-utility and reveal components not loaded')
  ck((root/p.NEW[0]).read_bytes()==(p.HERE/'bin'/p.BIN[tag]/'FairPractice.dll').read_bytes(),f'{tag} correct server assembly selected')
  for f in p.VP:auditv(orig.read(f),(root/f).read_bytes())
  ck(True,f'{tag} 4 VPKs in real loader layout: all live profile overrides capped, other VPK entries and weapon choices unchanged')
  ck('exec my_bot_normal_config.cfg' in (root/'cfg/gamemode_competitive_offline.cfg').read_text() and 'csgo/overrides/botprofile.vpk' in (root/'gameinfo.gi').read_text() and b'bot_allow_grenades 1' in cfg.read_bytes(),f'{tag} real competitive entry -> cfg + mounted VPK, native inventory enabled')
  bad=cfg.read_bytes();cfg.write_bytes(bad+b'// user changed')
  ck('outside edit' in run('restore',root,ok=False) and (root/p.NEW[0]).exists(),f'{tag} restore refuses unrelated edits before reversing anything')
  cfg.write_bytes(bad)
  (root/p.ACTIVE).write_bytes((root/p.VP[1]).read_bytes())
  ck('match manifest' in run('status',root),f'{tag} legitimate Panel preset switch recognized')
  ck('Restored every affected original byte' in run('restore',root) and all(p.hashfile(root/f)==v for f,v in initial.items()) and not any((root/f).exists() for f in p.NEW),f'{tag} rollback returns all {len(initial)} reference-file hashes to original')
  output=d/'fresh.zip';ck('verified fresh practice package' in run('build',arc,'--out',output),f'{tag} user-facing fresh ZIP builder verifies every payload CRC')
  with zipfile.ZipFile(output) as repaired:
   names=set(repaired.namelist());keep=set(orig.namelist())-{n for n in orig.namelist() if any(n.startswith(p.PL+x+'/') for x in p.OFF) or n==p.OFFFILES[-1]}
   ck(names==keep|set(p.NEW),f'{tag} file set: only declared retirements and 2 added managed files')
   ck(all(orig.read(n)==repaired.read(n) for n in keep-set(p.VP+[p.CFG])),f'{tag} all retained unrelated files byte identical')
  same=p.hashfile(output);ck('output exists' in run('build',arc,'--out',output,ok=False) and p.hashfile(output)==same,f'{tag} never overwrites existing output')
  ck(p.hashfile(arc) in p.VERS,f'{tag} input archive still byte-exact')
if __name__=='__main__':
 if len(sys.argv)!=3:sys.exit('usage: python tests/packaging.py official-v1.4.7.zip official-v1.4.10.zip')
 for a in sys.argv[1:]:suite(Path(a))
 with tempfile.TemporaryDirectory() as t:
  x=Path(t)/'wrong.zip';x.write_bytes(b'x')
  ck('unknown input SHA-256' in run('build',x,'--out',Path(t)/'out.zip',ok=False) and not(Path(t)/'out.zip').exists(),'unsupported archive refused before writing')
