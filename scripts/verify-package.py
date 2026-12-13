"""Verify the release manifest against the binary archive without running its code."""
from pathlib import Path, PurePosixPath
import datetime, hashlib, json, zipfile

root = Path(__file__).resolve().parents[1]
target = root / 'artifacts/ThesisPOS-0.1.0-candidate-win-x64.zip'
with zipfile.ZipFile(target) as archive:
    names = archive.namelist()
    assert len(names) == len(set(names)), 'Duplicate archive entries'
    files = {name for name in names if not name.endswith('/')}
    for name in files:
        p = PurePosixPath(name)
        assert not p.is_absolute() and '..' not in p.parts and ':' not in name and '\\' not in name, name
        assert not any(part in ('.data', 'initial-login.txt') for part in p.parts), name
        assert p.suffix.lower() not in ('.db', '.protected', '.pfx', '.key', '.sefbak'), name
    manifest = json.loads(archive.read('release-manifest.json').decode('utf-8-sig'))
    listed = {entry['path'] for entry in manifest['files']}
    assert files == listed | {'release-manifest.json'}, 'Unlisted or missing archive files'
    for entry in manifest['files']:
        data = archive.read(entry['path'])
        assert len(data) == entry['bytes'], entry['path']
        assert hashlib.sha256(data).hexdigest() == entry['sha256'], entry['path']
    for required in ['app/ThesisPos.exe', 'Start-ThesisPOS.cmd', 'Start-ThesisPOS.ps1',
                     'installer/Install-ThesisPOS.ps1', 'installer/Uninstall-ThesisPOS.ps1',
                     'README.md',
                     'docs/licenses/microsoft.netcore.app.runtime.win-x64-10.0.15-LICENSE.TXT',
                     'docs/licenses/microsoft.aspnetcore.app.runtime.win-x64-10.0.15-LICENSE.txt']:
        assert required in files, required
    pdfs = [name for name in files if name.startswith('docs/submission/') and name.endswith('.pdf')]
    assert len(pdfs) == 0, 'Legacy submission documents must not be packaged'
result = {
    'timeUtc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
    'result': 'PASS', 'archive': target.name, 'files': len(files),
    'sha256': hashlib.sha256(target.read_bytes()).hexdigest(),
    'submissionPdfs': len(pdfs), 'allManifestHashesMatch': True,
    'databasesPrivateKeysAndInitialPasswordsExcluded': True,
    'elevatedServiceInstallationTested': False, 'atkCertification': False,
}
(root / 'artifacts/evidence/package-checks.json').write_text(json.dumps(result, indent=2), encoding='utf-8')
print('PASS:', len(files), 'binary package files; all hashes verified;', len(pdfs), 'submission PDFs.')
