'use strict';
const $ = (s) => document.querySelector(s),
    $$ = (s) => [...document.querySelectorAll(s)];
const escapeHtml = (x) =>
    String(x ?? '').replace(
        /[&<>"']/g,
        (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c],
    );
const money = (cents) => '€' + (Number(cents) / 100).toFixed(2);
const uuid = () => crypto.randomUUID();
let recentSales = [],
    printBusy = false;
let session,
    state,
    products = [],
    codes,
    cart = [],
    quote = null,
    quoteVersion = 0,
    receiptPage = 0,
    busy = false,
    pendingCommand = null;
let payments = [{ method: 'Cash', tendered: 0, applied: 0 }],
    language = window.PosI18n.language;
const t = (key) => window.PosI18n.text(key);
const displayName = (value) => window.PosI18n.content(value);
function translate() {
    window.PosI18n.apply();
    renderCart();
    renderPayments();
}
function toast(message, error = false) {
    const e = $('#toast');
    e.textContent = t(message);
    e.classList.toggle('error', error);
    e.hidden = false;
    clearTimeout(toast.timer);
    toast.timer = setTimeout(() => (e.hidden = true), error ? 14000 : 6000);
}
async function api(path, body, download = false) {
    const r = await fetch('/api' + path, {
        method: body === undefined ? 'GET' : 'POST',
        headers:
            body === undefined
                ? {}
                : { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': session.token },
        body: body === undefined ? undefined : JSON.stringify(body),
    }).catch(() => {
        throw Error(t('Network error'));
    });
    if (r.status === 401 || r.redirected) {
        location.href = '/Login';
        throw Error(t('Session expired'));
    }
    if (!r.ok) {
        let j;
        try {
            j = await r.json();
        } catch {
            j = { error: t('HTTP error') + ' ' + r.status };
        }
        const error = Error(j.error || t('HTTP error') + ' ' + r.status);
        error.status = r.status;
        throw error;
    }
    if (download) {
        const blob = await r.blob(),
            url = URL.createObjectURL(blob),
            a = document.createElement('a');
        a.href = url;
        a.download =
            (r.headers.get('Content-Disposition') || '').match(
                /filename\*?=(?:UTF-8'')?"?([^";]+)/i,
            )?.[1] || 'ThesisPOS-download';
        a.click();
        setTimeout(() => URL.revokeObjectURL(url), 60000);
        return;
    }
    return r.json();
}
function handle(fn) {
    return async (e) => {
        try {
            await fn(e);
        } catch (err) {
            toast(err.message, true);
        }
    };
}
function formObject(form) {
    return Object.fromEntries(
        [...new FormData(form)].map(([name, value]) => {
            const input = form.elements[name];
            return [
                name,
                input?.dataset.displayValue === value ? input.dataset.originalValue : value,
            ];
        }),
    );
}
function localizeInput(input, original) {
    input.dataset.originalValue = original;
    input.dataset.displayValue = displayName(original);
    input.value = input.dataset.displayValue;
}
const typeName = (n) => t(n === 1 ? 'saleType' : n === 2 ? 'cancelType' : 'returnType');
async function refreshState() {
    try {
        state = await api('/state');
    } catch (error) {
        renderSyncStatus(true);
        throw error;
    }
    renderSyncStatus();
    renderQueueRecovery();
    $('#merchant-name').textContent = displayName(
        state.merchant?.tradeName || state.merchant?.legalName || 'ThesisPOS',
    );
    $('#operator-name').textContent = displayName(session.user);
    $('#register-name').textContent = state.merchant?.registerIdentifier || '';
    $('#mode-label').textContent = t(state.environment);
    $('#first-run').hidden = !!state.merchant;
    $('#seed').hidden = state.environment !== 'Simulation' || session.role !== 'Manager';
    const bar = $('#status-bar');
    bar.className =
        'status-strip' +
        (state.blockReason || state.deactivated ? ' blocked' : state.offline ? ' offline' : '');
    bar.replaceChildren();
    const mark = document.createElement('span');
    mark.className = 'status-dot';
    bar.append(mark);
    const status = state.blockReason
        ? t(state.blockReason)
        : state.deactivated
          ? t('Register is deactivated.')
          : t(deliveryStatusKey()) +
            ' · ' +
            state.pending +
            ' ' +
            t('pending') +
            (state.deadline
                ? ' · ' + ((state.deadline - state.now) / 3600).toFixed(1) + ' ' + t('hours')
                : '');
    bar.append(
        document.createTextNode(status + ' · ' + t(state.environment) + ' — ' + t('JOFISKAL')),
    );
    $('#toggle-offline').textContent = t(
        state.forceOffline ? 'Rikthe lidhjen' : 'Shëno ndërprerje',
    );
    if (state.forceOffline) $('#offline-sale').checked = true;
    $('#certificate-status').textContent = t(
        state.certificate ? 'Certificate ready' : 'Certifikata TEST në pritje',
    );
    $('#clock-status').textContent = t(state.clockCheck ? 'Clock checked' : 'Në pritje');
    if (state.outageStart) {
        const details = document.createElement('small');
        details.className = 'outage-detail';
        const format = (n) =>
            new Intl.DateTimeFormat(language === 'sq' ? 'sq-AL' : 'en-GB', {
                timeZone: 'Europe/Belgrade',
                dateStyle: 'short',
                timeStyle: 'short',
            }).format(new Date(n * 1000));
        details.textContent =
            t('Start') +
            ': ' +
            format(state.outageStart) +
            ' · ' +
            t('Last success') +
            ': ' +
            (state.lastSuccess ? format(+state.lastSuccess) : '—') +
            ' · ' +
            t('Outage escalation');
        bar.append(details);
    }
}
function renderQueueRecovery() {
    const head = state.queueHead;
    const summary = $('#queue-recovery-summary');
    const review = $('#queue-review');
    const helpText = $('#queue-recovery-help');
    if (!summary || !review || !helpText) return;
    review.hidden = !head;
    if (!head) {
        summary.textContent = t('queueRecoveryClear');
        helpText.textContent = '';
        return;
    }
    const minutes = Math.max(0, Math.floor((state.now - head.issuedUnix) / 60));
    summary.textContent = `#${head.id} · ${t(head.state)} · ${t('queueOldestAge')}: ${minutes} min`;
    let help =
        head.state === 'Ambiguous'
            ? 'queueRecoveryUnknown'
            : head.state === 'Rejected'
              ? 'queueRecoveryRejected'
              : head.state === 'Sending'
                ? 'queueRecoverySending'
                : state.forceOffline
                  ? 'queueRecoveryPaused'
                  : 'queueRecoveryPending';
    helpText.textContent = t(help);
    if (head.state === 'Pending' && !state.forceOffline) {
        const seconds = Math.max(0, head.nextAttemptUnix - state.now);
        summary.textContent += ` · ${t('queueNextRetry')}: ${seconds} s`;
    }
    review.onclick = handle(() => openReceipt(head.id));
}
let productSearchVersion = 0;
async function loadProducts(search = '') {
    const version = ++productSearchVersion,
        result = await api('/products?search=' + encodeURIComponent(search));
    if (version !== productSearchVersion) return;
    products = result;
    renderProducts();
    renderCatalog();
}
function renderProducts() {
    renderCatalogTiles();
}
function addProduct(p) {
    if (busy || pendingCommand) return;
    const index = cart.findIndex((x) => x.productId === p.id && x.discountPercent === 0);
    if (index >= 0) {
        const [line] = cart.splice(index, 1);
        line.quantity = +(line.quantity + 1).toFixed(3);
        cart.unshift(line);
    } else
        cart.unshift({
            productId: p.id,
            quantity: 1,
            discountPercent: 0,
            name: p.name,
            price: p.price,
        });
    renderCart();
    $('#basket-lines').scrollTop = 0;
    updateQuote();
}
function renderCart() {
    const box = $('#basket-lines');
    box.innerHTML = '';
    $('#basket-count').textContent = cart.length;
    if (!cart.length) {
        box.innerHTML =
            '<div class="empty"><span>▦</span><b>' +
            t('empty') +
            '</b><small>' +
            t('emptyhint') +
            '</small></div>';
        return;
    }
    const fragment = document.createDocumentFragment();
    cart.forEach((line, index) => {
        const row = document.createElement('div');
        row.className = 'basket-row';
        row.dataset.productId = line.productId;
        const priced = quote?.lines.find((q) => q.productId === line.productId);
        row.innerHTML =
            '<button type="button" class="basket-name" aria-label="' +
            escapeHtml(t('modifiers') + ' - ' + displayName(line.name)) +
            '">' +
            escapeHtml(displayName(line.name)) +
            (line.discountPercent
                ? '<small>' + line.discountPercent + '% ' + escapeHtml(t('discounts')) + '</small>'
                : '') +
            '</button><span class="basket-unit">' +
            money(Math.round((priced?.unitPrice ?? line.price ?? 0) * 100)) +
            '</span><input class="basket-quantity" aria-label="' +
            escapeHtml(t('qty') + ' — ' + displayName(line.name)) +
            '" type="number" inputmode="decimal" min=".001" step=".001" value="' +
            line.quantity +
            '" ' +
            (busy || pendingCommand ? 'disabled' : '') +
            '><strong class="basket-line-total">' +
            (priced ? money(priced.grossCents) : '—') +
            '</strong><button class="basket-remove" type="button" aria-label="' +
            escapeHtml(t('Remove') + ' — ' + displayName(line.name)) +
            '" ' +
            (busy || pendingCommand ? 'disabled' : '') +
            '>×</button>';
        row.querySelector('.basket-name').onclick = () => openLineEditor(index);
        row.querySelector('.basket-remove').onclick = () => {
            if (busy || pendingCommand) return;
            cart.splice(index, 1);
            renderCart();
            updateQuote();
        };
        row.querySelector('input').onchange = (e) => {
            const quantity = Number(e.target.value);
            if (!Number.isFinite(quantity) || quantity <= 0) {
                e.target.value = line.quantity;
                toast(t('invalidQuantity'), true);
                return;
            }
            line.quantity = quantity;
            updateQuote();
        };
        fragment.append(row);
    });
    box.append(fragment);
}

