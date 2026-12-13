"""Acceptance checks against the running LOCAL SIMULATION. Never connects to ATK."""
from pathlib import Path
import requests, re, json, uuid, datetime, sys, os
base='http://127.0.0.1:5187'
root=Path(__file__).resolve().parents[1]
login=Path(sys.argv[1]) if len(sys.argv)>1 else root/'.data/manual/Simulation/initial-login.txt'
pin=os.environ.get('LEVA_TEST_PIN')
if not pin: raise SystemExit('Set LEVA_TEST_PIN to an enrolled manager PIN before running these checks.')
s=requests.Session()
html=s.get(base+'/Login',timeout=30).text
token=re.search(r'name="__RequestVerificationToken" type="hidden" value="([^"]+)"',html).group(1)
r=s.post(base+'/Login',data={'Username':os.environ.get('LEVA_TEST_USER','admin'),'Pin':pin,'__RequestVerificationToken':token},timeout=30)
assert r.status_code==200 and '/Login' not in r.url, 'Login failed'
session=s.get(base+'/api/session',timeout=30).json()
assert session['environment']=='Simulation'
s.headers['X-CSRF-TOKEN']=session['token']
results=[]
def check(name,condition):
    assert condition,name
    results.append({'scenario':name,'result':'PASS','kind':'Local HTTP simulation'})
    print('PASS',name)
def post(path,body):
    r=s.post(base+'/api'+path,json=body,timeout=90)
    assert r.ok,(path,r.status_code,r.text)
    return r
