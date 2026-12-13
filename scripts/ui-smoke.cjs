// UI integration checks against a disposable Simulation instance, never a real register.
// npm install --prefix .data/ui-checks --no-save --ignore-scripts playwright
// Start with --Leva:Port=5193 --Leva:DataRoot=<repo>/.data/thesis-ui-checks
// and --Leva:Features:SplitPaymentsEnabled=true, then: node scripts/ui-smoke.cjs
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const { chromium } = require('../.data/ui-checks/node_modules/playwright');
const root = path.resolve(__dirname, '..');
const base = 'http://127.0.0.1:5193';
const evidence = path.join(root, 'artifacts/evidence/thesis-ui');
fs.mkdirSync(evidence, { recursive: true });
const checks = [];
function check(name, value) { assert.ok(value, name); checks.push(name); console.log('PASS ' + name); }

(async () => {
    const browser = await chromium.launch({ channel: 'msedge', headless: true });
    const context = await browser.newContext({ viewport: { width: 1440, height: 1000 } });
    const page = await context.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    page.on('dialog', dialog => dialog.accept());
    async function request(endpoint, body) {
        return page.evaluate(async ({ endpoint, body }) => {
            const current = await (await fetch('/api/session')).json();
            const response = await fetch('/api' + endpoint, { method: body === undefined ? 'GET' : 'POST', headers: body === undefined ? {} : { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': current.token }, body: body === undefined ? undefined : JSON.stringify(body) });
            const result = await response.json();
            if (!response.ok) throw Error(JSON.stringify(result));
            return result;
        }, { endpoint, body });
    }
    async function waitRegister() { await page.waitForFunction(() => document.querySelectorAll('.product-card').length > 0); }
    async function closeDrawer() { await page.keyboard.press('Escape'); }
    try {
        await page.goto(base + '/Login');
        await page.screenshot({ path: path.join(evidence, 'login.png'), fullPage: true });
        if (await page.locator('a[href="/Login?setup=true"]').count()) {
            const credentials = fs.readFileSync(path.join(root, '.data/thesis-ui-checks/Simulation/initial-login.txt'), 'utf8');
            const password = credentials.match(/Password: (.+)/)[1].trim();
            await page.locator('a[href="/Login?setup=true"]').click();
            await page.locator('#Username').selectOption('admin');
            await page.locator('#Password').fill(password);
            await page.locator('#Pin').fill('482619');
            await page.locator('#ConfirmPin').fill('482619');
            await page.locator('button[type=submit]').click();
        } else {
            await page.locator('#Username').selectOption('admin');
            await page.locator('#Pin').fill('482619');
        }
        await page.waitForURL(base + '/');
        await page.waitForFunction(() => typeof session !== 'undefined' && !!session);
        check('Uses isolated Simulation register', (await request('/session')).environment === 'Simulation');
        await page.waitForFunction(() => typeof state !== 'undefined' && !!state);
        if (await page.locator('#seed').isVisible()) await page.locator('#seed').click();
        await waitRegister();
        check('No legacy presentation branding', !/leva/i.test(await page.locator('body').innerText()));
        check('Catalog tiles are touch sized', await page.locator('.product-card').evaluateAll(items => items.every(item => item.getBoundingClientRect().height >= 48 && item.getBoundingClientRect().width >= 48)));
        const initial = await page.locator('.product-card').evaluateAll(items => items.map(item => ({ id: item.dataset.product, x: item.getBoundingClientRect().x, y: item.getBoundingClientRect().y, tone: item.dataset.tone })));
        await page.locator('.product-card').first().click();
        await page.waitForFunction(() => quote?.grossCents > 0);
        check('Adding product keeps tile positions stable', JSON.stringify(initial) === JSON.stringify(await page.locator('.product-card').evaluateAll(items => items.map(item => ({ id: item.dataset.product, x: item.getBoundingClientRect().x, y: item.getBoundingClientRect().y, tone: item.dataset.tone })))));
        await page.locator('.basket-name').first().click();
        check('Item modifiers open a slide-over', await page.locator('#modifier-drawer').isVisible());
        await page.locator('#modifier-quantity').fill('2');
        await page.locator('#modifier-discount').fill('10');
        await page.locator('#modifier-form [type=submit]').click();
        await page.waitForFunction(() => quote?.grossCents === 180);
        check('Modifiers use existing server quote calculation', await page.locator('#sale-total').innerText() === '€1.80');
        await page.locator('[data-drawer=discount-drawer]').click();
        await page.locator('#subtotal-discount').fill('5');
        await page.locator('#subtotal-discount').press('Tab');
        await page.waitForFunction(() => quote?.grossCents === 171);
        await closeDrawer();
        check('Subtotal discount uses existing calculation', await page.locator('#sale-total').innerText() === '€1.71');
        await page.locator('[data-drawer=customer-drawer]').click();
        check('Customer lookup honestly exposes unavailable backend', await page.locator('#customer-drawer input').isDisabled() && await page.locator('#customer-unavailable').isVisible());
        await closeDrawer();
        await page.locator('#cashier-switch').click();
        check('Cashier switching protects an unfinished ticket', !(await page.locator('#switch-drawer').isVisible()) && await page.locator('#basket-count').innerText() === '1');
        await page.locator('#product-search').fill('1002');
        await page.locator('#product-search').press('Enter');
        await page.waitForFunction(() => cart.length === 2 && quote?.grossCents === 228);
        check('Barcode Enter adds an exact match and resets search', await page.locator('#product-search').inputValue() === '');
        await page.locator('#language').selectOption('sr');
        await page.waitForFunction(() => document.documentElement.lang === 'sr');
        check('Language change preserves ticket and totals', await page.evaluate(() => cart.length === 2 && quote.grossCents === 228));
        await page.locator('#language').selectOption('sq');
        await page.waitForFunction(() => document.documentElement.lang === 'sq');
        await page.locator('#payment-open').click();
        await page.locator('#add-payment').click();
        check('Split tenders stay in payment drawer', await page.locator('#payment-drawer .payment-line').count() === 2);
        const lines = page.locator('.payment-line');
        await lines.nth(0).locator('input').nth(0).fill('1');
        await lines.nth(0).locator('input').nth(0).press('Tab');
        await lines.nth(0).locator('input').nth(1).fill('1');
        await lines.nth(0).locator('input').nth(1).press('Tab');
        await lines.nth(1).locator('input').nth(0).fill('1.28');
        await lines.nth(1).locator('input').nth(0).press('Tab');
        await lines.nth(1).locator('input').nth(1).fill('1.28');
        await lines.nth(1).locator('input').nth(1).press('Tab');
        await page.screenshot({ path: path.join(evidence, 'payment-drawer.png') });
        await closeDrawer();
        await page.screenshot({ path: path.join(evidence, 'register-desktop.png') });
        for (const [width, height] of [[1024, 768], [768, 1024], [390, 844]]) {
            await page.setViewportSize({ width, height });
            const geometry = await page.evaluate(() => {
                const box = selector => { const r = document.querySelector(selector).getBoundingClientRect(); return { x: r.x, right: r.right, y: r.y, bottom: r.bottom, width: r.width }; };
                return { catalog: box('.catalog-panel'), ticket: box('.basket-panel'), pay: box('#issue'), scrollWidth: document.documentElement.scrollWidth, viewport: innerWidth, height: innerHeight };
            });
            check('Persistent split and visible Pay at ' + width, geometry.catalog.right <= geometry.ticket.x && geometry.pay.bottom <= geometry.height && geometry.pay.right <= geometry.viewport && geometry.scrollWidth <= geometry.viewport);
            await page.screenshot({ path: path.join(evidence, 'register-' + width + '.png') });
        }
        await page.setViewportSize({ width: 1440, height: 1000 });
        const before = await request('/reports');
        // Exercise checkout without sending a job to a physical Windows printer.
        await page.route('**/api/receipts/*/print', route => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ message: 'Simulation print intercepted' }) }));
        await page.locator('#issue').click();
        await page.waitForFunction(() => !busy && !pendingCommand && cart.length === 0);
        const after = await request('/receipts');
        check('Pay issues exactly one receipt with split payment total', (await request('/reports')).count === before.count + 1 && after[0].grossCents === 228);
        if (await page.locator('#receipt-dialog').isVisible()) await closeDrawer();
        await page.locator('[data-page=reports]').click();
        await page.waitForSelector('.stat');
        check('Manager bento uses actual report totals', (await page.locator('#report-summary').innerText()).includes('€' + ((before.grossCents + 228) / 100).toFixed(2)));
        await page.locator('#toast').waitFor({ state: 'hidden' });
        await page.screenshot({ path: path.join(evidence, 'dashboard.png') });
        for (const screen of ['receipts', 'catalog', 'settings', 'users', 'orders', 'maintenance', 'help']) {
            await page.locator('[data-page=' + screen + ']').click();
            check('Existing ' + screen + ' screen remains accessible', await page.locator('#page-' + screen).isVisible());
        }
        await page.locator('[data-page=maintenance]').click();
        await page.locator('#toggle-offline').click();
        await page.waitForFunction(() => state.forceOffline);
        check('Offline badge reflects backend state', await page.locator('#sync-badge').evaluate(item => item.classList.contains('offline')));
        await page.locator('#toggle-offline').click();
        await page.waitForFunction(() => !state.forceOffline);
        await page.route('**/api/state', route => route.abort());
        await page.evaluate(() => refreshState().catch(() => {}));
        check('Server connection loss is never reported as synced', await page.locator('#sync-badge').evaluate(item => item.classList.contains('unavailable')));
        await page.unroute('**/api/state');
        await page.evaluate(() => refreshState());
        await page.locator('[data-page=sale]').click();
        const operators = await request('/operators');
        if (!operators.some(operator => operator.username === 'ui-cashier')) await request('/operators', { username: 'ui-cashier', name: 'Demo cashier', role: 'Cashier', pin: '739182' });
        await page.locator('#cashier-switch').click();
        await page.locator('[data-username="ui-cashier"]').click();
        await page.screenshot({ path: path.join(evidence, 'cashier-drawer.png') });
        await page.locator('#switch-pin').fill('739182');
        await page.waitForFunction(() => typeof session !== 'undefined' && session?.role === 'Cashier');
        check('PIN switch uses existing authentication and updates role', (await request('/session')).role === 'Cashier');
        check('Manager controls remain hidden for cashier', !(await page.locator('[data-page=reports]').isVisible()) && !(await page.locator('[data-drawer=discount-drawer]').isVisible()));
        await waitRegister();
        await page.locator('.product-card').first().click();
        await page.waitForFunction(() => quote?.grossCents > 0);
        await page.locator('.basket-name').click();
        check('Cashier modifier drawer cannot edit discounts', await page.locator('#modifier-discount').isDisabled());
        await closeDrawer();
        await page.locator('#new-sale').click();
        await page.route('**/api/session', async route => {
            const response = await route.fetch(); const data = await response.json(); data.features.splitPayments = false;
            await route.fulfill({ response, json: data });
        });
        await page.reload(); await waitRegister();
        await page.locator('#payment-open').click();
        check('Disabled split-payment flag is respected', !(await page.locator('#add-payment').isVisible()) && await page.locator('#split-unavailable').isVisible());
        check('No uncaught browser errors', errors.length === 0);
        fs.writeFileSync(path.join(evidence, 'checks.json'), JSON.stringify({ checks, errors }, null, 2));
    } catch (error) {
        await page.screenshot({ path: path.join(evidence, 'failure.png'), fullPage: true });
        console.error('Browser errors:', errors);
        throw error;
    } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