async function updateQuote() {
    const version = ++quoteVersion;
    if (!cart.length) {
        quote = null;
        $('#sale-total').textContent = money(0);
        $('#tax-summary').innerHTML = '';
        return;
    }
    try {
        const result = await api('/quote', {
            commandId: uuid(),
            lines: cart.map(({ productId, quantity, discountPercent }) => ({
                productId,
                quantity,
                discountPercent,
            })),
            payments: [],
            subtotalDiscountPercent: +$('#subtotal-discount').value,
        });
        if (version !== quoteVersion) return;
        quote = result;
        $('#sale-total').textContent = money(quote.grossCents);
        $('#tax-summary').innerHTML = quote.taxes
            .map(
                (x) =>
                    '<div class="tax-row"><span>' +
                    escapeHtml(x.code) +
                    ' · ' +
                    x.rate +
                    '% ' +
                    escapeHtml(t('VAT')) +
                    '</span><span>' +
                    money(x.taxCents) +
                    '</span></div>',
            )
            .join('');
        if (payments.length === 1) {
            payments[0].applied = quote.grossCents / 100;
            payments[0].tendered = payments[0].applied;
        }
        renderCart();
        renderPayments();
    } catch (e) {
        quote = null;
        toast(e.message, true);
    }
}
const paymentMethods = [
    'Cash',
    'CreditCard',
    'DebitCard',
    'BankTransfer',
    'Voucher',
    'Cheque',
    'SMS',
    'CryptoCurrency',
    'Other',
];
const methodLabels = Object.fromEntries(paymentMethods.map((method) => [method, method]));
function methodOptions(selected) {
    return paymentMethods
        .map(
            (m) =>
                '<option value="' +
                m +
                '" ' +
                (m === selected ? 'selected' : '') +
                '>' +
                escapeHtml(t(methodLabels[m])) +
                '</option>',
        )
        .join('');
}
function renderPayments() {
    const box = $('#payment-lines');
    box.classList.toggle(
        'single-payment',
        !session?.features?.splitPayments && payments.length === 1,
    );
    box.innerHTML = '';
    payments.forEach((p, i) => {
        const el = document.createElement('div');
        el.className = 'payment-line';
        el.innerHTML =
            '<label>' +
            t('payment') +
            '<select>' +
            methodOptions(p.method) +
            '</select></label><label>' +
            t('tendered') +
            '<input type="number" min="0" step=".01" value="' +
            p.tendered.toFixed(2) +
            '"></label><label>' +
            t('applied') +
            '<input type="number" min="0" step=".01" value="' +
            p.applied.toFixed(2) +
            '"></label><button aria-label="' +
            escapeHtml(t('Remove')) +
            '">×</button>';
        el.querySelector('select').onchange = (e) => {
            p.method = e.target.value;
        };
        const inputs = el.querySelectorAll('input');
        inputs[0].onchange = (e) => {
            p.tendered = +e.target.value;
            changeTotal();
        };
        inputs[1].onchange = (e) => {
            p.applied = +e.target.value;
            changeTotal();
        };
        el.querySelector('button').onclick = () => {
            if (payments.length > 1) {
                payments.splice(i, 1);
                renderPayments();
            }
        };
        if (pendingCommand)
            el.querySelectorAll('input,select,button').forEach((e) => (e.disabled = true));
        box.append(el);
    });
    changeTotal();
}
function changeTotal() {
    $('#change-total').textContent =
        t('change') +
        ': ' +
        money(
            Math.round(
                payments.reduce(
                    (sum, p) => sum + (p.method === 'Cash' ? p.tendered - p.applied : 0),
                    0,
                ) * 100,
            ),
        );
}
function clearSale() {
    cart = [];
    quote = null;
    payments = [{ method: 'Cash', tendered: 0, applied: 0 }];
    pendingCommand = null;
    sessionStorage.removeItem('leva-pending');
    $('#subtotal-discount').value = 0;
    $('#paper-serial').value = '';
    $('#paper-time').value = '';
    $('#offline-sale').checked = !!state?.forceOffline;
    renderCart();
    renderPayments();
    updateQuote();
}
async function issue() {
    if (busy || printBusy) return;
    if (!pendingCommand) {
        if (!quote || !cart.length) throw Error(t('empty'));
        const paper = $('#paper-serial').value.trim();
        pendingCommand = {
            commandId: uuid(),
            lines: cart.map(({ productId, quantity, discountPercent }) => ({
                productId,
                quantity,
                discountPercent,
            })),
            payments: structuredClone(payments),
            subtotalDiscountPercent: +$('#subtotal-discount').value,
            offline: $('#offline-sale').checked,
            paperSerial: paper || null,
            paperIssuedUnix:
                paper && $('#paper-time').value
                    ? Math.floor(new Date($('#paper-time').value).getTime() / 1000)
                    : null,
        };
    }
    busy = true;
    $('#issue').disabled = true;
    sessionStorage.setItem('leva-pending', JSON.stringify(pendingCommand));
    try {
        let result;
        try {
            result = await api('/checkout', pendingCommand);
        } catch (error) {
            // A lost checkout response may still represent a committed sale.
            const known = await api('/commands/' + pendingCommand.commandId).catch(() => null);
            if (known?.found) result = known;
            else {
                if (error.status === 400) {
                    pendingCommand = null;
                    sessionStorage.removeItem('leva-pending');
                }
                renderCart();
                renderPayments();
                throw error;
            }
        }
        await finishSale(result.id);
    } finally {
        busy = false;
        $('#issue').disabled = false;
    }
}
async function finishSale(id) {
    // Keep recovery information until the original-print attempt finishes.
    const saved = sessionStorage.getItem('leva-pending');
    clearSale();
    if (saved) sessionStorage.setItem('leva-pending', saved);
    let printError = null;
    printBusy = true;
    $$('[data-print-receipt],#reprint-last,#print-copy,#report-print-failure').forEach(
        (button) => (button.disabled = true),
    );
    try {
        const receipt = await api('/receipts/' + id);
        // Never automatically send a copy after a retry or an uncertain print.
        if (receipt.delivery.printAttempts === 0) {
            const result = await api('/receipts/' + id + '/print', { copy: false });
            toast(result.message);
        }
    } catch (error) {
        printError = error;
    } finally {
        printBusy = false;
        sessionStorage.removeItem('leva-pending');
    }
    const updates = await Promise.allSettled([refreshState(), loadRecentSales()]);
    if (printError) toast(t('salePrintFailed').replace('{id}', id), true);
    else if (updates.some((result) => result.status === 'rejected'))
        toast(t('saleSavedRefreshFailed') + ' #' + id, true);
    $('#product-search').focus();
}
async function switchPage(page) {
    const access = $('#page-' + page)?.dataset.access;
    if (access && !access.split(',').includes(session.role)) {
        toast(t('managerOnlyAction'), true);
        return;
    }
    if (page === 'sale') await loadRecentSales();
    $$('.page').forEach((e) => (e.hidden = e.id !== 'page-' + page));
    $$('#navigation button').forEach((e) =>
        e.classList.toggle('selected', e.dataset.page === page),
    );
    if (page === 'receipts') await loadReceipts();
    if (page === 'catalog') await loadProducts();
    if (page === 'settings') renderSettings();
    if (page === 'users') await loadUsers();
    if (page === 'reports') await report();
    if (page === 'orders') await loadOrders();
}
async function loadRecentSales() {
    if (!session || session.role === 'Maintenance') return;
    recentSales = await api('/receipts/recent');
    const list = $('#recent-sales-list');
    list.innerHTML = '';
    for (const receipt of recentSales) {
        const row = document.createElement('div');
        row.className = 'recent-sale';
        const canPrint = !['Rejected', 'Sending'].includes(receipt.state);
        const when = new Intl.DateTimeFormat(language === 'sq' ? 'sq-AL' : 'en-GB', {
            timeZone: 'Europe/Belgrade',
            dateStyle: 'short',
            timeStyle: 'short',
        }).format(new Date(receipt.issuedUnix * 1000));
        row.innerHTML =
            '<button type="button" class="recent-open"><b>#' +
            receipt.id +
            '</b><small>' +
            escapeHtml(when) +
            '</small></button><strong>' +
            money(receipt.grossCents) +
            '</strong><small>' +
            escapeHtml(t(receipt.printState)) +
            '</small><button type="button" data-print-receipt="' +
            receipt.id +
            '" ' +
            (!canPrint || printBusy ? 'disabled' : '') +
            '>' +
            escapeHtml(t(receipt.printAttempts > 0 ? 'reprintCopy' : 'printReceipt')) +
            '</button>';
        row.querySelector('.recent-open').onclick = handle(() => openReceipt(receipt.id));
        row.querySelector('[data-print-receipt]').onclick = handle(() =>
            printReceipt(receipt.id, receipt.printAttempts > 0),
        );
        list.append(row);
    }
    if (!recentSales.length)
        list.innerHTML = '<p class="muted">' + escapeHtml(t('noRecentSales')) + '</p>';
    const latest = recentSales[0],
        button = $('#reprint-last');
    button.disabled = printBusy || !latest || ['Rejected', 'Sending'].includes(latest.state);
    button.querySelector('span').textContent = t(
        latest?.printAttempts > 0 ? 'reprintLast' : 'printLast',
    );
}
async function printReceipt(id, copy) {
    if (busy || printBusy || !['Manager', 'Cashier'].includes(session.role)) return;
    printBusy = true;
    $('#issue').disabled = true;
    $$('[data-print-receipt],#reprint-last,#print-copy,#report-print-failure').forEach(
        (button) => (button.disabled = true),
    );
    try {
        const result = await api('/receipts/' + id + '/print', { copy });
        toast(result.message);
    } finally {
        printBusy = false;
        $('#issue').disabled = busy;
        await loadRecentSales();
        if ($('#receipt-dialog').open && openReceiptId === id) await openReceipt(id);
    }
}
async function reportPrintFailure(id) {
    if (busy || printBusy) return;
    printBusy = true;
    $('#issue').disabled = true;
    $$('[data-print-receipt],#reprint-last,#print-copy,#report-print-failure').forEach(
        (button) => (button.disabled = true),
    );
    try {
        await api('/receipts/' + id + '/report-print-failure', {});
        toast(t('printFailureRecorded'));
    } finally {
        printBusy = false;
        $('#issue').disabled = busy;
        await loadRecentSales();
        if ($('#receipt-dialog').open && openReceiptId === id) await openReceipt(id);
    }
}
async function printLatest() {
    const latest = recentSales[0];
    if (!latest || printBusy || ['Rejected', 'Sending'].includes(latest.state)) return;
    await printReceipt(latest.id, latest.printAttempts > 0);
}

