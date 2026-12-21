'use strict';
// Shared with server-rendered pages, errors and receipt output.
window.PosI18n = (() => {
    const settings = JSON.parse(document.getElementById('ui-text').textContent);
    let language = settings.language;
    const text = key => settings.catalog[key]?.[language] ?? key;
    const content = value => settings.catalog['content:' + value]?.[language] ?? value;
    function apply(root = document) {
        root.querySelectorAll('[data-i]').forEach(element => { element.textContent = text(element.dataset.i); });
        root.querySelectorAll('[data-i-placeholder]').forEach(element => { element.placeholder = text(element.dataset.iPlaceholder); });
        root.querySelectorAll('[data-i-aria]').forEach(element => { element.setAttribute('aria-label', text(element.dataset.iAria)); });
        document.documentElement.lang = language;
    }
    document.getElementById('language')?.addEventListener('change', event => {
        language = settings.showLanguageSelector && event.target.value === 'en' ? 'en' : 'sq';
        document.cookie = 'LevaSef.Language=' + language + '; Path=/; Max-Age=31536000; SameSite=Strict';
        apply();
        document.dispatchEvent(new CustomEvent('pos-language-changed', { detail: language }));
    });
    apply();
    return { text, content, apply, get language() { return language; } };
})();
