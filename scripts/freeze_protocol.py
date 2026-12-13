import requests, pathlib, json, concurrent.futures
p=pathlib.Path('reference/protocol')
sha=json.loads((p/'commit.json').read_text(encoding='utf-8'))['sha']
names=['models.proto','readme.md','LICENSE','fiskalizimi/Pki.cs','fiskalizimi/CsrRequest.cs','fiskalizimi/Signer.cs','fiskalizimi/Program.cs','fiskalizimi/ModelBuilder.cs']
def get(n):
    r=requests.get('https://raw.githubusercontent.com/fiskalizimi/pos-csharp/'+sha+'/'+n,timeout=60)
    r.raise_for_status()
    (p/n.replace('/','_')).write_bytes(r.content)
with concurrent.futures.ThreadPoolExecutor(6) as pool: list(pool.map(get,names))
print('Reference source pinned: '+sha)
