"""Download the live ATK index and referenced documents; never execute downloaded code."""
from pathlib import Path
import requests, re, hashlib, json, datetime, concurrent.futures
root = Path(__file__).resolve().parents[1] / 'reference' / 'official'
root.mkdir(parents=True, exist_ok=True)
base = 'https://apps.atk-ks.org/sefaplikimi/'
s = requests.Session()
html = s.get(base, timeout=90); html.raise_for_status()
(root/'index.html').write_text(html.text, encoding='utf-8')
urls = sorted(set(re.findall(r'(?:href|src)=[\"\']([^\"\']+\.(?:pdf|docx))', html.text)))
def download(url):
    url = requests.compat.urljoin(base,url)
    try:
        r = requests.get(url,timeout=90); r.raise_for_status()
    except Exception as e: return {'url':url,'error':str(e)}
    name = url.rsplit('/',1)[-1]; (root/name).write_bytes(r.content)
    return {'url':url, 'file':name, 'sha256':hashlib.sha256(r.content).hexdigest(), 'bytes':len(r.content)}
with concurrent.futures.ThreadPoolExecutor(max_workers=6) as pool:
    entries=list(pool.map(download,urls))
for name,url in [('application.html',base+'Application/Create'),('preapplication.html',base+'PreApplication/Create'),('verify.html',base+'PreApplication/VerifyTests'),('swagger.json','https://fiskalizimi-test.atk-ks.org/swagger/doc.json'),('legislation.html','https://www.atk-ks.org/portfolio/legjislacioni-perkates/')]:
    try:
        r=s.get(url,timeout=90); r.raise_for_status(); (root/name).write_bytes(r.content)
        entries.append({'url':url,'file':name,'sha256':hashlib.sha256(r.content).hexdigest()})
    except Exception as e: entries.append({'url':url,'error':str(e)})
(root/'manifest.json').write_text(json.dumps({'retrievedUtc':datetime.datetime.now(datetime.timezone.utc).isoformat(),'sources':entries},indent=2),encoding='utf-8')
print(json.dumps(entries,indent=2))
