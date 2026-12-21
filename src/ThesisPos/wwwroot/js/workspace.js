'use strict';
// Presentation controllers. Quotes, tenders, checkout and authorization remain in app.js / the server.
let selectedCategory = '',
    modifierLine = null,
    switchUsername = '',
    switchToken = '',
    switching = false;

function openDrawer(id) {
    if (!session) return;
    if (id === 'discount-drawer' && session.role !== 'Manager') return;
    if (id === 'recent-drawer') loadRecentSales().catch((error) => toast(error.message, true));
    if (id === 'payment-drawer') {
        $('#split-unavailable').hidden = !!session.features?.splitPayments;
        renderPayments();
    }
    if (['discount-drawer', 'options-drawer'].includes(id)) {
        $('#' + id)
            .querySelectorAll('input')
            .forEach((input) => (input.disabled = !!(busy || pendingCommand)));
    }
    const dialog = $('#' + id);
    if (!dialog.open) dialog.showModal();
}

function categoryName(code) {
    const category = codes?.categories.find((item) => item.code === code);
    return category ? t(category.name) : code;
}
function renderCatalogTiles() {
    const active = products.filter((product) => product.active).sort((a, b) => a.id - b.id);
    const categories = [...new Set(active.map((product) => product.category))].sort();
    if (!categories.includes(selectedCategory)) selectedCategory = '';
    const filters = $('#category-filters');
    filters.innerHTML = ['', ...categories]
        .map(
            (code) =>
                '<button type="button" data-category="' +
                escapeHtml(code) +
                '" aria-pressed="' +
                (selectedCategory === code) +
                '">' +
                escapeHtml(code ? categoryName(code) : t('allProducts')) +
                '</button>',
        )
        .join('');
    filters.querySelectorAll('button').forEach(
        (button) =>
            (button.onclick = () => {
                selectedCategory = button.dataset.category;
                renderCatalogTiles();
                [...filters.querySelectorAll('button')]
                    .find((item) => item.dataset.category === selectedCategory)
                    ?.focus();
            }),
    );
    const shown = active.filter(
        (product) => !selectedCategory || product.category === selectedCategory,
    );
    $('#catalog-count').textContent = shown.length + ' ' + t('itemsLabel');
    const list = $('#product-list');
    list.replaceChildren();
    if (!shown.length) {
        list.innerHTML =
            '<div class="empty"><span>⌕</span><b>' + escapeHtml(t('noitems')) + '</b></div>';
        return;
    }
    shown.forEach((product) => {
        const tile = document.createElement('button');
        tile.type = 'button';
        tile.className = 'product-card';
        tile.dataset.product = product.id;
        // Stable category color and ID order: adding to a ticket never moves the catalog.
        tile.dataset.tone =
            Math.max(
                0,
                codes.categories.findIndex((category) => category.code === product.category),
            ) % 6;
        tile.innerHTML =
            '<span class="product-icon">' +
            escapeHtml(categoryName(product.category)) +
            '</span><b>' +
            escapeHtml(displayName(product.name)) +
            '</b><small>' +
            escapeHtml(product.barcode) +
            ' · ' +
            escapeHtml(product.unit) +
            '</small><strong>' +
            money(Math.round(product.price * 100)) +
            '</strong>';
        tile.onclick = () => addProduct(product);
        list.append(tile);
    });
}

function openLineEditor(index) {
    if (busy || pendingCommand || !cart[index]) return;
    modifierLine = cart[index];
    $('#modifier-name').textContent = displayName(modifierLine.name);
    $('#modifier-quantity').value = modifierLine.quantity;
    $('#modifier-discount').value = modifierLine.discountPercent;
    $('#modifier-discount').disabled = session.role !== 'Manager';
    openDrawer('modifier-drawer');
}
$('#modifier-form').addEventListener(
    'submit',
    handle(async (event) => {
        event.preventDefault();
        if (busy || pendingCommand || !cart.includes(modifierLine)) return;
        if (!event.target.reportValidity()) return;
        modifierLine.quantity = Number($('#modifier-quantity').value);
        if (session.role === 'Manager')
            modifierLine.discountPercent = Number($('#modifier-discount').value);
        renderCart();
        await updateQuote();
        $('#modifier-drawer').close();
    }),
);

function deliveryStatusKey() {
    if (state?.forceOffline) return 'syncPaused';
    if (['Rejected', 'Ambiguous'].includes(state?.queueHead?.state)) return 'syncNeedsCheck';
    if (state?.queueHead?.state === 'Sending') return 'syncSending';
    if (state?.pending) return 'syncWaiting';
    return state?.offline ? 'syncNeedsCheck' : 'syncReady';
}

function renderSyncStatus(unavailable = false) {
    const badge = $('#sync-badge');
    const disconnected = unavailable || !navigator.onLine;
    const offline = !!state?.offline;
    badge.className =
        'sync-badge' +
        (disconnected ? ' unavailable' : offline || state?.pending ? ' offline' : '');
    badge.textContent = !navigator.onLine
        ? t('syncBrowserOffline')
        : disconnected
          ? t('syncUnavailable')
        : t(deliveryStatusKey()) +
          (state?.pending ? ' · ' + state.pending + ' ' + t('syncPending') : '');
}
window.addEventListener('offline', () => renderSyncStatus(true));
window.addEventListener('online', () => refreshState().catch(() => renderSyncStatus(true)));

