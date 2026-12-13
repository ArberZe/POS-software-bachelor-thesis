"""Isolated Simulation acceptance + visual basket checks. Never sends a real print job."""
from pathlib import Path
import datetime, json, os, re, subprocess, time, uuid
import requests
from playwright.sync_api import sync_playwright

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / 'artifacts/evidence/cashier-workflow'
OUT.mkdir(parents=True, exist_ok=True)
DATA = ROOT / '.data' / ('workflow-' + uuid.uuid4().hex[:10])
BASE = 'http://127.0.0.1:5197'
results = []
process = None

def check(name, value):
    assert value, name
    results.append({'scenario': name, 'result': 'PASS'})
    print('PASS', name, flush=True)

def start(split=False):
    global process
    log = (OUT / ('host-split.log' if split else 'host.log')).open('w', encoding='utf-8')
    process = subprocess.Popen(['dotnet', str(ROOT/'src/ThesisPos/bin/Release/net10.0/ThesisPos.dll'),
        '--Leva:Mode=Simulation', '--Leva:Port=5197', '--Leva:DataRoot='+str(DATA),
        '--Leva:Features:SplitPaymentsEnabled='+str(split).lower()], cwd=ROOT/'src/ThesisPos',
        stdout=log, stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW)
    for _ in range(100):
        if process.poll() is not None: raise RuntimeError('Isolated host failed; inspect test host log')
        try:
            if requests.get(BASE+'/Login',timeout=1).ok: return
        except requests.RequestException: pass
        time.sleep(.2)
    raise TimeoutError('Isolated host did not start')

def stop():
    global process
    if process and process.poll() is None:
        process.terminate(); process.wait(timeout=20)

def csrf(page):
    return re.search(r'name="__RequestVerificationToken" type="hidden" value="([^"]+)"',page).group(1)

def login(username,pin):
    session=requests.Session()
    page=session.get(BASE+'/Login',timeout=10)
    response=session.post(BASE+'/Login',data={'Username':username,'Pin':pin,'__RequestVerificationToken':csrf(page.text)},timeout=15)
    assert '/Login' not in response.url, 'PIN login failed'
    info=session.get(BASE+'/api/session',timeout=10).json()
    session.headers['X-CSRF-TOKEN']=info['token']
    return session,info

def post(session,path,body):
    response=session.post(BASE+'/api'+path,json=body,timeout=30)
    assert response.ok,(path,response.status_code,response.text)
    return response.json()

