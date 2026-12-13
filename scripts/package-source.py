from pathlib import Path
import zipfile,hashlib,json,datetime
root=Path(__file__).resolve().parents[1];out=root/'artifacts';out.mkdir(exist_ok=True)
files=[]
for folder in ['src','tests','scripts','installer','docs','reference/official','reference/protocol','.config']:
    base=root/folder
    if not base.exists():continue
    for p in base.rglob('*'):
        if not p.is_file() or any(s in ('bin','obj','pages','text','__pycache__') for s in p.relative_to(base).parts):continue
        if '/wwwroot/lib/' in p.as_posix():continue
        if p.suffix in ('.db','.protected','.pfx','.key','.sefbak'):raise RuntimeError('Sensitive file would be included: '+str(p))
        files.append(p)
for name in ['README.md','THIRD-PARTY-NOTICES.md','ThesisPos.slnx','Directory.Build.props','global.json','dotnet-tools.json','.gitignore','Start-ThesisPOS.ps1','Start-ThesisPOS.cmd']:
    files.append(root/name)
target=out/'ThesisPOS-0.1.0-candidate-source.zip'
manifest=[]
with zipfile.ZipFile(target,'w',zipfile.ZIP_DEFLATED,compresslevel=9) as z:
    for p in sorted(set(files)):
        relative=p.relative_to(root).as_posix();data=p.read_bytes();info=zipfile.ZipInfo(relative,(2026,11,28,0,0,0));info.compress_type=zipfile.ZIP_DEFLATED;z.writestr(info,data)
        manifest.append({'path':relative,'sha256':hashlib.sha256(data).hexdigest()})
    z.writestr('source-manifest.json',json.dumps(manifest,indent=2))
hashes=[]
for p in sorted(out.glob('*.zip')):hashes.append(hashlib.sha256(p.read_bytes()).hexdigest()+'  '+p.name)
(out/'SHA256SUMS.txt').write_text('\n'.join(hashes)+'\n',encoding='utf-8')
print(target, target.stat().st_size, 'bytes;',len(manifest),'files; no databases/private keys included')
