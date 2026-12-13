"""Retain upstream redistributable license texts with provenance; never execute downloads."""
from pathlib import Path
import concurrent.futures, datetime, hashlib, json, requests

root = Path(__file__).resolve().parents[1]
out = root / 'docs/licenses'
out.mkdir(parents=True, exist_ok=True)
sources = {
    'Google.Protobuf-3.36.2-LICENSE.txt': 'https://raw.githubusercontent.com/protocolbuffers/protobuf/v36.2/LICENSE',
    'PDFsharp-6.2.3-LICENSE.txt': 'https://raw.githubusercontent.com/empira/PDFsharp/v6.2.3/LICENSE',
    'SQLitePCLRaw-2.1.11-LICENSE.txt': 'https://raw.githubusercontent.com/ericsink/SQLitePCL.raw/v2.1.11/LICENSE.TXT',
    'SQLCipher-upstream-LICENSE.md': 'https://raw.githubusercontent.com/sqlcipher/sqlcipher/master/LICENSE.md',
    'EntityFrameworkCore-10.0.15-LICENSE.txt': 'https://raw.githubusercontent.com/dotnet/efcore/v10.0.15/LICENSE.txt',
    'Grpc-upstream-LICENSE.txt': 'https://raw.githubusercontent.com/grpc/grpc/master/LICENSE',
}

def freeze(item):
    name, url = item
    response = requests.get(url, timeout=30)
    response.raise_for_status()
    data = response.content
    if len(data) < 500 or b'<html' in data.lower():
        raise RuntimeError('Unexpected license response: ' + url)
    (out / name).write_bytes(data)
    return {'file': name, 'url': url, 'sha256': hashlib.sha256(data).hexdigest()}

with concurrent.futures.ThreadPoolExecutor(max_workers=6) as pool:
    entries = list(pool.map(freeze, sources.items()))
(out / 'upstream-manifest.json').write_text(json.dumps({
    'retrievedUtc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
    'note': 'SQLCipher native binary is from the locked SQLitePCLRaw package; the upstream license is retained separately, not asserted as native binary version provenance. gRPC compiler tooling retains the project Apache license.',
    'sources': entries,
}, indent=2), encoding='utf-8')
print('Retained', len(entries), 'upstream license texts.')
