"""Read-only UI checks on the local simulation; invalid input checks cannot create fiscal records."""
from pathlib import Path
import requests, re, json, os, datetime, fitz
root=Path(__file__).resolve().parents[1]
base=os.environ.get('POS_TEST_URL','http://127.0.0.1:5187')
temporary=root/'tmp/ui-localization';temporary.mkdir(parents=True,exist_ok=True)
results=[]
def check(name,value):
    assert value,name
    results.append({'scenario':name,'result':'PASS'})
    print('PASS',name)
def visible(html):
    html=re.sub(r'<script\b[^>]*>.*?</script>','',html,flags=re.S)
    return __import__('html').unescape(re.sub(r'<[^>]*>',' ',html))
s=requests.Session()
page=s.get(base+'/Login',timeout=20)
check('Albanian default before JavaScript',page.headers['Content-Language']=='sq' and 'Mirë se vini' in visible(page.text) and 'Dobro došli' not in visible(page.text))
check('Selector present by default','id="language"' in page.text)
pin=os.environ.get('POS_TEST_PIN')
if not pin: raise SystemExit('Set POS_TEST_PIN to an enrolled manager PIN before running these checks.')
token=re.search(r'name="__RequestVerificationToken" type="hidden" value="([^"]+)"',page.text).group(1)
r=s.post(base+'/Login',data={'Username':os.environ.get('POS_TEST_USER','admin'),'Pin':pin,'__RequestVerificationToken':token},timeout=20)
assert '/Login' not in r.url,'Login failed'
session=s.get(base+'/api/session',timeout=20).json();assert session['environment']=='Simulation'
s.headers['X-CSRF-TOKEN']=session['token']
receipt=s.get(base+'/api/receipts',timeout=20).json()[0]['id']
for language in ['sq','sr']:
    s.cookies.set('LevaSef.Language',language,domain='127.0.0.1',path='/')
    page=s.get(base+'/',timeout=20)
    text=visible(page.text)
    check(language+' server-rendered menu', ('Regjistri' in text and 'Kasa' not in text) if language=='sq' else ('Kasa' in text and 'Regjistri' not in text))
    check(language+' no bilingual labels','TVSH / PDV' not in text and 'Ora / Vreme' not in text and 'Fjalëkalimi / Lozinka' not in text)
    (temporary/('app-'+language+'.html')).write_text(page.text,encoding='utf-8')
    login=s.get(base+'/Login',timeout=20)
    check(language+' login labels',('Mirë se vini' in visible(login.text)) if language=='sq' else ('Dobro došli' in visible(login.text)))
    error=s.post(base+'/api/quote',json={'commandId':'unused','lines':[],'payments':[],'subtotalDiscountPercent':0},timeout=20)
    check(language+' validation message',error.status_code==400 and error.json()['error']==('Shporta është bosh' if language=='sq' else 'Korpa je prazna.'))
    preview=s.get(base+f'/api/receipts/{receipt}/preview',timeout=20)
    check(language+' receipt preview labels',('KOPJE E KUPONIT' in visible(preview.text) and 'KOPIJA RAČUNA' not in visible(preview.text)) if language=='sq' else ('KOPIJA RAČUNA' in visible(preview.text) and 'KOPJE E KUPONIT' not in visible(preview.text)))
    check(language+' receipt footer single language','JO PËR SHITJE REALE / NIJE ZA STVARNU PRODAJU' not in visible(preview.text))
    check(language+' receipt has no bilingual demo product names','Bukë / Hleb' not in visible(preview.text) and 'Mollë / Jabuke' not in visible(preview.text))
    search='Artikull prove' if language=='sq' else 'Probni artikal'
    matches=s.get(base+'/api/products',params={'search':search},timeout=20).json()
    check(language+' translated product name search',any(p['barcode']=='1001' for p in matches))
    report=s.post(base+'/api/export',json={'format':'pdf','unsent':False},timeout=30)
    assert report.ok
    pdf=fitz.open(stream=report.content,filetype='pdf');text=''.join(page.get_text() for page in pdf)
    check(language+' PDF labels',('RAPORT JOFISKAL' in text and 'NEFISKALNI' not in text) if language=='sq' else ('NEFISKALNI' in text and 'RAPORT JOFISKAL' not in text))
    check(language+' PDF totals single language','GJITHSEJ / UKUPNO' not in text and 'TVSH / PDV' not in text)
    (temporary/('report-'+language+'.pdf')).write_bytes(report.content)
# An unsupported preference must fall back to Albanian, regardless of browser Accept-Language.
s.cookies.set('LevaSef.Language','de',domain='127.0.0.1',path='/')
page=s.get(base+'/Login',headers={'Accept-Language':'sr'},timeout=20)
check('Invalid preference falls back to Albanian',page.headers['Content-Language']=='sq')
(root/'artifacts/evidence/localization-http.json').write_text(json.dumps({'timeUtc':datetime.datetime.now(datetime.timezone.utc).isoformat(),'results':results},indent=2),encoding='utf-8')