$$('[data-drawer]').forEach((button) => (button.onclick = () => openDrawer(button.dataset.drawer)));
$$('dialog').forEach((dialog) => {
    if (!dialog.hasAttribute('aria-label') && !dialog.hasAttribute('aria-labelledby')) {
        const title = dialog.querySelector('h2');
        if (title) {
            title.id ||= dialog.id + '-heading';
            dialog.setAttribute('aria-labelledby', title.id);
        }
    }
    dialog.querySelectorAll('[data-close]').forEach((button) => {
        button.setAttribute('aria-label', t('closeDrawer'));
        button.dataset.iAria = 'closeDrawer';
    });
});

$('#cashier-switch').onclick = handle(async () => {
    if (cart.length || busy || pendingCommand || printBusy) {
        toast(t('finishBeforeSwitch'), true);
        return;
    }
    switchUsername = '';
    switchToken = '';
    switching = false;
    $('#switch-error').hidden = true;
    $('#switch-pin').value = '';
    $('#switch-pin').disabled = true;
    $('#switch-operators').replaceChildren();
    openDrawer('switch-drawer');
    const response = await fetch('/Login', { cache: 'no-store' });
    if (!response.ok) throw Error(t('Network error'));
    const login = new DOMParser().parseFromString(await response.text(), 'text/html');
    switchToken = login.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    const operators = [...login.querySelectorAll('#Username option')].filter(
        (option) => option.value,
    );
    if (!operators.length) {
        $('#switch-operators').textContent = t('noOperators');
        return;
    }
    operators.forEach((option) => {
        const button = document.createElement('button');
        button.type = 'button';
        button.dataset.username = option.value;
        button.setAttribute('aria-pressed', 'false');
        const name = displayName(option.dataset.content || option.textContent);
        button.innerHTML =
            '<span class="avatar" aria-hidden="true">' +
            escapeHtml(name.slice(0, 2).toUpperCase()) +
            '</span><span>' +
            escapeHtml(name) +
            '</span>';
        button.onclick = () => {
            if (switching) return;
            switchUsername = option.value;
            $$('#switch-operators button').forEach((item) =>
                item.setAttribute('aria-pressed', String(item === button)),
            );
            $('#switch-pin').disabled = false;
            $('#switch-pin').value = '';
            $('#switch-pin').focus();
            $('#switch-error').hidden = true;
        };
        $('#switch-operators').append(button);
    });
});

function submitSwitchPin() {
    if (!switching && switchUsername && /^\d{6}$/.test($('#switch-pin').value))
        $('#switch-form').requestSubmit();
}
$('#switch-pin').addEventListener('input', () => {
    $('#switch-pin').value = $('#switch-pin').value.replace(/\D/g, '').slice(0, 6);
    submitSwitchPin();
});
$$('[data-switch-digit]').forEach(
    (button) =>
        (button.onclick = () => {
            if (switching || !switchUsername) return;
            const input = $('#switch-pin');
            input.value = (input.value + button.dataset.switchDigit).slice(0, 6);
            input.focus();
            submitSwitchPin();
        }),
);
$('#switch-clear').onclick = () => {
    if (!switching) {
        $('#switch-pin').value = '';
        $('#switch-pin').focus();
    }
};
$('#switch-backspace').onclick = () => {
    if (!switching) {
        $('#switch-pin').value = $('#switch-pin').value.slice(0, -1);
        $('#switch-pin').focus();
    }
};
$('#switch-form').addEventListener('submit', async (event) => {
    event.preventDefault();
    if (switching || !switchUsername || !switchToken || cart.length || pendingCommand || busy)
        return;
    switching = true;
    const submit = event.target.querySelector('[type=submit]');
    submit.disabled = true;
    $('#switch-error').hidden = true;
    try {
        const response = await fetch('/Login', {
            method: 'POST',
            body: new URLSearchParams({
                Username: switchUsername,
                Pin: $('#switch-pin').value,
                __RequestVerificationToken: switchToken,
            }),
        });
        if (!response.ok) throw Error(t('Network error'));
        if (new URL(response.url).pathname === '/') {
            location.reload();
            return;
        }
        const login = new DOMParser().parseFromString(await response.text(), 'text/html');
        switchToken =
            login.querySelector('input[name="__RequestVerificationToken"]')?.value || switchToken;
        throw Error(login.querySelector('.error')?.textContent || t('pinLoginInvalid'));
    } catch (error) {
        $('#switch-error').textContent = error.message;
        $('#switch-error').hidden = false;
        $('#switch-pin').value = '';
        $('#switch-pin').focus();
    } finally {
        switching = false;
        submit.disabled = false;
    }
});
$('#switch-drawer').addEventListener('close', () => {
    $('#switch-pin').value = '';
});
$('#switch-drawer').addEventListener('cancel', (event) => {
    if (switching) event.preventDefault();
});
$('#change-pin-open').onclick = () => {
    $('#switch-drawer').close();
    $('#password-form').reset();
    $('#pin-dialog').showModal();
};
document.addEventListener('pos-language-changed', () => {
    renderCatalogTiles();
    renderSyncStatus();
});