async function loadReceipts() {
    const rows = await api('/receipts?page=' + receiptPage);
    $('#receipt-page').textContent = receiptPage + 1;
    $('#previous-receipts').disabled = receiptPage === 0;
    $('#receipt-rows').innerHTML = rows
        .map(
            (r) =>
                '<tr><td><b>#' +
                r.id +
                '</b><small>' +
                r.localDate +
                '</small></td><td>' +
                r.verificationNo +
                '</td><td>' +
                typeName(r.type) +
                '</td><td>' +
                money(r.grossCents) +
                '</td><td><span class="badge">' +
                escapeHtml(t(r.state)) +
                '</span><small>' +
                escapeHtml(r.transactionNo) +
                '</small></td><td>' +
                escapeHtml(t(r.printState)) +
                '</td><td><button data-receipt="' +
                r.id +
                '">' +
                t('open') +
                '</button></td></tr>',
        )
        .join('');
    $$('[data-receipt]').forEach(
        (b) => (b.onclick = handle(() => openReceipt(+b.dataset.receipt))),
    );
}
let openReceiptId = null;
async function openReceipt(id) {
    openReceiptId = id;
    const r = await api('/receipts/' + id),
        s = r.snapshot,
        d = r.delivery;
    $('#receipt-title').textContent = typeName(s.type) + ' #' + id;
    const target = $('#receipt-detail');
    target.innerHTML =
        '<div class="receipt-top"><div><span class="badge">' +
        escapeHtml(t(s.environment)) +
        ' · ' +
        escapeHtml(t(d.state)) +
        '</span><h2>' +
        money(s.grossCents) +
        '</h2><p>' +
        escapeHtml(displayName(s.merchant.legalName)) +
        '<br>' +
        escapeHtml(s.localTime) +
        '<br>NUIKF <b>' +
        s.verificationNo +
        '</b><br>' +
        escapeHtml(t('TransactionNo')) +
        ': ' +
        escapeHtml(d.transactionNo || '—') +
        '<br>' +
        escapeHtml(t(d.printState)) +
        '</p></div><img alt="QR" src="data:image/png;base64,' +
        r.qr +
        '"></div><div class="table-wrap"><table><tbody>' +
        s.lines
            .map(
                (l) =>
                    '<tr><td>' +
                    escapeHtml(displayName(l.name)) +
                    '</td><td>' +
                    l.quantity +
                    ' ' +
                    escapeHtml(l.unit) +
                    '</td><td>' +
                    l.taxCode +
                    '</td><td>' +
                    money(l.grossCents) +
                    '</td></tr>',
            )
            .join('') +
        '</tbody></table></div><details data-role="Manager,Maintenance"><summary>' +
        escapeHtml(t('Technical response')) +
        '</summary><pre>' +
        escapeHtml(d.response) +
        ('</pre></details><div class="receipt-actions"><button id="print-copy" class="primary">' +
            escapeHtml(t('printCopy')) +
            '</button><a target="_blank" href="/api/receipts/') +
        id +
        ('/preview">' +
            escapeHtml(t('Pamja')) +
            '</a><button id="report-print-failure">' +
            escapeHtml(t('reportPrintFailure')) +
            '</button></div><details><summary>' +
            escapeHtml(t('Kupon elektronik')) +
            '</summary><label class="check"><input id="buyer-consent" type="checkbox">' +
            escapeHtml(t('Blerësi pranon (vetëm pa kesh)')) +
            '</label><button id="electronic-original">' +
            escapeHtml(t('HTML origjinal ↓')) +
            '</button><button id="electronic-copy">' +
            escapeHtml(t('HTML kopje ↓')) +
            '</button><p class="muted">' +
            escapeHtml(
                t(
                    'Dorëzojeni skedarin klientit përmes kanalit të pranuar; shkarkimi nuk dëshmon pranimin.',
                ),
            ) +
            '</p></details><button id="export-evidence">' +
            escapeHtml(t('Provat teknike')) +
            '</button>');
    if (session.role === 'Manager' && s.type === 1) {
        target.insertAdjacentHTML(
            'beforeend',
            '<details><summary>' +
                t('cancel') +
                ' / ' +
                t('returns') +
                '</summary><label>' +
                t('reason') +
                '<input id="correction-reason" maxlength="500"></label><label>' +
                t('refund') +
                '<select id="refund-method">' +
                methodOptions('Cash') +
                '</select></label>' +
                s.lines
                    .map(
                        (l) =>
                            '<label>' +
                            escapeHtml(displayName(l.name)) +
                            ' · ' +
                            t('qty') +
                            ' ≤ ' +
                            (l.quantity - (r.returned[l.lineId] || 0)) +
                            '<input class="return-qty" data-line="' +
                            l.lineId +
                            '" type="number" min="0" max="' +
                            (l.quantity - (r.returned[l.lineId] || 0)) +
                            '" step=".001" value="0"></label>',
                    )
                    .join('') +
                '<label class="check"><input id="correction-restock" type="checkbox">' +
                escapeHtml(t('Return these goods to stock (only if physically received and checked).')) +
                '</label><div class="button-row"><button id="cancel-receipt" class="danger">' +
                t('cancel') +
                '</button><button id="return-receipt">' +
                t('returns') +
                '</button></div></details>',
        );
        const commandId = uuid();
        const correct = async (type) => {
            const quantities = Object.fromEntries(
                $$('.return-qty').map((e) => [e.dataset.line, +e.value]),
            );
            const result = await api('/corrections', {
                commandId,
                originalId: id,
                type,
                reason: $('#correction-reason').value,
                quantities,
                refundMethod: $('#refund-method').value,
                restock: $('#correction-restock').checked,
                offline: state.forceOffline,
            });
            await openReceipt(result.id);
            await refreshState();
        };
        $('#cancel-receipt').onclick = handle(() => correct(2));
        $('#return-receipt').onclick = handle(() => correct(3));
    }
    const mockDelivery = state.environment === 'Simulation' && d.response.includes('MOCK ATK:');
    const blockedMock = mockDelivery && ['Rejected', 'Ambiguous'].includes(d.state);
    if (blockedMock && ['Manager', 'Maintenance'].includes(session.role)) {
        target.insertAdjacentHTML(
            'beforeend',
            '<p>' +
                escapeHtml(t('queueMockRecovery')) +
                '</p>' +
                (session.role === 'Manager'
                    ? '<a href="/Demo">' + escapeHtml(t('demoControls')) + '</a>'
                    : ''),
        );
    }
    if (
        ['Manager', 'Maintenance'].includes(session.role) &&
        ['Pending', 'Rejected', 'Ambiguous'].includes(d.state) &&
        !mockDelivery
    ) {
        target.insertAdjacentHTML(
            'beforeend',
            '<details><summary>' +
                escapeHtml(t('Rakordimi ATK')) +
                '</summary><p>' +
                escapeHtml(t('queueOfficialRecovery')) +
                '</p><label>' +
                escapeHtml(t('Prova zyrtare për riprovim')) +
                '<textarea id="resolve-evidence" minlength="10" maxlength="2000"></textarea></label><button id="resolve">' +
                escapeHtml(t('Ripërdor të njëjtin payload')) +
                '</button><p>' +
                escapeHtml(t('Asnjë status Accepted nuk vendoset manualisht.')) +
                '</p></details>',
        );
        $('#resolve').onclick = handle(async () => {
            await api('/queue/resolve', {
                id,
                decision: 'RetrySamePayload',
                evidence: $('#resolve-evidence').value,
            });
            toast(t('saved'));
            await openReceipt(id);
            await refreshState();
        });
    }
    target
        .querySelectorAll('[data-role]')
        .forEach((e) => (e.hidden = !e.dataset.role.split(',').includes(session.role)));
    $('#export-evidence').hidden = session.role === 'Cashier';
    target
        .querySelectorAll('.receipt-actions button,#electronic-original,#electronic-copy')
        .forEach((e) => (e.hidden = session.role === 'Maintenance'));
    $('#report-print-failure').disabled =
        printBusy ||
        !['AssumedPrinted', 'SpooledUnconfirmed', 'OperatorConfirmed', 'Uncertain'].includes(
            d.printState,
        );
    $('#print-copy').disabled = d.printAttempts === 0 || printBusy;
    $('#print-copy').onclick = handle(() => printReceipt(id, true));
    $('#report-print-failure').onclick = handle(() => reportPrintFailure(id));
    $('#export-evidence').onclick = handle(() => api('/receipts/' + id + '/evidence', {}, true));
    $('#electronic-original').onclick = handle(async () => {
        await api(
            '/receipts/' + id + '/electronic',
            { copy: false, consent: $('#buyer-consent').checked },
            true,
        );
        await openReceipt(id);
    });
    $('#electronic-copy').onclick = handle(async () => {
        await api(
            '/receipts/' + id + '/electronic',
            { copy: true, consent: $('#buyer-consent').checked },
            true,
        );
        await openReceipt(id);
    });
    if (!$('#receipt-dialog').open) $('#receipt-dialog').showModal();
}
function renderCatalog() {
    $('#catalog-rows').innerHTML = products
        .map(
            (p) =>
                '<tr><td>' +
                escapeHtml(p.barcode) +
                '</td><td>' +
                escapeHtml(displayName(p.name)) +
                (p.active ? '' : ' <span class="badge">' + escapeHtml(t('Joaktiv')) + '</span>') +
                '</td><td>' +
                p.price.toFixed(4) +
                '</td><td>' +
                escapeHtml(p.unit) +
                '</td><td>' +
                p.taxCode +
                '</td><td><button data-edit="' +
                p.id +
                '">' +
                t('edit') +
                '</button></td></tr>',
        )
        .join('');
    $$('[data-edit]').forEach(
        (b) => (b.onclick = () => editProduct(products.find((p) => p.id === +b.dataset.edit))),
    );
}
function editProduct(p) {
    const form = $('#product-form');
    form.reset();
    form.elements.id.value = 0;
    if (p)
        for (const [k, v] of Object.entries(p)) {
            if (form.elements[k]) {
                if (k === 'active') form.elements[k].checked = v;
                else form.elements[k].value = v;
            }
        }
    if (p) localizeInput(form.elements.name, p.name);
    else {
        delete form.elements.name.dataset.originalValue;
        delete form.elements.name.dataset.displayValue;
    }
    $('#product-dialog').showModal();
}
const settingsLabels = {
    legalName: 'Emri ligjor',
    tradeName: 'Emri tregtar',
    nui: 'NUI',
    vatRegistered: 'Regjistruar për TVSH',
    vatNumber: 'Numri TVSH',
    address: 'Adresa ligjore',
    branchAddress: 'Adresa e njësisë',
    branchId: 'Numri i njësisë',
    posId: 'POS ID',
    applicationId: 'Application ID (ATK)',
    developerName: 'Zhvilluesi',
    developerNui: 'NUI i zhvilluesit',
    maintainerName: 'Mirëmbajtësi',
    maintainerId: 'ID i mirëmbajtësit',
    supportContact: 'Kontakti',
    printerName: 'Windows printer name (ESC/POS 80 mm)',
    signatureFormat: 'Formati i nënshkrimit',
};
function renderSettings() {
    const m = state.merchant || {};
    $('#settings-fields').innerHTML = Object.entries(settingsLabels)
        .map(([k, label]) =>
            k === 'vatRegistered'
                ? '<label class="check"><input type="checkbox" name="' +
                  k +
                  '" ' +
                  (m[k] ? 'checked' : '') +
                  '>' +
                  escapeHtml(t(label)) +
                  '</label>'
                : '<label>' +
                  escapeHtml(t(label)) +
                  (k === 'signatureFormat'
                      ? '<select name="signatureFormat"><option ' +
                        (m[k] === 'P1363' ? 'selected' : '') +
                        '>P1363</option><option ' +
                        (m[k] === 'DER' ? 'selected' : '') +
                        '>DER</option></select>'
                      : '<input name="' +
                        k +
                        '" value="' +
                        escapeHtml(m[k] || '') +
                        '" ' +
                        ([
                            'legalName',
                            'nui',
                            'address',
                            'branchAddress',
                            'branchId',
                            'posId',
                            'applicationId',
                        ].includes(k)
                            ? 'required'
                            : '') +
                        '>') +
                  '</label>',
        )
        .join('');
    $('#settings-fields')
        .querySelectorAll('input:not([type=checkbox])')
        .forEach((input) => localizeInput(input, m[input.name] || ''));
    $('#settings-form')
        .querySelectorAll('input,select,button')
        .forEach((control) => (control.disabled = session.role !== 'Manager'));
}
function filters() {
    return {
        from: $('#report-from').value || null,
        to: $('#report-to').value || null,
        operatorId: $('#report-operator').value ? +$('#report-operator').value : null,
    };
}
async function report() {
    const f = filters(),
        p = new URLSearchParams(Object.entries(f).filter(([, v]) => v !== null));
    const r = await api('/reports?' + p);
    $('#report-summary').innerHTML = [
        ['Qarkullimi', money(r.grossCents)],
        ['TVSH', money(r.taxCents)],
        ['Kuponët', r.count],
    ]
        .map(
            ([a, b]) =>
                '<div class="stat"><span>' + escapeHtml(t(a)) + '</span><b>' + b + '</b></div>',
        )
        .join('');
    $('#report-tax').innerHTML = r.taxes
        .map(
            (x) =>
                '<div class="tax-row"><span>' +
                x.code +
                ' · ' +
                escapeHtml(t('Baza')) +
                ' ' +
                money(x.netCents) +
                '</span><b>' +
                money(x.taxCents) +
                '</b></div>',
        )
        .join('');
    $('#report-tender').innerHTML = r.tenders
        .map(
            (x) =>
                '<div class="tax-row"><span>' +
                escapeHtml(t(methodLabels[x.method] || x.method)) +
                '</span><b>' +
                money(x.cents) +
                '</b></div>',
        )
        .join('');
    if (!r.taxes.length) $('#report-tax').textContent = t('noReportData');
    if (!r.tenders.length) $('#report-tender').textContent = t('noReportData');
    $('#report-rows').innerHTML = r.rows
        .map(
            (x) =>
                '<tr><td>' +
                x.id +
                '</td><td>' +
                escapeHtml(x.date) +
                '</td><td>' +
                escapeHtml(displayName(x.operator)) +
                '</td><td>' +
                typeName(x.type) +
                '</td><td>' +
                money(x.gross) +
                '</td><td>' +
                money(x.tax) +
                '</td><td>' +
                escapeHtml(t(x.delivery)) +
                '</td></tr>',
        )
        .join('');
}
async function loadUsers() {
    if (session.role !== 'Manager') return;
    const users = await api('/operators');
    $('#user-list').innerHTML = users
        .map(
            (user) =>
                '<div class="staff-row"><div><b>' +
                escapeHtml(displayName(user.name)) +
                '</b><small>' +
                escapeHtml(user.username) +
                ' · ' +
                escapeHtml(t(user.role)) +
                ' · ' +
                escapeHtml(t(user.active ? 'staffActive' : 'staffInactive')) +
                '</small></div><div class="button-row"><button type="button" data-reset-pin="' +
                user.id +
                '">' +
                t('resetPin') +
                '</button><button type="button" data-user="' +
                user.id +
                '" data-active="' +
                user.active +
                '">' +
                t(user.active ? 'Çaktivizo' : 'Aktivizo') +
                '</button></div></div>',
        )
        .join('');
    $$('[data-user]').forEach(
        (button) =>
            (button.onclick = handle(async () => {
                await api('/operators/' + button.dataset.user + '/active', {
                    active: button.dataset.active !== 'true',
                });
                await loadUsers();
            })),
    );
    $$('[data-reset-pin]').forEach(
        (button) =>
            (button.onclick = () => {
                const user = users.find((x) => x.id === +button.dataset.resetPin),
                    form = $('#reset-pin-form');
                form.reset();
                form.elements.id.value = user.id;
                $('#reset-pin-worker').textContent = displayName(user.name);
                $('#reset-pin-dialog').showModal();
            }),
    );
}

