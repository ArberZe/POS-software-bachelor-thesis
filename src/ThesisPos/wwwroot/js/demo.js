'use strict';
(() => {
    const $ = (selector) => document.querySelector(selector);
    const t = (key) => window.PosI18n.text(key);
    const escape = (value) =>
        String(value ?? '').replace(
            /[&<>"']/g,
            (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c],
        );
    const money = (cents) => '€' + (cents / 100).toFixed(2);
    const batchKey = 'thesis-pos-demo-batch';
    let session,
        snapshot,
        products = [],
        polling = false,
        changing = false,
        creating = false,
        connected = false;
    let batch = [];
    try {
        batch = JSON.parse(sessionStorage.getItem(batchKey) || '[]');
        if (!Array.isArray(batch)) batch = [];
    } catch {
        batch = [];
    }
    const persistBatch = () => sessionStorage.setItem(batchKey, JSON.stringify(batch));
    function error(message) {
        $('#demo-error').textContent = message;
        $('#demo-error').hidden = !message;
    }
    async function api(path, body) {
        const response = await fetch('/api' + path, {
            method: body === undefined ? 'GET' : 'POST',
            headers:
                body === undefined
                    ? {}
                    : { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': session.token },
            body: body === undefined ? undefined : JSON.stringify(body),
            signal: body === undefined ? AbortSignal.timeout(10000) : undefined,
        });
        if (response.status === 401 || response.redirected) throw Error(t('Session expired'));
        if (!response.ok) {
            const detail = await response.json().catch(() => ({}));
            throw Error(
                t(
                    detail.error ||
                        (response.status === 403
                            ? 'managerOnlyAction'
                            : 'Operation failed; check receipt history before retrying.'),
                ),
            );
        }
        return response.json();
    }
    function controls() {
        const enabled = connected && !!snapshot?.settings.enabled;
        document
            .querySelectorAll('[data-preset]')
            .forEach((button) => (button.disabled = !connected || changing || creating));
        $('#demo-delay').disabled = !enabled || changing || creating;
        $('#demo-disable').hidden = !snapshot?.settings.enabled;
        $('#demo-disable').disabled =
            changing || !connected || !!snapshot?.head || creating || !!snapshot?.forceOffline;
        $('#demo-add-one').disabled = $('#demo-add-five').disabled =
            !enabled || changing || creating || !!batch.length || !products.length;
        $('#demo-resume').hidden = !batch.length;
        $('#demo-resume').disabled = !enabled || changing || creating;
        $('#demo-product').disabled = creating || !!batch.length;
    }
    function replaceWhenChanged(element, html) {
        if (element.dataset.rendered === html) return;
        const opened = [...element.querySelectorAll('details[open]')].map((d) => d.dataset.receipt);
        element.innerHTML = html;
        element.dataset.rendered = html;
        element
            .querySelectorAll('details')
            .forEach((d) => (d.open = opened.includes(d.dataset.receipt)));
    }
    function waitingReason(receipt, head) {
        if (head && receipt.id > head.receiptId)
            return escape(t('demoBehind')) + ' #' + head.receiptId;
        if (receipt.state === 'Rejected') return escape(t('demoRejectedHelp'));
        if (receipt.state === 'Ambiguous') return escape(t('demoUnknownHelp'));
        if (receipt.state === 'Sending') return escape(t('demoSendingHelp'));
        if (receipt.state !== 'Pending') return escape(t('demoCompletedHelp'));
        if (snapshot.forceOffline) return escape(t('demoOfflineWaiting'));
        return `<span data-retry="${receipt.nextAttemptUnix}"></span>`;
    }

    function card(receipt, head) {
        const canCheckResult =
            snapshot.settings.enabled &&
            ['Rejected', 'Ambiguous'].includes(receipt.state) &&
            receipt.response.includes('MOCK ATK:');
        const reviewButton = canCheckResult
            ? `<p>${escape(t('demoReconcileHelp'))}</p><button type="button" data-check-result="${receipt.id}">${escape(t('demoCheckResult'))}</button>`
            : '';
        return `<article class="demo-receipt" data-state="${escape(receipt.state)}">
            <header><strong>#${receipt.id} · ${money(receipt.grossCents)}</strong><span>${escape(t('demoState' + receipt.state))}</span></header>
            <p>${waitingReason(receipt, head)}</p>
            <small>${escape(t('demoAttempts'))}: ${receipt.attempts} ${escape(receipt.transactionNo)}</small>
            <details data-receipt="${receipt.id}">
                <summary>${escape(t('demoResponseDetails'))}</summary>
                <pre>${escape(receipt.response || t('demoNoAttempt'))}</pre>
            </details>
            ${reviewButton}
        </article>`;
    }

    function renderFlow() {
        const count = (name) => snapshot.counts.find((x) => x.state === name)?.count || 0;
        const total = snapshot.counts.reduce((sum, x) => sum + x.count, 0);
        const completed = count('Simulated') + count('Accepted');
        const outstanding = total - completed;
        const blocked = ['Rejected', 'Ambiguous'].includes(snapshot.head?.state);
        $('#demo-total').textContent = total;
        $('#demo-pending').textContent = outstanding - count('Sending');
        $('#demo-sending').textContent = count('Sending');
        $('#demo-completed').textContent = completed;
        $('#demo-queue-count').textContent = outstanding;
        $('#demo-queue-hint').textContent = blocked
            ? t('demoReviewRequired')
            : snapshot.forceOffline
              ? t('demoPaused')
              : t('demoOrdered');
        $('#demo-atk-hint').textContent = snapshot.settings.enabled
            ? t('demo' + snapshot.settings.scenario)
            : t('demoDisabled');
        $('#demo-queue-node').classList.toggle('is-blocked', blocked || snapshot.forceOffline);
        $('#demo-atk-node').classList.toggle('is-sending', count('Sending') > 0);
        $('#demo-send-arrow').classList.toggle('is-sending', count('Sending') > 0);
        renderConnectionStatus();
        $('#demo-explanation').textContent = t(
            explanationKey(blocked, count('Sending'), outstanding),
        );
        return outstanding;
    }

    function explanationKey(blocked, sending, outstanding) {
        if (!snapshot.settings.enabled) return 'demoExplainDisabled';
        if (snapshot.forceOffline) return 'demoExplainOffline';
        if (blocked)
            return snapshot.head.state === 'Rejected' ? 'demoExplainRejected' : 'demoExplainUnknown';
        if (sending) return 'demoExplainSending';
        return outstanding ? 'demoExplainWaiting' : 'demoExplainComplete';
    }

    function renderPresets() {
        const selected = snapshot.settings.enabled
            ? snapshot.forceOffline
                ? 'Offline'
                : snapshot.settings.scenario
            : null;
        document.querySelectorAll('[data-preset]').forEach((button) => {
            button.setAttribute('aria-pressed', String(button.dataset.preset === selected));
        });
        if (!changing) $('#demo-delay').value = String(snapshot.settings.delayMs);
    }

    function renderReceipts(outstanding) {
        replaceWhenChanged(
            $('#demo-waiting'),
            snapshot.waiting.map((r) => card(r, snapshot.head)).join('') +
                (outstanding > snapshot.waiting.length
                    ? '<p>' + escape(t('demoTruncated')) + '</p>'
                    : '') || '<p class="demo-empty">' + escape(t('demoEmptyQueue')) + '</p>',
        );
        replaceWhenChanged(
            $('#demo-complete-list'),
            snapshot.completed.map((r) => card(r, null)).join('') ||
                '<p class="demo-empty">' + escape(t('demoNoCompleted')) + '</p>',
        );
        document.querySelectorAll('[data-retry]').forEach((el) => {
            const seconds = Math.max(0, Number(el.dataset.retry) - snapshot.now);
            el.textContent = seconds ? t('demoRetryAt') + ' ' + seconds + ' s' : t('demoReady');
        });
        document
            .querySelectorAll('[data-check-result]')
            .forEach((button) => (button.disabled = changing || !connected));
    }

    function renderTimeline() {
        const eventLabels = {
            TransmissionStarted: 'demoEventStarted',
            TransmissionSimulated: 'demoEventCompleted',
            TransmissionPending: 'demoEventPending',
            TransmissionRejected: 'demoEventRejected',
            TransmissionAmbiguous: 'demoEventAmbiguous',
            TransmissionInterrupted: 'demoEventInterrupted',
            TransmissionRetryAuthorized: 'demoEventReview',
            DemoAtkConfigured: 'demoEventConfigured',
            DemoAtkReceived: 'demoEventReceived',
            DemoAtkReconciled: 'demoEventResultChecked',
            DemoAtkResultChecked: 'demoEventResultChecked',
            ConnectivityModeChanged: 'demoEventConnection',
            TransmissionReconciliation: 'demoEventReview',
        };
        const time = (seconds) =>
            new Date(seconds * 1000).toLocaleTimeString(
                window.PosI18n.language === 'sq' ? 'sq-AL' : 'en-GB',
            );
        const rows = snapshot.events
            .map(
                (event) => `<li>
            <time>${escape(time(event.time))}</time>
            <div><strong>${escape(t(eventLabels[event.action] || event.action))}</strong><details data-receipt="event-${event.id}"><summary>${escape(t('demoResponseDetails'))}</summary><pre>${escape(event.detail)}</pre></details></div>
        </li>`,
            )
            .join('');
        replaceWhenChanged(
            $('#demo-events'),
            rows || `<li class="demo-event-empty">${escape(t('demoNoEvents'))}</li>`,
        );
    }

    function render() {
        if (!snapshot) return;
        const outstanding = renderFlow();
        renderPresets();
        renderReceipts(outstanding);
        renderTimeline();
        controls();
    }
    function renderConnectionStatus() {
        $('#demo-live').textContent = t(
            !navigator.onLine ? 'demoBrowserOffline' : connected ? 'demoLive' : 'demoDisconnected',
        );
    }
    window.addEventListener('offline', renderConnectionStatus);
    window.addEventListener('online', () => {
        renderConnectionStatus();
        refresh();
    });
    async function refresh() {
        if (polling) return;
        polling = true;
        try {
            snapshot = await api('/demo/queue');
            connected = true;
            render();
        } catch {
            connected = false;
            renderConnectionStatus();
            controls();
        } finally {
            polling = false;
        }
    }
    async function change(action) {
        if (changing) return;
        changing = true;
        error('');
        controls();
        try {
            await action();
            await refresh();
        } catch (e) {
            error(e.message);
        } finally {
            changing = false;
            controls();
            render();
        }
    }
    document.querySelectorAll('[data-preset]').forEach((button) => {
        button.onclick = () =>
            change(() => api('/demo/preset', { scenario: button.dataset.preset }));
    });
    $('#demo-delay').onchange = () =>
        change(() =>
            api('/demo/settings', {
                ...snapshot.settings,
                delayMs: Number($('#demo-delay').value),
            }),
        );
    $('#demo-disable').onclick = () =>
        change(() => api('/demo/settings', { ...snapshot.settings, enabled: false }));
    $('#demo-waiting').onclick = (event) => {
        const button = event.target.closest('[data-check-result]');
        if (button) change(() => api('/demo/check-result', { id: Number(button.dataset.checkResult) }));
    };
    async function sales(number) {
        if (creating) return;
        creating = true;
        error('');
        controls();
        try {
            if (!batch.length) {
                const productId = Number($('#demo-product').value);
                const lines = [{ productId, quantity: 1, discountPercent: 0 }];
                const quote = await api('/quote', {
                    lines,
                    subtotalDiscountPercent: 0,
                    payments: [],
                    commandId: crypto.randomUUID(),
                });
                batch = Array.from({ length: number }, () => ({
                    commandId: crypto.randomUUID(),
                    lines,
                    payments: [
                        {
                            method: 'Cash',
                            tendered: quote.grossCents / 100,
                            applied: quote.grossCents / 100,
                        },
                    ],
                    subtotalDiscountPercent: 0,
                    offline: snapshot.forceOffline,
                }));
                persistBatch();
            }
            while (batch.length) {
                delete $('#demo-sales-status').dataset.i;
                $('#demo-sales-status').textContent = t('demoCreating') + ' ' + batch.length;
                await api('/checkout', batch[0]);
                batch.shift();
                persistBatch();
                await refresh();
            }
            $('#demo-sales-status').dataset.i = 'demoSalesCreated';
            $('#demo-sales-status').textContent = t('demoSalesCreated');
        } catch (e) {
            error(e.message);
            $('#demo-sales-status').dataset.i = 'demoResumeHelp';
            $('#demo-sales-status').textContent = t('demoResumeHelp');
        } finally {
            creating = false;
            controls();
        }
    }
    $('#demo-add-one').onclick = () => sales(1);
    $('#demo-add-five').onclick = () => sales(5);
    $('#demo-resume').onclick = () => sales(0);
    function renderProducts() {
        const selected = $('#demo-product').value;
        $('#demo-product').innerHTML =
            products
                .map(
                    (p) =>
                        '<option value="' +
                        p.id +
                        '">' +
                        escape(window.PosI18n.content(p.name)) +
                        ' · ' +
                        money(Math.round(p.price * 100)) +
                        '</option>',
                )
                .join('') || '<option>' + escape(t('demoNoProducts')) + '</option>';
        if (products.some((p) => String(p.id) === selected)) $('#demo-product').value = selected;
    }
    document.addEventListener('pos-language-changed', () => {
        renderProducts();
        render();
    });
    async function start() {
        try {
            session = await api('/session');
            products = (await api('/products')).filter((p) => p.active);
            renderProducts();
            await refresh();
            setInterval(() => {
                if (!document.hidden) refresh();
            }, 1000);
            document.addEventListener('visibilitychange', () => {
                if (!document.hidden) refresh();
            });
        } catch (e) {
            error(e.message);
        }
    }
    start();
})();