try:
    start()
    admin=requests.Session()
    page=admin.get(BASE+'/Login?setup=true',timeout=15)
    password=re.search(r'Password: (.+)',(DATA/'Simulation/initial-login.txt').read_text(encoding='utf-8')).group(1)
    response=admin.post(BASE+'/Login?handler=Setup',data={'Username':'admin','Password':password,'Pin':'628419','ConfirmPin':'628419','__RequestVerificationToken':csrf(page.text)},timeout=20)
    check('Existing administrator can enroll a personal PIN', '/Login' not in response.url)
    check('Bootstrap password file removed after administrator PIN enrollment',not (DATA/'Simulation/initial-login.txt').exists())
    admin,info=login('admin','628419')
    check('Split-payment feature defaults off',info['features']['splitPayments'] is False)
    post(admin,'/seed',{})
    (ROOT/'tmp/ui-localization').mkdir(parents=True,exist_ok=True)
    (ROOT/'tmp/ui-localization/app-sq.html').write_text(admin.get(BASE+'/').text,encoding='utf-8')
    worker_id=post(admin,'/operators',{'username':'cashier-check','name':'Cashier check','role':'Cashier','pin':'739258'})
    post(admin,'/operators',{'username':'maintenance-check','name':'Maintenance check','role':'Maintenance','pin':'821649'})
    cashier,cashier_info=login('cashier-check','739258')
    check('New worker signs in directly with PIN',cashier_info['role']=='Cashier')
    for path in ['/operators','/reports','/audit','/orders']:
        check('Cashier denied '+path,cashier.get(BASE+'/api'+path,allow_redirects=False,timeout=10).status_code==403)
    for path,body in [('/settings',{}),('/operators',{'username':'forbidden','name':'No','role':'Manager','pin':'123456'}),('/operators/1/pin',{'pin':'123456'}),('/enroll',{}),('/backup',{'password':'Not-used-password'})]:
        check('Cashier cannot POST '+path,cashier.post(BASE+'/api'+path,json=body,allow_redirects=False,timeout=10).status_code==403)
    check('Cashier state excludes printer and identity configuration','printerName' not in cashier.get(BASE+'/api/state').json()['merchant'])
    maintenance,_=login('maintenance-check','821649')
    check('Maintenance cannot create staff or access business reports',maintenance.get(BASE+'/api/operators',allow_redirects=False).status_code==403 and maintenance.get(BASE+'/api/reports',allow_redirects=False).status_code==403)
    check('Maintenance can read technical audit',maintenance.get(BASE+'/api/audit').ok)
    products=admin.get(BASE+'/api/products').json();item=next(p for p in products if p['barcode']=='1001')
    sale={'commandId':str(uuid.uuid4()),'lines':[{'productId':item['id'],'quantity':1,'discountPercent':0}],'payments':[{'method':'Cash','tendered':1,'applied':1}]}
    receipt=post(cashier,'/checkout',sale)
    check('Cashier sale remains idempotent',post(cashier,'/checkout',sale)==receipt)
    recent=cashier.get(BASE+'/api/receipts/recent').json()
    check('Recent sales include newest receipt and print status',recent[0]['id']==receipt['id'] and recent[0]['printAttempts']==0)
    check('Failure-report API rejects receipts never printed',cashier.post(BASE+f"/api/receipts/{receipt['id']}/report-print-failure",json={}).status_code==400)
    check('Maintenance cannot report cashier printing failures',maintenance.post(BASE+f"/api/receipts/{receipt['id']}/report-print-failure",json={}).status_code==403)
    split={**sale,'commandId':str(uuid.uuid4()),'payments':[{'method':'Cash','tendered':.5,'applied':.5},{'method':'CreditCard','tendered':.5,'applied':.5}]}
    check('Server blocks split payment when feature is off',cashier.post(BASE+'/api/checkout',json=split).status_code==400)
    discounted={**sale,'commandId':str(uuid.uuid4()),'subtotalDiscountPercent':10,'payments':[{'method':'Cash','tendered':.9,'applied':.9}]}
    check('Cashier cannot bypass manager-only adjustment control',cashier.post(BASE+'/api/checkout',json=discounted).status_code==400)
    for i in range(1,101):
        post(admin,'/products',{'barcode':f'LAYOUT{i:03}','name':f'Produkt prove {i:03} - emer i gjate per shporten','price':1.25,'unit':'CP','category':'TT','taxCode':'E','active':True})
    with sync_playwright() as playwright:
        browser=playwright.chromium.launch(channel='msedge',headless=True)
        # Test-only instrumentation needs to evaluate basket state; production CSP stays unchanged.
        context=browser.new_context(viewport={'width':1440,'height':1000},bypass_csp=True)
        page=context.new_page();errors=[];page.on('pageerror',lambda error:errors.append(str(error)))
        login_posts=[]
        page.on('request',lambda request:login_posts.append(request.url) if request.method=='POST' and '/Login' in request.url else None)
        page.goto(BASE+'/Login?setup=true')
        check('First-time PIN setup remains explicitly submitted',page.locator('#pin-login-form').get_attribute('data-auto-login')=='false')
        page.goto(BASE+'/Login');page.locator('#Pin').fill('739258')
        check('PIN cannot auto-submit without a selected worker',not login_posts and page.url.endswith('/Login'))
        page.locator('#Pin').fill('');page.locator('#Username').select_option('cashier-check')
        page.locator('#Pin').fill('000000');page.locator('[role=alert]').wait_for()
        check('Incorrect six-digit PIN is tried once and cleared for retry',len(login_posts)==1 and page.locator('#Pin').input_value()=='')
        for digit in '73925':page.locator('[data-digit="'+digit+'"]').click()
        check('Five keypad digits do not submit login',len(login_posts)==1 and page.locator('#Pin').input_value()=='73925')
        page.screenshot(path=str(OUT/'pin-login.png'),full_page=True)
        page.locator('[data-digit="8"]').click();page.wait_for_url(BASE+'/')
        check('Sixth keypad digit signs in automatically exactly once',len(login_posts)==2)
        page.wait_for_selector('.product-card')
        check('Cashier navigation hides sensitive pages',all(not page.locator('[data-page="'+key+'"]').is_visible() for key in ['settings','users','maintenance','reports','catalog','orders']))
        check('Split-payment button hidden by default',not page.locator('#add-payment').is_visible())
        page.evaluate('addProduct(products[0]);addProduct(products[1]);addProduct(products[0]);')
        page.wait_for_function('quote !== null')
        check('Latest scanned product moves to top and increases quantity',page.evaluate('cart[0].productId===products[0].id&&cart[0].quantity===2'))
        for count in [20,30,50,100]:
            page.evaluate('''async count=>{clearSale();const list=products.filter(p=>p.barcode.startsWith('LAYOUT')).slice(0,count);cart=list.map(p=>({productId:p.id,name:p.name,price:p.price,quantity:1,discountPercent:0})).reverse();renderCart();await updateQuote();}''',count)
            check(f'{count}-item basket has all rows and correct total',page.locator('.basket-row').count()==count and page.locator('#sale-total').inner_text()==f'€{count*1.25:.2f}')
            geometry=page.evaluate('''()=>{const box=document.querySelector('#basket-lines'),total=document.querySelector('.total-row');return{scroll:box.scrollHeight>box.clientHeight,overflow:document.documentElement.scrollWidth>innerWidth,bottom:box.getBoundingClientRect().bottom,total:total.getBoundingClientRect().top,rows:[...document.querySelectorAll('.basket-row')].every(row=>{const cells=[...row.children].map(e=>e.getBoundingClientRect());return cells.every((r,i)=>i===0||r.left>=cells[i-1].right-1);})};}''')
            check(f'{count}-item basket scrolls without overlapping details',geometry['scroll'] and not geometry['overflow'] and geometry['rows'] and geometry['total']>=geometry['bottom'])
            page.screenshot(path=str(OUT/f'basket-{count}.png'),full_page=True)
        page.set_viewport_size({'width':1024,'height':768});page.screenshot(path=str(OUT/'basket-100-1024.png'),full_page=True)
        check('100-item layout fits a 1024-pixel display',page.evaluate('document.documentElement.scrollWidth<=innerWidth'))
        page.set_viewport_size({'width':1440,'height':1000})
        # Stub only print POSTs: exercise click/shortcut wiring without accessing Windows printers.
        printed=[]
        page.route('**/api/receipts/*/print',lambda route:(printed.append(route.request.post_data_json),route.fulfill(status=200,content_type='application/json',body='{"message":"Test print intercepted"}')))
        page.route('**/api/receipts/recent',lambda route:route.fulfill(status=200,content_type='application/json',body=json.dumps([{**recent[0],'printAttempts':1,'printState':'OperatorConfirmed'}])))
        page.evaluate('loadRecentSales()');before=page.evaluate('JSON.stringify(cart)')
        page.keyboard.press('F9');page.wait_for_function('!printBusy')
        check('F9 requests one marked copy without changing basket',printed==[{'copy':True}] and page.evaluate('JSON.stringify(cart)')==before)
        page.locator('[data-drawer=recent-drawer]').click();page.locator('[data-print-receipt]').first.click();page.wait_for_function('!printBusy')
        check('Recent-sale reprint button requests a marked copy',printed==[{'copy':True},{'copy':True}])
        # Complete-sale printing: intercept every print request, including failures and recovery.
        page.unroute('**/api/receipts/recent')
        page.unroute('**/api/receipts/*/print')
        auto_prints=[];print_states={};print_mode={'fail':False};commands=[]
        def intercept_print(route):
            receipt_id=int(route.request.url.split('/')[-2])
            auto_prints.append({'id':receipt_id,**route.request.post_data_json})
            print_states[receipt_id]={'printAttempts':print_states.get(receipt_id,{}).get('printAttempts',0)+1,'printState':'Uncertain' if print_mode['fail'] else 'AssumedPrinted'}
            route.fulfill(status=500 if print_mode['fail'] else 200,content_type='application/json',body=json.dumps({'error':'Test printer unavailable'} if print_mode['fail'] else {'message':'Test print intercepted'}))
        def receipt_detail(route):
            response=route.fetch();body=response.json();receipt_id=int(route.request.url.split('/')[-1])
            body['delivery'].update(print_states.get(receipt_id,{}))
            route.fulfill(response=response,json=body)
        page.route('**/api/receipts/*/print',intercept_print)
        page.route(re.compile(r'/api/receipts/\d+$'),receipt_detail)
        page.on('request',lambda request:commands.append(request.post_data_json) if request.url.endswith('/api/checkout') else None)
        def prepare_sale():
            page.evaluate("async()=>{document.querySelectorAll('dialog[open]').forEach(d=>d.close());clearSale();addProduct(products.find(p=>p.barcode==='1001'));await updateQuote();}")
        def finished():
            page.wait_for_function("!busy && cart.length===0 && sessionStorage.getItem('leva-pending')===null && document.querySelector('.product-card')")
            check('Completed or recovered sale stays on sales page without popup',not page.locator('#receipt-dialog').evaluate('(dialog)=>dialog.open'))
            # Receipt actions are now tested by deliberately opening a recent sale.
            page.locator('[data-drawer=recent-drawer]').click()
            page.locator('.recent-open b').filter(has_text=re.compile(r'^#'+str(auto_prints[-1]['id'])+r'$')).click()
            page.wait_for_function("document.querySelector('#receipt-dialog').open")
        prepare_sale()
        check('Complete-sale button uses the requested Albanian name',page.locator('#issue [data-i=pay]').inner_text()=='Paguaj')
        count_before=admin.get(BASE+'/api/reports').json()['count']
        page.locator('#issue').click();finished()
        check('Completing a sale immediately prints one original',len(auto_prints)==1 and auto_prints[-1]['copy'] is False and admin.get(BASE+'/api/reports').json()['count']==count_before+1)
        check('Receipt only offers a copy and failure reporting',page.locator('#print-original').count()==0 and page.locator('#confirm-print').count()==0 and page.locator('#print-copy').inner_text()=='Printo kopje' and page.locator('#report-print-failure').is_enabled())
        check('Successful printing displays Printuar without confirmation','Printuar' in page.locator('#receipt-detail').inner_text())
        prepare_sale();page.keyboard.press('F8');finished()
        check('F8 also completes and automatically prints',len(auto_prints)==2 and auto_prints[-1]['copy'] is False)
        prepare_sale();page.evaluate('Promise.all([issue(),issue()])');finished()
        check('Repeated completion cannot duplicate a sale or print',len(auto_prints)==3 and admin.get(BASE+'/api/reports').json()['count']==count_before+3)
        def lost_checkout(route):
            route.fetch();route.abort('failed')
        page.route('**/api/checkout',lost_checkout)
        prepare_sale();page.locator('#issue').click();finished()
        check('Lost checkout response recovers the saved sale and prints once',len(auto_prints)==4 and admin.get(BASE+'/api/reports').json()['count']==count_before+4)
        page.unroute('**/api/checkout')
        page.route('**/api/checkout',lambda route:route.fulfill(status=400,content_type='application/json',body='{"error":"Test validation failure"}'))
        prepare_sale();page.evaluate('issue().catch(()=>{})')
        check('Rejected checkout keeps basket and never prints',len(auto_prints)==4 and page.evaluate('cart.length===1 && !busy && pendingCommand===null'))
        page.unroute('**/api/checkout')
        print_mode['fail']=True
        page.locator('#issue').click();finished()
        check('Printer failure preserves completed sale and clears basket',len(auto_prints)==5 and admin.get(BASE+'/api/reports').json()['count']==count_before+5 and page.evaluate("cart.length===0 && pendingCommand===null && sessionStorage.getItem('leva-pending')===null"))
        check('Printer failure clearly explains the saved sale and recovery',re.match(r'Shitja #\d+ u ruajt, por kuponi nuk u printua\.',page.locator('#toast').inner_text()) and 'Printo kopje' in page.locator('#toast').inner_text() and 'Test printer unavailable' not in page.locator('#toast').inner_text() and page.locator('#print-copy').is_enabled())
        page.screenshot(path=str(OUT/'complete-sale-print-failure.png'),full_page=True)
        page.evaluate("command=>sessionStorage.setItem('leva-pending',JSON.stringify(command))",commands[-1])
        page.reload();finished()
        check('Reload recovery never repeats an attempted original',len(auto_prints)==5 and admin.get(BASE+'/api/reports').json()['count']==count_before+5)
        print_mode['fail']=False
        page.evaluate("command=>sessionStorage.setItem('leva-pending',JSON.stringify(command))",sale)
        page.reload();finished()
        check('Interrupted sale recovery prints an unattempted original once',len(auto_prints)==6 and auto_prints[-1]=={'id':receipt['id'],'copy':False})
        reports=[]
        def report_failure(route):
            receipt_id=int(route.request.url.split('/')[-2]);reports.append(receipt_id)
            print_states[receipt_id]['printState']='OperatorReportedFailure'
            route.fulfill(status=200,content_type='application/json',body='true')
        page.route('**/api/receipts/*/report-print-failure',report_failure)
        page.locator('#report-print-failure').click();page.wait_for_function('!printBusy')
        page.wait_for_function("document.querySelector('.receipt-top').textContent.includes('Nuk u printua')")
        check('Cashier can report missing paper without printing or creating a sale',reports==[receipt['id']] and len(auto_prints)==6 and admin.get(BASE+'/api/reports').json()['count']==count_before+5)
        check('Reported failure stays visible and cannot be submitted twice',page.locator('#report-print-failure').is_disabled() and 'Nuk u printua' in page.locator('.receipt-top').inner_text())
        page.locator('#print-copy').click();page.wait_for_function('!printBusy')
        page.wait_for_function("document.querySelector('.receipt-top').textContent.includes('Printuar') && !document.querySelector('#report-print-failure').disabled")
        check('Printo kopje prints a marked copy and restores success status',len(auto_prints)==7 and auto_prints[-1]=={'id':receipt['id'],'copy':True} and 'Printuar' in page.locator('.receipt-top').inner_text() and page.locator('#report-print-failure').is_enabled())
        page.screenshot(path=str(OUT/'receipt-print-actions.png'),full_page=True)
        page.evaluate("document.querySelectorAll('dialog[open]').forEach(d=>d.close())")
        page.locator('#language').select_option('sr');page.wait_for_function("language==='sr'")
        check('New sales controls also translate to Serbian',page.locator('#recent-title').inner_text()=='Poslednje prodaje')
        check('Complete-sale button translates to Serbian',page.locator('#issue [data-i=pay]').inner_text()=='Naplati')
        page.evaluate('id=>openReceipt(id)',receipt['id'])
        check('Receipt print actions translate to Serbian',page.locator('#print-copy').inner_text()=='\u0160tampaj kopiju' and page.locator('#report-print-failure').inner_text()=='Nije od\u0161tampano')
        page.evaluate("document.querySelectorAll('dialog[open]').forEach(d=>d.close())")
        page.screenshot(path=str(OUT/'cashier-serbian.png'),full_page=True)
        check('Cashier browser has no JavaScript errors',not errors)
        manager_page=context.new_page()
        manager_page.goto(BASE+'/Login');manager_page.locator('#Username').select_option('admin');manager_page.locator('#Pin').fill('628419')
        manager_page.wait_for_url(BASE+'/')
        check('Typed or pasted six-digit PIN also signs in automatically',manager_page.url==BASE+'/')
        manager_page.locator('[data-page=users]').click();manager_page.locator('#user-form [name=name]').fill('UI worker')
        manager_page.locator('#user-form [name=username]').fill('ui-worker');manager_page.locator('#user-form [name=pin]').fill('465782');manager_page.locator('#user-form [name=confirmPin]').fill('465782')
        manager_page.locator('#user-form button').click();manager_page.get_by_text('UI worker',exact=True).wait_for()
        check('Manager can add a cashier through the staff form',login('ui-worker','465782')[1]['role']=='Cashier')
        ui_id=next(x['id'] for x in admin.get(BASE+'/api/operators').json() if x['username']=='ui-worker')
        manager_page.locator('[data-reset-pin="'+str(ui_id)+'"]').click();manager_page.locator('#reset-pin-form [name=pin]').fill('783256');manager_page.locator('#reset-pin-form [name=confirmPin]').fill('783256')
        manager_page.locator('#reset-pin-form button').click();manager_page.wait_for_function("!document.querySelector('#reset-pin-dialog').open")
        check('Manager PIN-reset dialog works',login('ui-worker','783256')[1]['role']=='Cashier')
        manager_page.screenshot(path=str(OUT/'staff-management.png'),full_page=True)
        browser.close()
    post(admin,f'/operators/{worker_id}/pin',{'pin':'682491'})
    check('Manager PIN reset invalidates worker session',cashier.get(BASE+'/api/session',allow_redirects=False).status_code in [401,302])
    cashier,_=login('cashier-check','682491')
    post(cashier,'/pin',{'current':'682491','newPin':'574839'})
    check('Changing own PIN invalidates previous session',cashier.get(BASE+'/api/session',allow_redirects=False).status_code in [401,302])
    cashier,_=login('cashier-check','574839')
    post(admin,f'/operators/{worker_id}/active',{'active':False})
    check('Deactivating a worker revokes their session',cashier.get(BASE+'/api/session',allow_redirects=False).status_code in [401,302])
    stop();start(split=True)
    admin,info=login('admin','628419')
    check('Feature flag enables split payments',info['features']['splitPayments'] is True)
    split['commandId']=str(uuid.uuid4());posted=post(admin,'/checkout',split)
    check('Split payment accepted when enabled',posted['id']>receipt['id'])
finally:
    stop()
    (OUT/'results.json').write_text(json.dumps({'timeUtc':datetime.datetime.now(datetime.timezone.utc).isoformat(),'dataRoot':str(DATA),'physicalPrinting':False,'results':results},indent=2),encoding='utf-8')