async function loadAudit() {
    const data = await api('/audit');
    $('#audit-status').textContent = t(
        data.valid ? '✓ Integriteti u verifikua' : 'INTEGRITY FAILED',
    );
    $('#audit-list').innerHTML = data.rows
        .map(
            (x) =>
                '<div class="audit-row"><b>' +
                escapeHtml(t(x.action)) +
                '</b> · ' +
                escapeHtml(x.actor) +
                ' · ' +
                new Date(x.time * 1000).toLocaleString() +
                '<details><summary>' +
                escapeHtml(t('Technical details')) +
                '</summary><pre>' +
                escapeHtml(x.detail) +
                '</pre></details><code>' +
                x.hash +
                '</code></div>',
        )
        .join('');
}
async function loadOrders() {
    const data = await api('/orders');
    $('#orders-list').innerHTML = data.orders
        .map((o) => {
            const issued = data.receipts
                    .filter((r) => r.orderId === o.id)
                    .reduce((s, r) => s + r.grossCents * (r.type === 1 ? 1 : -1), 0),
                paid = data.collections
                    .filter((c) => c.orderId === o.id)
                    .reduce((s, c) => s + c.amountCents, 0),
                remaining =
                    o.kind === 'Advance' ? o.contractCents - issued : o.contractCents - paid;
            return (
                '<div class="panel"><h2>' +
                escapeHtml(o.description) +
                '</h2><p>' +
                escapeHtml(t(o.kind)) +
                ' · ' +
                money(o.contractCents) +
                ' · ' +
                escapeHtml(t('Remaining')) +
                ' ' +
                money(remaining) +
                '</p><form data-order="' +
                o.id +
                '" data-kind="' +
                o.kind +
                '" data-issued="' +
                issued +
                '"><label>EUR<input name="amount" type="number" min=".01" step=".01" value="' +
                (remaining / 100).toFixed(2) +
                ('"></label><label>' + escapeHtml(t('Pagesa')) + '<select name="method">') +
                methodOptions('Cash') +
                '</select></label><button>' +
                t(
                    o.kind === 'Deferred' && issued === 0
                        ? 'Lësho në furnizim'
                        : o.kind === 'Deferred'
                          ? 'Regjistro pagesën'
                          : 'Lësho paradhënien',
                ) +
                '</button></form></div>'
            );
        })
        .join('');
    $$('[data-order]').forEach((form) => {
        let command = uuid();
        form.onsubmit = handle(async (e) => {
            e.preventDefault();
            const amount = +form.elements.amount.value,
                method = form.elements.method.value;
            if (form.dataset.kind === 'Deferred' && +form.dataset.issued > 0)
                await api('/orders/collect', {
                    commandId: command,
                    orderId: form.dataset.order,
                    amount,
                    method,
                });
            else {
                const r = await api('/checkout', {
                    commandId: command,
                    lines: [],
                    payments: [
                        {
                            method: form.dataset.kind === 'Deferred' ? 'Deferred' : method,
                            tendered: amount,
                            applied: amount,
                        },
                    ],
                    orderId: form.dataset.order,
                    orderAmount: amount,
                    offline: state.forceOffline,
                });
                await openReceipt(r.id);
            }
            command = uuid();
            await loadOrders();
        });
    });
}
function bindForm(id, fn) {
    $(id).addEventListener(
        'submit',
        handle(async (e) => {
            e.preventDefault();
            const b = e.target.querySelector('button[type=submit],button:not([type])');
            if (b) b.disabled = true;
            try {
                await fn(e.target, formObject(e.target));
            } finally {
                if (b) b.disabled = false;
            }
        }),
    );
}
async function start() {
    session = await api('/session');
    $('#add-payment').hidden = !session.features?.splitPayments;
    $('#operator-name').textContent = displayName(session.user);
    $$('[data-role]').forEach(
        (e) => (e.hidden = !e.dataset.role.split(',').includes(session.role)),
    );
    if (session.role === 'Maintenance') $('[data-page=sale]').hidden = true;
    codes = await api('/codes');
    $('#product-unit').innerHTML = codes.units
        .map(
            (c) =>
                '<option value="' +
                escapeHtml(c.code) +
                '">' +
                escapeHtml(c.code + ' · ' + t(c.name)) +
                '</option>',
        )
        .join('');
    $('#product-category').innerHTML = codes.categories
        .map(
            (c) =>
                '<option value="' +
                escapeHtml(c.code) +
                '">' +
                escapeHtml(c.code + ' · ' + t(c.name) + ' (#' + c.id + ')') +
                '</option>',
        )
        .join('');
    await refreshState();
    await loadProducts();
    translate();
    if (session.role !== 'Maintenance') await loadRecentSales();
    const saved = sessionStorage.getItem('leva-pending');
    if (saved) {
        try {
            pendingCommand = JSON.parse(saved);
            if (!pendingCommand.commandId) throw Error(t('Invalid pending request'));
            const known = await api('/commands/' + pendingCommand.commandId);
            if (known.found) {
                busy = true;
                $('#issue').disabled = true;
                try {
                    await finishSale(known.id);
                } finally {
                    busy = false;
                    $('#issue').disabled = false;
                }
            } else {
                cart = pendingCommand.lines.map((l) => ({
                    ...l,
                    name:
                        products.find((p) => p.id === l.productId)?.name ||
                        t('Artikull #') + l.productId,
                    price: products.find((p) => p.id === l.productId)?.price,
                }));
                payments = structuredClone(pendingCommand.payments);
                $('#subtotal-discount').value = pendingCommand.subtotalDiscountPercent || 0;
                renderCart();
                renderPayments();
                $('#issue').disabled = false;
                toast(t('Kërkesë e ndërprerë: F8 riprovon të njëjtën kërkesë.'), true);
            }
        } catch (e) {
            toast(e.message, true);
        }
    }
    if (session.role === 'Maintenance') await switchPage('maintenance');
}

