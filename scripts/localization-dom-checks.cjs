// DOM unit checks only: no browser automation or real fiscal writes.
// Prerequisite: npm install --prefix .data/ui-checks linkedom@0.18.12 --ignore-scripts
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict');
const {parseHTML}=require('../.data/ui-checks/node_modules/linkedom');
const root=path.resolve(__dirname,'..');
const html=fs.readFileSync(path.join(root,'tmp/ui-localization/app-sq.html'),'utf8');
const product={id:1,name:'Bukë / Hleb',barcode:'1001',price:1,unit:'CP',category:'OT',taxCode:'E',active:true};
const receipt={snapshot:{type:1,environment:'Simulation',grossCents:100,merchant:{legalName:'BIZNES DEMONSTRUES — JO FISKAL'},localTime:'2026-11-30',verificationNo:'ABC',lines:[{lineId:'one',name:'Bukë / Hleb',quantity:1,unit:'CP',taxCode:'E',grossCents:100}]},delivery:{state:'Simulated',printState:'NotAttempted',printAttempts:0,response:'{}'},qr:'',returned:{}};
const data={
    '/session':{id:1,user:'Administratori',role:'Manager',environment:'Simulation',token:'fixture',features:{splitPayments:true}},
    '/state':{merchant:{legalName:'BIZNES DEMONSTRUES — JO FISKAL',tradeName:'Dyqani demonstrues',nui:'1',vatRegistered:true},environment:'Simulation',pending:0,now:1},
    '/products':[product],'/codes':{units:[{code:'CP',name:'Copë'}],categories:[{id:'1',code:'OT',name:'Te Tjera'}]},
    '/receipts':[{id:1,type:1,localDate:'2026-11-30',grossCents:100,state:'Simulated',printState:'NotAttempted'}],
    '/receipts/1':receipt,
    '/receipts/recent':[],
    '/reports':{grossCents:100,taxCents:15,count:1,taxes:[{code:'E',netCents:85,taxCents:15}],tenders:[{method:'Cash',cents:100}],rows:[{id:1,type:1,date:'2026-11-30',operator:'Fixture',gross:100,tax:15,delivery:'Simulated'}]},
    '/operators':[{id:1,name:'Fixture',username:'fixture',role:'Manager',active:true}],
    '/audit':{valid:true,rows:[{id:1,action:'ApplicationStarted',actor:'fixture',time:1,detail:'{}',hash:'123'}]},
    '/orders':{orders:[{id:'one',kind:'Deferred',description:'Fixture order',contractCents:4000}],receipts:[],collections:[]},
    '/quote':{grossCents:100,taxes:[{code:'E',rate:18,taxCents:15}],lines:[{productId:1,discountPercent:0,grossCents:100}]}
};
const {window,document}=parseHTML(html);
const settings=JSON.parse(document.getElementById('ui-text').textContent);
settings.catalog=JSON.parse(fs.readFileSync(path.join(root,'src/ThesisPos/Web/translations.json'),'utf8'));
document.getElementById('ui-text').textContent=JSON.stringify(settings);
// LinkeDOM is a minimal DOM. Supply control behavior used by the application.
document.querySelectorAll('form').forEach(form=>Object.defineProperty(form,'elements',{configurable:true,get(){return Object.fromEntries([...this.querySelectorAll('[name]')].map(input=>[input.name,input]));}}));
document.querySelectorAll('form').forEach(form=>{form.reset=()=>form.querySelectorAll('input,select,textarea').forEach(input=>{input.value='';input.checked=false;});});
const FixtureFormData=class{constructor(form){this.values=[...form.querySelectorAll('[name]')].filter(input=>input.type!=='checkbox'||input.checked).map(input=>[input.name,input.value]);}[Symbol.iterator](){return this.values[Symbol.iterator]();}};
Object.defineProperty(window.HTMLSelectElement.prototype,'value',{configurable:true,get(){return this.querySelector('option[selected]')?.value??this.querySelector('option')?.value??'';},set(value){this.querySelectorAll('option').forEach(option=>option.toggleAttribute('selected',option.value===String(value)));}});
document.querySelectorAll('dialog').forEach(dialog=>{dialog.showModal=()=>{dialog.open=true;};dialog.close=()=>{dialog.open=false;};});
const memory=new Map();let requests=[];
const context=vm.createContext({window,document,CustomEvent:window.CustomEvent,FormData:FixtureFormData,navigator:{onLine:true},console,Intl,Date,URL,URLSearchParams,structuredClone,crypto:require('node:crypto').webcrypto,
    sessionStorage:{getItem:key=>memory.get(key)??null,setItem:(key,value)=>memory.set(key,value),removeItem:key=>memory.delete(key)},
    setTimeout:()=>0,clearTimeout:()=>{},setInterval:()=>0,location:{href:''},confirm:()=>true,
    fetch:async(url,options)=>{const key=url.replace('/api','').split('?')[0];requests.push({key,method:options?.method});assert.ok(key in data,'Unexpected API '+key);return{ok:true,status:200,json:async()=>structuredClone(data[key])};}
});
const run=code=>vm.runInContext(code,context);
const results=[];
function check(name,condition){assert.ok(condition,name);results.push({scenario:name,result:'PASS'});console.log('PASS',name);}
function content(selector){return document.querySelector(selector).textContent;}
function noMixed(selector){const text=content(selector);return !/TVSH \/ PDV|\/ Gotovina|\/ Pravni|\/ Preostalo|\/ Deaktiviraj|\/ Štampaj|\/ Promet|\/ Proveri|\/ Izdaj/.test(text);}
(async()=>{
    run(fs.readFileSync(path.join(root,'src/ThesisPos/wwwroot/js/localization.js'),'utf8'));
    const script=fs.readFileSync(path.join(root,'src/ThesisPos/wwwroot/js/app.js'),'utf8').replace("document.addEventListener('DOMContentLoaded',()=>start().catch(e=>toast(e.message,true)));",'');
    run(script);run(fs.readFileSync(path.join(root,'src/ThesisPos/wwwroot/js/workspace.js'),'utf8'));run('window.boot=start();');await window.boot;
    check('Default application language Albanian',document.documentElement.lang==='sq');
    check('Albanian product cards and catalog show only Albanian names',content('#product-list').includes('Bukë')&&!content('#product-list').includes('Hleb')&&content('#catalog-rows').includes('Bukë')&&!content('#catalog-rows').includes('Hleb'));
    await run("switchPage('settings')");
    check('Albanian settings only',noMixed('#settings-fields')&&content('#settings-fields').includes('Emri ligjor'));
    check('Unchanged translated settings preserve their stored content',run("formObject($('#settings-form')).tradeName")==='Dyqani demonstrues');
    document.querySelector('[name=legalName]').value='Unsaved merchant';
    run('editProduct(products[0])');
    check('Albanian product editor hides bilingual stored name',document.querySelector('#product-form [name=name]').value==='Bukë'&&run("formObject($('#product-form')).name")==='Bukë / Hleb');
    run("cart=[{productId:1,quantity:2.5,discountPercent:4,name:'Bukë / Hleb',price:1}];payments=[{method:'Cash',tendered:10,applied:7},{method:'CreditCard',tendered:1,applied:1}];quote={grossCents:800,taxes:[{code:'E',rate:18,taxCents:122}],lines:[]};renderCart();renderPayments();");
    const before=run('JSON.stringify({cart,payments})');
    document.querySelector('#language').value='sr';document.querySelector('#language').dispatchEvent(new window.Event('change'));
    await new Promise(resolve=>setImmediate(resolve));
    check('Language changes without navigation',context.location.href==='');
    check('Serbian settings only',content('#settings-fields').includes('Pravni naziv')&&!content('#settings-fields').includes('Emri ligjor')&&noMixed('#settings-fields'));
    check('Unsaved settings retained',document.querySelector('[name=legalName]').value==='Unsaved merchant');
    check('Cart and split tenders retained',run('JSON.stringify({cart,payments})')===before);
    check('Serbian product cards, catalog and basket show only Serbian names',['#product-list','#catalog-rows','#basket-lines'].every(selector=>content(selector).includes('Hleb')&&!content(selector).includes('Bukë')));
    check('Serbian demo business and operator names',content('#merchant-name')==='Demonstraciona prodavnica'&&content('#operator-name')==='Administrator');
    check('Translated settings display Serbian but preserve original on save',document.querySelector('[name=tradeName]').value==='Demonstraciona prodavnica'&&run("formObject($('#settings-form')).tradeName")==='Dyqani demonstrues');
    check('Product editor switches language without rewriting stored name',document.querySelector('#product-form [name=name]').value==='Hleb'&&run("formObject($('#product-form')).name")==='Bukë / Hleb');
    document.querySelector('#product-form [name=name]').value='My custom product / 24h';
    check('Official code labels translated; codes stable',document.querySelector('#product-unit option').textContent==='CP · Komad'&&document.querySelector('#product-unit option').value==='CP');
    for(const page of ['receipts','reports','users','orders','maintenance']){
        await run(`switchPage('${page}')`);if(page==='maintenance')await run('loadAudit()');
        check('Serbian '+page+' panel has no bilingual labels',noMixed('#page-'+page));
    }
    check('Order wire kind is not translated',document.querySelector('[data-order]').dataset.kind==='Deferred');
    await run('openReceipt(1)');
    check('Serbian receipt product and demo business names only',content('#receipt-detail').includes('Hleb')&&!content('#receipt-detail').includes('Bukë')&&!content('#receipt-detail').includes('BIZNES DEMONSTRUES'));
    check('Serbian receipt actions only',content('#receipt-detail').includes('Štampaj kopiju')&&content('#receipt-detail').includes('Nije odštampano')&&!content('#receipt-detail').includes('Printo kopje')&&noMixed('#receipt-detail'));
    document.querySelector('#correction-reason').value='Unsaved correction';document.querySelector('.return-qty').value='0.5';
    document.querySelector('#language').value='sq';document.querySelector('#language').dispatchEvent(new window.Event('change'));
    await new Promise(resolve=>setImmediate(resolve));
    check('Albanian receipt actions restored',content('#receipt-detail').includes('Printo kopje')&&content('#receipt-detail').includes('Nuk u printua')&&!content('#receipt-detail').includes('Štampaj kopiju'));
    check('Albanian receipt names restored',content('#receipt-detail').includes('Bukë')&&!content('#receipt-detail').includes('Hleb'));
    check('Custom product edits survive language changes',document.querySelector('#product-form [name=name]').value==='My custom product / 24h'&&run("formObject($('#product-form')).name")==='My custom product / 24h');
    check('Correction draft retained',document.querySelector('#correction-reason').value==='Unsaved correction'&&document.querySelector('.return-qty').value==='0.5');
    check('No checkout/financial POST during switching',requests.every(request=>request.method!=='POST'));
    const allKeys=JSON.parse(document.getElementById('ui-text').textContent).catalog;
    check('Every static localization key exists',[...document.querySelectorAll('[data-i]')].every(element=>element.dataset.i in allKeys));
    fs.writeFileSync(path.join(root,'artifacts/evidence/localization-dom.json'),JSON.stringify({timeUtc:new Date().toISOString(),kind:'DOM unit checks with fixture APIs, not visual browser acceptance',results},null,2));
})().catch(error=>{console.error(error);process.exitCode=1;});
