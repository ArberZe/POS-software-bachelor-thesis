'use strict';
(() => {
    const fields=[...document.querySelectorAll('[data-pin-field]')];
    const form=document.getElementById('pin-login-form');
    let submitting=false;
    function trySignIn(){
        if(!submitting&&form?.dataset.autoLogin==='true'&&document.getElementById('Pin').value.length===6&&form.checkValidity())form.requestSubmit();
    }
    let active=fields[0];
    fields.forEach(field=>{
        field.addEventListener('focus',()=>{active=field;});
        field.addEventListener('input',()=>{if(submitting)return;field.value=field.value.replace(/[^0-9]/g,'').slice(0,6);trySignIn();});
    });
    document.querySelectorAll('[data-digit]').forEach(button=>button.addEventListener('click',()=>{
        if(submitting)return;
        if(active&&active.value.length<6)active.value+=button.dataset.digit;
        active?.focus();
        trySignIn();
    }));
    document.querySelector('[data-pin-clear]')?.addEventListener('click',()=>{active.value='';active.focus();});
    document.querySelector('[data-pin-backspace]')?.addEventListener('click',()=>{active.value=active.value.slice(0,-1);active.focus();});
    document.getElementById('Username')?.addEventListener('change',trySignIn);
    form?.addEventListener('submit',event=>{
        if(submitting){event.preventDefault();return;}
        submitting=true;
        const button=event.target.querySelector('[type=submit]');button.disabled=true;
    });
    window.addEventListener('pageshow',()=>{submitting=false;if(form)form.querySelector('[type=submit]').disabled=false;});
    document.addEventListener('pos-language-changed',()=>{
        document.querySelectorAll('[data-content]').forEach(option=>{option.textContent=window.PosI18n.content(option.dataset.content)+' ('+option.value+')';});
    });
})();