function renderCodeOptions() {
    $('#product-unit').innerHTML = codes.units
        .map(
            (c) =>
                '<option value="' +
                escapeHtml(c.code) +
                '">' +
                escapeHtml(c.code + ' · ' + t(c.name)) +
                '</option>',
        )
        .join('');
    $('#product-category').innerHTML = codes.categories
        .map(
            (c) =>
                '<option value="' +
                escapeHtml(c.code) +
                '">' +
                escapeHtml(c.code + ' · ' + t(c.name) + ' (#' + c.id + ')') +
                '</option>',
        )
        .join('');
}
function rememberInputs(root) {
    return [...root.querySelectorAll('input,select,textarea,details')].map((element) => ({
        id: element.id,
        name: element.name,
        line: element.dataset.line,
        value: element.value,
        checked: element.checked,
        open: element.open,
        tag: element.tagName,
        originalValue: element.dataset.originalValue,
        displayValue: element.dataset.displayValue,
    }));
}
function restoreInputs(root, saved) {
    const elements = [...root.querySelectorAll('input,select,textarea,details')];
    saved.forEach((value, index) => {
        const element = value.id
            ? elements.find((e) => e.id === value.id)
            : value.line
              ? elements.find((e) => e.dataset.line === value.line)
              : elements[index];
        if (!element || element.id === 'language' || element.tagName !== value.tag) return;
        if (value.tag === 'DETAILS') element.open = value.open;
        else {
            if (value.originalValue !== undefined) {
                localizeInput(element, value.originalValue);
                if (value.value !== value.displayValue) element.value = value.value;
            } else element.value = value.value;
            element.checked = value.checked;
        }
    });
}
async function refreshLanguage() {
    language = window.PosI18n.language;
    if (!session || !state) return;
    const saved = rememberInputs(document),
        receiptOpen = $('#receipt-dialog').open;
    // No draft is persisted and no checkout is issued when the language changes.
    renderCart();
    renderPayments();
    renderProducts();
    renderCatalog();
    renderCodeOptions();
    if (!$('#page-settings').hidden) renderSettings();
    $('#toast').hidden = true;
    try {
        await refreshState();
        if (!$('#page-receipts').hidden) await loadReceipts();
        if (!$('#page-reports').hidden) await report();
        if (!$('#page-users').hidden && session.role === 'Manager') await loadUsers();
        if (!$('#page-orders').hidden) await loadOrders();
        if (!$('#page-maintenance').hidden && $('#audit-list').childElementCount) await loadAudit();
        if (receiptOpen && openReceiptId) await openReceipt(openReceiptId);
        if (session.role !== 'Maintenance') await loadRecentSales();
    } finally {
        restoreInputs(document, saved);
        if (quote)
            $('#tax-summary').innerHTML = quote.taxes
                .map(
                    (x) =>
                        '<div class="tax-row"><span>' +
                        escapeHtml(x.code) +
                        ' · ' +
                        x.rate +
                        '% ' +
                        escapeHtml(t('VAT')) +
                        '</span><span>' +
                        money(x.taxCents) +
                        '</span></div>',
                )
                .join('');
    }
}