def guid():return str(uuid.uuid4())
state=s.get(base+'/api/state',timeout=30).json()
baseline=s.get(base+'/api/reports',timeout=30).json()
if not state['merchant']:post('/seed',{})
products=s.get(base+'/api/products',timeout=30).json()
item=next(p for p in products if p['barcode']=='1001')
command={'commandId':guid(),'lines':[{'productId':item['id'],'quantity':1,'discountPercent':0}],'payments':[{'method':'Cash','tendered':2,'applied':1}]}
quote=post('/quote',command).json();check('EUR 1.00 quote and VAT',quote['grossCents']==100 and quote['taxCents']==15)
sale=post('/checkout',command).json(); duplicate=post('/checkout',command).json();check('Idempotent HTTP checkout',sale==duplicate)
check('Interrupted command can be resolved by UUID',s.get(base+'/api/commands/'+command['commandId'],timeout=30).json()['id']==sale['id'])
detail=s.get(base+'/api/receipts/'+str(sale['id']),timeout=30).json();check('Simulation never accepted by ATK',detail['delivery']['state']=='Simulated' and not detail['delivery']['transactionNo'])
conflict={**command,'payments':[{'method':'Cash','tendered':3,'applied':1}]};check('Same command altered rejected',s.post(base+'/api/checkout',json=conflict,timeout=30).status_code==400)
cancel=post('/corrections',{'commandId':guid(),'originalId':sale['id'],'type':2,'reason':'HTTP acceptance cancellation','quantities':{},'refundMethod':'Cash'}).json()
check('Cancellation references original',s.get(base+'/api/receipts/'+str(cancel['id']),timeout=30).json()['snapshot']['referenceId']==sale['id'])
check('Cannot reverse canceled goods twice',s.post(base+'/api/corrections',json={'commandId':guid(),'originalId':sale['id'],'type':3,'reason':'duplicate','quantities':{'1':1},'refundMethod':'Cash'},timeout=30).status_code==400)
sale_b=post('/checkout',{**command,'commandId':guid(),'payments':[{'method':'CreditCard','tendered':1,'applied':1}]}).json()
ret=post('/corrections',{'commandId':guid(),'originalId':sale_b['id'],'type':3,'reason':'HTTP acceptance return','quantities':{'1':.5},'refundMethod':'CreditCard'}).json()
check('Partial return uses original amounts',s.get(base+'/api/receipts/'+str(ret['id']),timeout=30).json()['snapshot']['grossCents']==50)
out=root/'artifacts/evidence/http';out.mkdir(parents=True,exist_ok=True)
evidence=post('/receipts/'+str(sale_b['id'])+'/evidence',{}).content;(out/'receipt-evidence.json').write_bytes(evidence)
html=post('/receipts/'+str(sale_b['id'])+'/electronic',{'copy':False,'consent':True}).content;(out/'receipt-original.html').write_bytes(html)
check('Electronic original has signed QR',b'data:image/png;base64,' in html and b'ORIGJINAL' in html)
check('Second original blocked',s.post(base+'/api/receipts/'+str(sale_b['id'])+'/electronic',json={'copy':False,'consent':True},timeout=30).status_code==400)
copy=post('/receipts/'+str(sale_b['id'])+'/electronic',{'copy':True,'consent':True}).content;check('Copy visibly marked',b'KOPJE E KUPONIT' in copy)
post('/offline',{'offline':True});offline=post('/checkout',{**command,'commandId':guid(),'offline':True}).json();check('Offline receipt remains pending',s.get(base+'/api/receipts/'+str(offline['id']),timeout=30).json()['delivery']['state']=='Pending')
post('/offline',{'offline':False});post('/queue/retry',{})
pdf=post('/export',{'format':'pdf','unsent':False}).content;(out/'report.pdf').write_bytes(pdf);check('PDF export',pdf.startswith(b'%PDF'))
csv=post('/export',{'format':'csv','unsent':False}).content;(out/'report.csv').write_bytes(csv);check('CSV export',b'CouponId' in csv)
check('Official request required for unsent export',s.post(base+'/api/export',json={'format':'csv','unsent':True},timeout=30).status_code==400)
audit=s.get(base+'/api/audit',timeout=30).json();check('Audit chain valid',audit['valid'])
summary=s.get(base+'/api/reports',timeout=30).json();check('Reports reconcile sale cancel return and offline sale',summary['count']==baseline['count']+5 and summary['grossCents']==baseline['grossCents']+150 and summary['taxCents']==baseline['taxCents']+22)
backup=post('/backup',{'password':'Acceptance-backup-only-2026!'}).content;check('Encrypted backup magic',backup.startswith(b'SEFBK1'))
(root/'.data/http-acceptance.sefbak').write_bytes(backup)
no_csrf=requests.Session();no_csrf.cookies.update(s.cookies);check('POST requires CSRF token',no_csrf.post(base+'/api/seed',json={},timeout=30).status_code==400)
check('Untrusted Host rejected',s.get(base+'/api/state',headers={'Host':'attacker.invalid'},timeout=30).status_code in (400,403))
check('Unauthenticated API rejected',requests.get(base+'/api/state',allow_redirects=False,timeout=30).status_code in (302,401))
cashier_name='check-'+guid()[:8];cashier_pin='749286'
post('/operators',{'username':cashier_name,'name':'HTTP acceptance cashier','role':'Cashier','pin':cashier_pin})
cashier=requests.Session();page=cashier.get(base+'/Login',timeout=30).text;login_token=re.search(r'name="__RequestVerificationToken" type="hidden" value="([^"]+)"',page).group(1)
cashier.post(base+'/Login',data={'Username':cashier_name,'Pin':cashier_pin,'__RequestVerificationToken':login_token},timeout=30)
cashier_session=cashier.get(base+'/api/session',timeout=30).json();cashier.headers['X-CSRF-TOKEN']=cashier_session['token']
check('Cashier denied manager reports',cashier.get(base+'/api/reports',allow_redirects=False,timeout=30).status_code==403)
check('Cashier denied settings changes',cashier.post(base+'/api/settings',json=state['merchant'] or {},allow_redirects=False,timeout=30).status_code==403)
(out/'results.json').write_text(json.dumps({'timeUtc':datetime.datetime.now(datetime.timezone.utc).isoformat(),'version':session['version'],'environment':session['environment'],'results':results,'realAtkAcceptance':False,'physicalPrinterTest':False},indent=2),encoding='utf-8')
print('HTTP checks complete:',len(results))
