from pathlib import Path
import requests,json,hashlib,datetime,re
root=Path(__file__).resolve().parents[1]/'reference/official'
manifest=json.loads((root/'manifest.json').read_text(encoding='utf-8'))
now=datetime.datetime.now(datetime.timezone.utc).isoformat()
for name,url in [('index.html','https://apps.atk-ks.org/sefaplikimi/'),('application.html','https://apps.atk-ks.org/sefaplikimi/Application/Create'),('swagger.json','https://fiskalizimi-test.atk-ks.org/swagger/doc.json'),('legislation.html','https://www.atk-ks.org/portfolio/legjislacioni-perkates/')]:
    entry={'url':url,'retrievedUtc':now}
    try:
        response=requests.get(url,timeout=30);response.raise_for_status()
        (root/name).write_bytes(response.content)
        entry.update(file=name,sha256=hashlib.sha256(response.content).hexdigest(),bytes=len(response.content))
        if name=='index.html':
            documents=set(re.findall(r'(?:href|src)=[\"\']([^\"\']+\.(?:pdf|docx))',response.text))
            entry['linkedDocuments']=sorted(documents)
            entry['newUnreviewedDocuments']=[url for url in documents if not(root/url.rsplit('/',1)[-1]).exists()]
        print(name,'OK')
    except Exception as e:entry['error']=str(e);print(name,type(e).__name__)
    manifest['sources']=[s for s in manifest['sources'] if s['url']!=url]+[entry]
manifest['packagingReviewUtc']=now
(root/'manifest.json').write_text(json.dumps(manifest,indent=2),encoding='utf-8')