$('#change-pin-open').onclick = () => {
    $('#password-form').reset();
    $('#pin-dialog').showModal();
};
$('#reprint-last').onclick = handle(printLatest);
bindForm('#reset-pin-form', async (form, data) => {
    if (data.pin !== data.confirmPin) throw Error(t('pinMismatch'));
    await api('/operators/' + data.id + '/pin', { pin: data.pin });
    form.reset();
    $('#reset-pin-dialog').close();
    if (+data.id === session.id) {
        location.href = '/Login';
        return;
    }
    await loadUsers();
    toast(t('pinResetDone'));
});
document.addEventListener('pos-language-changed', handle(refreshLanguage));
$$('#navigation button').forEach((b) => (b.onclick = handle(() => switchPage(b.dataset.page))));
$$('[data-close]').forEach((b) => (b.onclick = () => $('#' + b.dataset.close).close()));
let searchTimer;
$('#product-search').oninput = (e) => {
    clearTimeout(searchTimer);
    searchTimer = setTimeout(
        () => loadProducts(e.target.value).catch((x) => toast(x.message, true)),
        180,
    );
};
$('#product-search').onkeydown = handle(async (e) => {
    if (e.key === 'Enter') {
        e.preventDefault();
        await loadProducts(e.target.value);
        const p = products.find((p) => p.barcode === e.target.value && p.active);
        if (p) {
            addProduct(p);
            e.target.value = '';
            await loadProducts();
        }
    }
});
$('#catalog-search').oninput = (e) => {
    clearTimeout(searchTimer);
    searchTimer = setTimeout(
        () => loadProducts(e.target.value).catch((x) => toast(x.message, true)),
        180,
    );
};
$('#subtotal-discount').onchange = () => {
    if (!pendingCommand) updateQuote();
};
$('#add-payment').onclick = () => {
    if (pendingCommand || busy || !session.features?.splitPayments) return;
    payments.push({ method: 'CreditCard', tendered: 0, applied: 0 });
    renderPayments();
};
$('#new-sale').onclick = () => {
    if (pendingCommand) {
        toast(
            t(
                'Kërkesa mund të jetë regjistruar. Riprovoni të njëjtën kërkesë ose kontrolloni historikun.',
            ),
            true,
        );
        return;
    }
    if (!cart.length || confirm(t('confirmclear'))) clearSale();
};
$('#issue').onclick = handle(issue);
$('#seed').onclick = handle(async () => {
    await api('/seed', {});
    await refreshState();
    await loadProducts();
    toast(t('saved'));
});
$('#refresh-receipts').onclick = handle(loadReceipts);
$('#previous-receipts').onclick = handle(async () => {
    receiptPage = Math.max(0, receiptPage - 1);
    await loadReceipts();
});
$('#next-receipts').onclick = handle(async () => {
    receiptPage++;
    await loadReceipts();
});
$('#add-product').onclick = () => editProduct();
$('#run-report').onclick = handle(report);
$$('[data-export]').forEach(
    (b) =>
        (b.onclick = handle(() =>
            api(
                '/export',
                {
                    ...filters(),
                    format: b.dataset.export,
                    unsent: b.dataset.unsent === 'true',
                    officialRequest: $('#official-request').value,
                },
                true,
            ),
        )),
);
$$('[data-audit]').forEach(
    (b) => (b.onclick = handle(() => api('/audit/export', { format: b.dataset.audit }, true))),
);
$('#load-audit').onclick = handle(loadAudit);
$('#retry-queue').onclick = handle(async () => {
    await api('/queue/retry', {});
    await refreshState();
    toast(t('queueRetryCheck'));
});
$('#toggle-offline').onclick = handle(async () => {
    await api('/offline', { offline: !state.forceOffline });
    await refreshState();
    $('#offline-sale').checked = state.forceOffline;
});
$('#check-clock').onclick = handle(async () => {
    toast(t('Clock offset') + ': ' + (await api('/clock', {})).offsetSeconds.toFixed(2));
    await refreshState();
});
bindForm('#settings-form', async (form, data) => {
    data.vatRegistered = form.elements.vatRegistered.checked;
    await api('/settings', data);
    await refreshState();
    toast(t('saved'));
});
bindForm('#product-form', async (form, data) => {
    data.id = +data.id;
    data.price = +data.price;
    data.active = form.elements.active.checked;
    await api('/products', data);
    $('#product-dialog').close();
    await loadProducts();
    toast(t('saved'));
});
bindForm('#user-form', async (form, data) => {
    if (data.pin !== data.confirmPin) throw Error(t('pinMismatch'));
    delete data.confirmPin;
    await api('/operators', data);
    form.reset();
    await loadUsers();
    toast(t('staffCreated'));
});
bindForm('#password-form', async (form, data) => {
    if (data.newPin !== data.confirmPin) throw Error(t('pinMismatch'));
    await api('/pin', { current: data.current, newPin: data.newPin });
    form.reset();
    location.href = '/Login';
});
bindForm('#enroll-form', async (form, data) => {
    try {
        toast((await api('/enroll', data)).message);
        await refreshState();
    } finally {
        form.reset();
    }
});
bindForm('#import-form', async (form, data) => {
    try {
        toast((await api('/certificate/import', data)).message);
        await refreshState();
    } finally {
        form.reset();
    }
});
bindForm('#backup-form', async (form, data) => {
    await api('/backup', data, true);
    form.reset();
});
bindForm('#maintenance-form', async (form, data) => {
    await api('/maintenance', data);
    form.reset();
    toast(t('saved'));
});
bindForm('#deactivate-form', async (form, data) => {
    if (confirm(t('Çaktivizimi bllokon shitjet.'))) {
        await api('/deactivate', data);
        await refreshState();
    }
});
bindForm('#order-form', async (form, data) => {
    data.amount = +data.amount;
    await api('/orders', data);
    form.reset();
    await loadOrders();
});
document.addEventListener(
    'keydown',
    handle(async (e) => {
        if (e.key === 'F2' && !$$('dialog[open]').length) {
            e.preventDefault();
            await switchPage('sale');
            $('#product-search').focus();
        }
        if (e.key === 'F9' && !e.repeat && !$('#page-sale').hidden && !$$('dialog[open]').length) {
            e.preventDefault();
            await printLatest();
        }
        if (e.key === 'F8' && !e.repeat && !$('#page-sale').hidden && !$$('dialog[open]').length) {
            e.preventDefault();
            await issue();
        }
    }),
);
setInterval(() => {
    $('#footer-clock').textContent = new Intl.DateTimeFormat(
        language === 'sq' ? 'sq-AL' : 'en-GB',
        { timeZone: 'Europe/Belgrade', dateStyle: 'medium', timeStyle: 'short' },
    ).format(new Date());
}, 1000);
setInterval(() => {
    if (session) {
        refreshState().catch(() => {});
        if (!$('#page-sale').hidden && session.role !== 'Maintenance')
            loadRecentSales().catch(() => {});
    }
}, 15000);
document.addEventListener('DOMContentLoaded', () => start().catch((e) => toast(e.message, true)));
