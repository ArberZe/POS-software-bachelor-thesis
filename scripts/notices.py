from pathlib import Path
import json,xml.etree.ElementTree as ET,shutil
root=Path(__file__).resolve().parents[1]
assets=json.loads((root/'src/ThesisPos/obj/project.assets.json').read_text(encoding='utf-8'))
cache=Path(next(iter(assets['packageFolders'])))
out=root/'docs/licenses';out.mkdir(parents=True,exist_ok=True)
lines=['# Third-party notices — ThesisPOS','', 'Dependencies are pinned in NuGet lock files. This inventory includes build-time dependencies as well as deployed runtime components. Package authors retain their respective rights. Package and .NET runtime license texts and notices are retained under docs/licenses. Supplemental upstream license provenance is recorded in docs/licenses/upstream-manifest.json.','', '| Package | Version | Declared license | Project / license reference |','|---|---|---|---|']
for name,library in sorted(assets['libraries'].items()):
    if library.get('type')!='package':continue
    folder=cache/library['path']; spec=next(folder.glob('*.nuspec'));doc=ET.parse(spec).getroot()
    def value(key):return next((e.text or '' for e in doc.iter() if e.tag.split('}')[-1]==key),'')
    package,version=name.split('/')
    lines.append('| '+' | '.join([package,version,value('license') or 'See package notices',value('projectUrl') or value('licenseUrl')])+ ' |')
    for f in folder.glob('**/*'):
        if f.is_file() and ('license' in f.name.lower() or 'notice' in f.name.lower()) and f.stat().st_size<2_000_000 and f.suffix.lower() not in ('.dll','.pdb','.xml'):
            dest=out/(package+'-'+version+'-'+f.name);shutil.copy2(f,dest)
lines+=['','## ATK reference','The pinned schema/reference is MIT licensed. Copyright and full terms: docs/licenses/ATK-reference-LICENSE.txt. Commit: 97366ef31ab1c6b4ebd9326647250d0230ed2cef.','', '## SQLite / SQLCipher','SQLite is in the public domain. SQLCipher open-source code is distributed under its BSD-style terms; SQLitePCLRaw wrappers use Apache-2.0. Confirm any separately selected commercial codec/provider license before substitution. The bundled SQLCipher library is the pinned open-source package, not a commercial license claim.','', '## Product and official documents','No license to ATK marks or approval of ThesisPOS is granted by inclusion of public reference documents. Applicant-supplied branding and fiscal artwork require the appropriate authority. The owner must approve the final distribution license for their product; this notice does not change third-party rights.']
shutil.copy2(root/'reference/protocol/LICENSE',out/'ATK-reference-LICENSE.txt')
for package in ['microsoft.netcore.app.runtime.win-x64','microsoft.aspnetcore.app.runtime.win-x64']:
    folder=cache/package/'10.0.15'
    if not folder.exists():raise RuntimeError('Publish win-x64 first to restore runtime notices: '+str(folder))
    for f in folder.iterdir():
        if f.is_file() and ('license' in f.name.lower() or 'notice' in f.name.lower()):shutil.copy2(f,out/(package+'-10.0.15-'+f.name))
(root/'THIRD-PARTY-NOTICES.md').write_text('\n'.join(lines)+'\n',encoding='utf-8')
print('Inventoried',len(assets['libraries']),'package dependencies')
