from pathlib import Path
import requests,re,json,sys
base='http://127.0.0.1:5187';s=requests.Session()
login=Path(sys.argv[1]);password=re.search(r'Password: (.+)',login.read_text(encoding='utf-8')).group(1)
page=s.get(base+'/Login',timeout=20);token=re.search(r'name="__RequestVerificationToken" type="hidden" value="([^"]+)"',page.text).group(1)
response=s.post(base+'/Login',data={'Username':'admin','Password':password,'__RequestVerificationToken':token},timeout=30)
assert '/Login' not in response.url
state=s.get(base+'/api/state',timeout=20).json();report=s.get(base+'/api/reports',timeout=20).json();audit=s.get(base+'/api/audit',timeout=20).json()
assert state['environment']=='Simulation' and not state['blockReason'] and audit['valid']
data={'environment':state['environment'],'count':report['count'],'grossCents':report['grossCents'],'taxCents':report['taxCents'],'ids':[r['id'] for r in report['rows']],'auditValid':audit['valid'],'pending':state['pending']}
for asset in ['/css/app.css','/js/app.js']:
    assert s.get(base+asset,timeout=20).status_code==200
Path(sys.argv[2]).write_text(json.dumps(data,indent=2),encoding='utf-8')
print('Probe OK:',data['count'],'receipts, audit valid, static assets available.')
