"use strict";
(() => {
    const $ = (s) => document.querySelector(s);
    const $$ = (s) => [...document.querySelectorAll(s)];
    const t = (key) => window.PosI18n.text(key);
    const esc = (value) =>
        String(value ?? "").replace(
            /[&<>"']/g,
            (c) =>
                ({
                    "&": "&amp;",
                    "<": "&lt;",
                    ">": "&gt;",
                    '"': "&quot;",
                    "'": "&#39;",
                })[c],
        );
    const money = (cents) => "€" + (Number(cents || 0) / 100).toFixed(2);
    const date = (seconds) =>
        seconds
            ? new Date(seconds * 1000).toLocaleString(
                  window.PosI18n.language === "sq" ? "sq-AL" : "en-GB",
              )
            : "—";
    const today = () => {
        const parts = new Intl.DateTimeFormat("en", {
            timeZone: "Europe/Belgrade", year: "numeric", month: "2-digit", day: "2-digit",
        }).formatToParts(new Date());
        const part = (type) => parts.find((p) => p.type === type).value;
        return `${part("year")}-${part("month")}-${part("day")}`;
    };
    const button = (label, action, id = "", cls = "") =>
        `<button type="button" class="${cls}" data-act="${action}" data-id="${esc(id)}">${esc(t(label))}</button>`;
    const field = (label, name, value = "", type = "text", extra = "") =>
        `<label>${esc(t(label))}<input name="${name}" type="${type}" value="${esc(value)}" ${extra}></label>`;
    const option = (value, label, selected) =>
        `<option value="${esc(value)}" ${String(value) === String(selected) ? "selected" : ""}>${esc(label)}</option>`;
    const table = (headers, rows) =>
        `<div class="store-table-wrap"><table><thead><tr>${headers.map((h) => `<th>${esc(t(h))}</th>`).join("")}</tr></thead><tbody>${rows || `<tr><td colspan="${headers.length}">${esc(t("No records yet."))}</td></tr>`}</tbody></table></div>`;
    let session,
        codes,
        products = [],
        suppliers = [],
        invoices = [],
        stock = [],
        shifts = [],
        invoice = null,
        stockDetail = null,
        tab = "purchases",
        busy = false,
        dirty = false,
        modalDirty = false,
        previewUrl;
    function message(text, error = false) {
        const modal = $("#store-dialog");
        const el = modal.open ? $("#store-dialog-message") : $("#store-message");
        el.textContent = t(text);
        el.hidden = !text;
        el.classList.toggle("error", error);
        if (text) el.scrollIntoView({ block: "nearest" });
    }
    async function api(path, body) {
        const form = body instanceof FormData;
        const response = await fetch("/api" + path, {
            method: body === undefined ? "GET" : "POST",
            headers:
                body === undefined
                    ? {}
                    : {
                          "X-CSRF-TOKEN": session.token,
                          ...(form
                              ? {}
                              : { "Content-Type": "application/json" }),
                      },
            body:
                body === undefined
                    ? undefined
                    : form
                      ? body
                      : JSON.stringify(body),
        });
        if (response.status === 401 || response.redirected) {
            location.href = "/Login";
            throw Error(t("Session expired"));
        }
        if (!response.ok) {
            const detail = await response.json().catch(() => ({}));
            throw Error(
                t(
                    detail.error ||
                        "Operation failed; check receipt history before retrying.",
                ),
            );
        }
        return response.json();
    }
    async function run(action) {
        if (busy) return;
        busy = true;
        message("");
        const controls = $$("button, #language").map((el) => [el, el.disabled]);
        controls.forEach(([el]) => (el.disabled = true));
        $(".store-shell").setAttribute("aria-busy", "true");
        try {
            await action();
        } catch (e) {
            message(e.message, true);
        } finally {
            busy = false;
            controls.forEach(([el, disabled]) => { if (el.isConnected) el.disabled = disabled; });
            $(".store-shell").setAttribute("aria-busy", "false");
        }
    }
    async function loadCatalog() {
        products = await api("/products");
        codes = await api("/codes");
    }
    async function loadPurchases() {
        const data = await api("/store/purchases");
        suppliers = data.suppliers;
        invoices = data.invoices;
    }
    function discard() {
        return !dirty || confirm(t("Discard unsaved changes?"));
    }
    async function selectTab(next) {
        if (!discard()) return;
        dirty = false;
        invoice = null;
        stockDetail = null;
        tab = next;
        if (previewUrl) {
            URL.revokeObjectURL(previewUrl);
            previewUrl = null;
        }
        if (tab === "purchases" || tab === "suppliers") await loadPurchases();
        if (tab === "stock") stock = await api("/store/stock");
        if (tab === "shifts") shifts = await api("/shifts/");
        render();
    }
    function render() {
        $$("[data-tab]").forEach((b) =>
            b.setAttribute("aria-selected", String(b.dataset.tab === tab)),
        );
        if (invoice) return renderInvoice();
        if (stockDetail) return renderStockDetail();
        if (tab === "purchases") renderPurchases();
        if (tab === "suppliers") renderSuppliers();
        if (tab === "stock") renderStock();
        if (tab === "shifts") renderShifts();
    }
    function renderPurchases() {
        $("#store-view").innerHTML =
            `<div class="store-toolbar">${button("New invoice", "new-invoice")}${button("Upload invoice", "upload")}<input id="invoice-file" type="file" accept="application/pdf,image/png,image/jpeg" hidden><input id="purchase-search" placeholder="${esc(t("Search invoice or supplier"))}"><select id="purchase-filter">${["All", "Draft", "Confirmed", "Cancelled", "Unpaid", "Partly paid", "Paid", "Overdue"].map((s) => option(s, t(s), "All")).join("")}</select></div><p class="store-hint">${esc(t("Upload a PDF, PNG or JPEG, up to 20 MB and 12 pages. Reading is local; always check the suggested details."))}</p><div id="purchase-list"></div>`;
        filterPurchases();
        $("#purchase-search").oninput = filterPurchases;
        $("#purchase-filter").onchange = filterPurchases;
        $("#invoice-file").onchange = () =>
            run(async () => {
                const file = $("#invoice-file").files[0];
                if (!file) return;
                if (file.size > 20 * 1024 * 1024)
                    throw Error(
                        t("Choose a PDF, PNG or JPEG file up to 20 MB."),
                    );
                message("Reading invoice…");
                const form = new FormData();
                form.append("file", file);
                const result = await api("/store/purchases/import", form);
                await loadPurchases();
                await openInvoice(result.id);
                message(
                    result.warning ||
                        (result.existing
                            ? "This file is already recorded. Its existing invoice has been opened."
                            : "Review every suggested field before confirming."),
                );
            });
    }
    function paymentStatus(x) {
        return x.paidCents >= x.totalCents && x.status === "Confirmed"
            ? "Paid"
            : x.paidCents > 0
              ? "Partly paid"
              : "Unpaid";
    }
    function filterPurchases() {
        const search = $("#purchase-search").value.toLowerCase(),
            filter = $("#purchase-filter").value;
        const rows = invoices.filter(
            (x) =>
                `${x.number} ${x.supplier}`.toLowerCase().includes(search) &&
                (filter === "All" ||
                    x.status === filter ||
                    (x.status === "Confirmed" &&
                        (paymentStatus(x) === filter ||
                            (filter === "Overdue" && x.overdue)))),
        );
        $("#purchase-list").innerHTML = table(
            [
                "Invoice",
                "Supplier",
                "Issue date",
                "Status",
                "Total",
                "Paid",
                "Balance",
                "",
            ],
            rows
                .map(
                    (x) =>
                        `<tr><td>${esc(x.number || "—")}</td><td>${esc(x.supplier)}</td><td>${esc(x.issueDate)}</td><td><span class="store-badge">${esc(t(x.status))}</span> ${x.status === "Confirmed" ? esc(t(paymentStatus(x))) : ""} ${x.overdue ? `<span class="store-danger">${esc(t("Overdue"))}</span>` : ""}</td><td>${money(x.totalCents)}</td><td>${money(x.paidCents)}</td><td>${x.status === "Confirmed" ? money(x.totalCents - x.paidCents) : "—"}</td><td>${button("Open", "open-invoice", x.id)}</td></tr>`,
                )
                .join(""),
        );
    }
    function newInvoice() {
        if (previewUrl) URL.revokeObjectURL(previewUrl);
        previewUrl = null;
        invoice = {
            id: crypto.randomUUID(),
            revision: 0,
            status: "Draft",
            supplierId: 0,
            number: "",
            issueDate: today(),
            dueDate: "",
            notes: "",
            declaredTotalCents: 0,
            lines: [{}],
            payments: [],
            hasDocument: false,
        };
        dirty = false;
        renderInvoice();
    }
    async function openInvoice(id) {
        if (!discard()) return;
        invoice = await api("/store/purchases/" + id);
        dirty = false;
        if (previewUrl) {
            URL.revokeObjectURL(previewUrl);
            previewUrl = null;
        }
        if (invoice.hasDocument) {
            const response = await fetch(`/api/store/purchases/${id}/document`);
            if (response.ok && !response.redirected)
                previewUrl = URL.createObjectURL(await response.blob());
        }
        renderInvoice();
    }
    function productOptions(selected) {
        return (
            option("", t("Choose a product"), selected || "") +
            products
                .filter((p) => p.active || p.id === Number(selected))
                .map((p) =>
                    option(
                        p.id,
                        `${window.PosI18n.content(p.name)} · ${p.barcode}`,
                        selected,
                    ),
                )
                .join("")
        );
    }
    function lineRow(line = {}) {
        const input = (key, value, extra = "") =>
            `<input data-line="${key}" value="${esc(value)}" ${extra}>`;
        return `<tr><td><select data-line="productId" required>${productOptions(line.productId || 0)}</select>${input("description", line.description || "", 'class="description" maxlength="240" required')}</td><td>${input("quantity", line.quantity ?? 1, 'type="number" min="0.001" step="0.001" required')}</td><td>${input("receivedQuantity", line.receivedQuantity ?? 1, 'type="number" min="0" step="0.001" required')}</td><td>${input("unitsPerPack", line.unitsPerPack ?? 1, 'type="number" min="0.001" step="0.001" required')}</td><td>${input("buyPrice", line.buyPrice ?? 0, 'type="number" min="0" step="0.0001" required')}</td><td>${input("discountPercent", line.discountPercent ?? 0, 'type="number" min="0" max="100" step="0.01" required')}</td><td><select data-line="taxRate">${[0, 8, 18].map((v) => option(v, v + "%", line.taxRate || 0)).join("")}</select></td><td>${input("batch", line.batch || "", 'maxlength="100"')}</td><td>${input("expiryDate", line.expiryDate || "", 'type="date"')}</td><td>${button("Remove", "remove-line")}</td></tr>`;
    }
    function savedLineRow(line) {
        const product = products.find((p) => p.id === line.productId);
        return `<tr><td><strong>${esc(line.description)}</strong><small>${esc(product?.barcode || "")}</small></td><td>${line.quantity}</td><td>${line.receivedQuantity}</td><td>${line.unitsPerPack}</td><td>€${Number(line.buyPrice).toFixed(4)}</td><td>${line.discountPercent}%</td><td>${line.taxRate}%</td><td>${esc(line.batch || "—")}</td><td>${esc(line.expiryDate || "—")}</td><td></td></tr>`;
    }
    function renderInvoice() {
        const edit = invoice.status === "Draft",
            paid = invoice.payments.reduce((sum, p) => sum + p.amountCents, 0);
        const source = previewUrl
            ? `${invoice.mediaType === "application/pdf" ? `<iframe class="store-document" title="${esc(t("Original invoice"))}" src="${previewUrl}"></iframe>` : `<img class="store-document" alt="${esc(t("Original invoice"))}" src="${previewUrl}">`}<a href="${previewUrl}" download="${esc(invoice.fileName)}">${esc(t("Download original"))}</a>`
            : `<p>${esc(t(invoice.hasDocument ? "The preview could not be loaded. Reopen the invoice to try again." : "No document attached."))}</p>`;
        $("#store-view").innerHTML =
            `<div class="store-toolbar">${button("Back to invoices", "back-purchases")}${edit && invoice.hasDocument ? button("Read again", "read-invoice") : ""}<strong>${esc(invoice.number || t("New invoice"))}</strong><span class="store-badge">${esc(t(invoice.status))}</span></div><div class="store-review ${invoice.hasDocument ? "" : "without-document"}"><aside class="store-source panel" ${invoice.hasDocument ? "" : "hidden"}>${source}<details><summary>${esc(t("Extracted text"))}</summary><pre>${esc(invoice.extractedText || "")}</pre></details></aside><section class="panel"><form id="purchase-form" novalidate><fieldset ${edit ? "" : "disabled"}><div class="store-grid"><label>${esc(t("Supplier"))}<select name="supplierId" required>${option("", t("Choose a supplier"), invoice.supplierId)}${suppliers.map((s) => option(s.id, s.name, invoice.supplierId)).join("")}</select></label>${field("Invoice number", "number", invoice.number, "text", 'required maxlength="100"')}${field("Issue date", "issueDate", invoice.issueDate, "date", "required")}${field("Due date", "dueDate", invoice.dueDate, "date")}${field("Invoice total including VAT", "declaredTotal", invoice.declaredTotalCents / 100, "number", 'required min="0" step="0.01"')}</div>${edit ? `<div class="button-row">${button("New supplier", "new-supplier")}${button("New product", "new-product")}</div><p class="store-warning">${esc(t("Check product matches, quantities, VAT and prices against the original. Purchase prices are before VAT and per invoiced unit or pack."))}</p>` : ""}<div class="store-table-wrap"><table class="store-lines ${edit ? "" : "read-only"}"><thead><tr>${["Product / description", "Invoiced", "Received", "Units per pack", "Buy price, excl. VAT", "Discount %", "VAT", "Batch", "Expiry date", ""].map((h) => `<th>${esc(t(h))}</th>`).join("")}</tr></thead><tbody id="purchase-lines">${invoice.lines.map(edit ? lineRow : savedLineRow).join("")}</tbody></table></div>${edit ? button("Add line", "add-line") : ""}<p class="store-hint">${esc(t("Stock received = received packs × units per pack. Confirm only goods already received. Unreceived quantities are not added later automatically."))}</p><label>${esc(t("Notes"))}<textarea name="notes" maxlength="2000">${esc(invoice.notes)}</textarea></label></fieldset><div id="purchase-totals" class="store-total"></div>${edit ? `<p class="store-hint">${esc(t("You can save an incomplete draft and finish it later. Stock changes only after confirmation."))}</p><label class="check"><input id="purchase-reviewed" type="checkbox">${esc(t("I checked the invoice, product matches and received goods."))}</label><div class="button-row"><button type="submit">${esc(t("Save draft"))}</button>${button("Confirm and add to stock", "confirm-purchase", "", "primary")}</div>` : invoice.confirmedUnix ? `<p>${esc(t("Confirmed by"))}: ${esc(invoice.confirmedBy)} · ${date(invoice.confirmedUnix)}</p>` : ""}</form><div class="button-row">${invoice.status === "Confirmed" && paid < invoice.totalCents ? button("Record supplier payment", "pay-invoice") : ""}${(invoice.revision > 0 || invoice.hasDocument) && invoice.status !== "Cancelled" ? button("Cancel invoice", "cancel-invoice", "", "danger") : ""}</div><h3>${esc(t("Payments"))}</h3><p>${esc(t("Paid"))}: ${money(paid)} · ${esc(t("Balance"))}: ${invoice.status === "Confirmed" ? money(invoice.totalCents - paid) : "—"}</p>${table(["Date", "Amount", "Method", "Notes"], invoice.payments.map((p) => `<tr><td>${date(p.time)}</td><td>${money(p.amountCents)}</td><td>${esc(t(p.method))}</td><td>${esc(p.note)}</td></tr>`).join(""))}</section></div>`;
        calculateTotal();
        $("#purchase-form").oninput = () => {
            if (!edit) return;
            dirty = true;
            if ($("#purchase-reviewed"))
                $("#purchase-reviewed").checked = false;
            calculateTotal();
        };
        $("#purchase-reviewed")?.addEventListener("input", (e) => {
            e.stopPropagation();
        });
        $("#purchase-form").onsubmit = (e) => {
            e.preventDefault();
            run(async () => {
                await saveDraft();
                renderInvoice();
                message("Draft saved. Stock has not changed.");
            });
        };
        $("#purchase-lines").onchange = (e) => {
            if (e.target.dataset.line === "productId") {
                const p = products.find((p) => p.id === +e.target.value);
                if (p)
                    e.target
                        .closest("tr")
                        .querySelector("[data-line=description]").value =
                        p.name;
                dirty = true;
                $("#purchase-reviewed").checked = false;
            }
        };
    }
    function readLines() {
        if (invoice?.status !== "Draft") return invoice.lines;
        return $$("#purchase-lines tr").map((row) =>
            Object.fromEntries(
                [...row.querySelectorAll("[data-line]")].map((el) => [
                    el.dataset.line,
                    ["description", "batch", "expiryDate"].includes(
                        el.dataset.line,
                    )
                        ? el.value
                        : Number(el.value),
                ]),
            ),
        );
    }
    function readDraft() {
        const values = Object.fromEntries(new FormData($("#purchase-form")));
        return {
            id: invoice.id,
            revision: invoice.revision,
            supplierId: values.supplierId ? +values.supplierId : null,
            number: values.number,
            issueDate: values.issueDate,
            dueDate: values.dueDate,
            declaredTotal: +values.declaredTotal,
            notes: values.notes,
            lines: readLines(),
        };
    }
    function calculateTotal() {
        // Match the server's decimal, per-line rounding without binary float drift.
        const scaled = (value, digits) => {
            const [whole, fraction = ""] = String(value || 0).split(".");
            return /^\d+$/.test(whole) && /^\d*$/.test(fraction)
                ? BigInt(whole + fraction.padEnd(digits, "0").slice(0, digits)) : 0n;
        };
        const rounded = (value, divisor) => (value + divisor / 2n) / divisor;
        const total = Number(readLines().reduce((sum, l) => {
            const net = rounded(scaled(l.quantity, 3) * scaled(l.buyPrice, 4) *
                (10000n - scaled(l.discountPercent, 2)), 1000000000n);
            return sum + net + rounded(net * scaled(l.taxRate, 0), 100n);
        }, 0n));
        const declared =
            Number($("#purchase-form [name=declaredTotal]").value) * 100;
        $("#purchase-totals").textContent =
            `${t("Calculated total")}: ${money(total)} · ${t("Difference")}: ${money(total - Math.round(declared))}`;
        $("#purchase-totals").classList.toggle(
            "store-danger",
            total !== Math.round(declared),
        );
    }
    async function saveDraft(confirming = false) {
        if (confirming && !$("#purchase-form").reportValidity())
            throw Error(t("Complete the required fields."));
        const draft = readDraft();
        const id = await api("/store/purchases", draft);
        invoice = await api("/store/purchases/" + id);
        dirty = false;
    }
    function dialog(title, body) {
        modalDirty = false;
        $("#store-dialog-message").hidden = true;
        $("#store-message").hidden = true;
        $("#store-dialog-title").textContent = t(title);
        $("#store-dialog-body").innerHTML = body;
        if (!$("#store-dialog").open) $("#store-dialog").showModal();
        else $("#store-dialog-body").querySelector("input, select, button")?.focus();
    }
    function supplierDialog(id = 0) {
        const s = suppliers.find((s) => s.id === Number(id)) || {};
        dialog(
            "Supplier",
            `<form id="supplier-form"><div class="store-grid">${field("Name", "name", s.name, "text", 'required maxlength="240"')}${field("Business number", "businessNumber", s.businessNumber, "text", 'maxlength="80"')}${field("Contact", "contact", s.contact, "text", 'maxlength="240"')}${field("Address", "address", s.address, "text", 'maxlength="500"')}</div><button>${esc(t("Save"))}</button></form>`,
        );
        $("#supplier-form").onsubmit = (e) => {
            e.preventDefault();
            run(async () => {
                const saved = await api("/store/suppliers", {
                    id: Number(id),
                    ...Object.fromEntries(new FormData(e.target)),
                });
                await loadPurchases();
                $("#store-dialog").close();
                if (invoice) {
                    const select = $("#purchase-form [name=supplierId]");
                    select.innerHTML = suppliers
                        .map((s) => option(s.id, s.name, saved))
                        .join("");
                    dirty = true;
                    $("#purchase-reviewed").checked = false;
                } else renderSuppliers();
            });
        };
    }
    function productDialog() {
        dialog(
            "New product",
            `<form id="new-product-form"><div class="store-grid">${field("Name", "name", "", "text", 'required maxlength="240"')}${field("Barcode", "barcode", "", "text", 'required maxlength="80"')}${field("Selling price including VAT", "price", 0, "number", 'min="0" step="0.0001" required')}<label>${esc(t("Unit"))}<select name="unit">${codes.units.map((u) => option(u.code, window.PosI18n.content(u.name), "CP")).join("")}</select></label><label>${esc(t("Category"))}<select name="category">${codes.categories.map((c) => option(c.code, window.PosI18n.content(c.name), "TT")).join("")}</select></label><label>${esc(t("VAT"))}<select name="taxCode">${["A", "C", "D", "E"].map((c) => option(c, c + " · " + { A: 0, C: 0, D: 8, E: 18 }[c] + "%", "E")).join("")}</select></label></div><button>${esc(t("Save"))}</button></form>`,
        );
        $("#new-product-form").onsubmit = (e) => {
            e.preventDefault();
            run(async () => {
                const p = Object.fromEntries(new FormData(e.target));
                await api("/products", { ...p, price: +p.price, active: true });
                await loadCatalog();
                $$("[data-line=productId]").forEach(
                    (select) =>
                        (select.innerHTML = productOptions(select.value)),
                );
                $("#store-dialog").close();
                message("Product created. Select it on the invoice line.");
            });
        };
    }
    function renderSuppliers() {
        $("#store-view").innerHTML =
            `<div class="store-toolbar">${button("New supplier", "new-supplier")}</div>${table(["Name", "Business number", "Contact", "Address", ""], suppliers.map((s) => `<tr><td>${esc(s.name)}</td><td>${esc(s.businessNumber)}</td><td>${esc(s.contact)}</td><td>${esc(s.address)}</td><td>${button("Edit", "edit-supplier", s.id)}</td></tr>`).join(""))}`;
    }
    function renderStock() {
        $("#store-view").innerHTML =
            `<div class="store-metrics"><div><strong>${stock.filter((x) => x.tracked).length}</strong><small>${esc(t("Tracked products"))}</small></div><div><strong>${stock.filter((x) => x.lowStock).length}</strong><small>${esc(t("Low stock"))}</small></div><div><strong>${stock.filter((x) => x.expiring > 0).length}</strong><small>${esc(t("Expiring within 30 days"))}</small></div><div><strong>${stock.filter((x) => x.expired > 0).length}</strong><small>${esc(t("Expired stock"))}</small></div></div><div class="store-toolbar"><input id="stock-search" placeholder="${esc(t("Search product or barcode"))}"><select id="stock-filter">${["All", "Low stock", "Expiring within 30 days", "Expired stock", "Untracked"].map((x) => option(x, t(x), "All")).join("")}</select>${button("Refresh", "refresh-stock")}</div><p class="store-hint">${esc(t("Record opening stock before tracking an existing product. Tracked sales use the earliest expiry first and cannot sell expired or insufficient stock."))}</p><div id="stock-list"></div>`;
        filterStock();
        $("#stock-search").oninput = filterStock;
        $("#stock-filter").onchange = filterStock;
    }
    function filterStock() {
        const search = $("#stock-search").value.toLowerCase(),
            filter = $("#stock-filter").value;
        const rows = stock.filter(
            (p) =>
                `${p.name} ${p.barcode}`.toLowerCase().includes(search) &&
                (filter === "All" ||
                    (filter === "Low stock" && p.lowStock) ||
                    (filter === "Expiring within 30 days" && p.expiring > 0) ||
                    (filter === "Expired stock" && p.expired > 0) ||
                    (filter === "Untracked" && !p.tracked)),
        );
        $("#stock-list").innerHTML = table(
            [
                "Product",
                "Barcode",
                "Quantity",
                "Unit",
                "Low-stock level",
                "Expiring",
                "Expired",
                "",
            ],
            rows
                .map(
                    (p) =>
                        `<tr><td>${esc(window.PosI18n.content(p.name))}</td><td>${esc(p.barcode)}</td><td class="${p.lowStock ? "store-danger" : ""}">${p.tracked ? p.quantity : esc(t("Untracked"))}</td><td>${esc(p.unit)}</td><td>${p.lowStockLevel}</td><td>${p.expiring}</td><td class="${p.expired ? "store-danger" : ""}">${p.expired}</td><td>${button("Open", "open-stock", p.id)}</td></tr>`,
                )
                .join(""),
        );
    }
    function renderStockDetail() {
        const d = stockDetail,
            level = stock.find((x) => x.id === d.product.id);
        $("#store-view").innerHTML =
            `<div class="store-toolbar">${button("Back to stock", "refresh-stock")}<h2>${esc(window.PosI18n.content(d.product.name))}</h2>${button("Record stock count", "count-stock")}</div><p>${esc(t("Quantity"))}: <strong>${d.quantity}</strong> · ${esc(t("Unbatched"))}: ${d.unbatched}</p><form id="level-form" class="store-toolbar">${field("Low-stock level", "level", level?.lowStockLevel || 0, "number", `min="0" step="0.001" required ${d.tracked ? "" : "disabled"}`)}<button ${d.tracked ? "" : "disabled"}>${esc(t("Save"))}</button></form><h3>${esc(t("Batches and expiry dates"))}</h3>${table(["Batch", "Expiry date", "Remaining", "Buy price, excl. VAT"], d.batches.map((b) => `<tr><td>${esc(b.label || "#" + b.id)}</td><td>${esc(b.expiryDate || "—")}</td><td>${b.remaining}</td><td>€${Number(b.unitCost).toFixed(4)}</td></tr>`).join(""))}<h3>${esc(t("Supplier price history"))}</h3>${table(["Date", "Supplier", "Invoice", "Buy price, excl. VAT", "Quantity", "Status"], d.prices.map((p) => `<tr><td>${date(p.time)}</td><td>${esc(p.supplierName)}</td><td>${esc(p.number)}</td><td>€${Number(p.unitCost).toFixed(4)}</td><td>${p.quantity}</td><td>${esc(t(p.status))}</td></tr>`).join(""))}<h3>${esc(t("Stock movements"))}</h3>${table(["Date", "Movement", "Quantity", "Source", "Operator", "Reason"], d.movements.map((m) => `<tr><td>${date(m.time)}</td><td>${esc(t(m.kind))}</td><td>${m.quantity}</td><td>${esc(m.invoiceNumber ? t("Invoice") + " " + m.invoiceNumber : m.receiptId ? "#" + m.receiptId : t("Stock count"))}</td><td>${esc(m.actor)}</td><td>${esc(m.reason)}</td></tr>`).join(""))}`;
        $("#level-form").onsubmit = (e) => {
            e.preventDefault();
            run(async () => {
                await api("/store/stock/level", {
                    productId: d.product.id,
                    lowStockLevel: +new FormData(e.target).get("level"),
                });
                stock = await api("/store/stock");
                message("Saved.");
            });
        };
    }
    function countDialog() {
        const d = stockDetail,
            commandId = crypto.randomUUID();
        dialog(
            "Record stock count",
            `<form id="count-form"><p class="store-hint">${esc(t("Count one batch at a time. Use unbatched for opening stock without an expiry date. Enter the actual quantity, not the difference."))}</p><label>${esc(t("Batch"))}<select name="batchId">${option("", t("Unbatched"), "")}${d.batches.map((b) => option(b.id, (b.label || "#" + b.id) + " · " + (b.expiryDate || "—"), "")).join("")}</select></label><p id="count-expected"></p>${field("Actual quantity", "countedQuantity", d.unbatched, "number", 'min="0" step="0.001" required')}${field("Reason", "reason", "", "text", 'required minlength="3" maxlength="500"')}<button>${esc(t("Save count"))}</button></form>`,
        );
        const expected = () => {
            const id = +$("#count-form [name=batchId]").value;
            return id
                ? d.batches.find((b) => b.id === id).remaining
                : d.unbatched;
        };
        const update = () => {
            $("#count-expected").textContent =
                t("Recorded quantity") + ": " + expected();
            $("#count-form [name=countedQuantity]").value = expected();
        };
        $("#count-form [name=batchId]").onchange = update;
        update();
        $("#count-form").onsubmit = (e) => {
            e.preventDefault();
            run(async () => {
                const v = Object.fromEntries(new FormData(e.target));
                await api("/store/stock/count", {
                    commandId,
                    productId: d.product.id,
                    batchId: v.batchId ? +v.batchId : null,
                    expectedQuantity: expected(),
                    countedQuantity: +v.countedQuantity,
                    reason: v.reason,
                });
                $("#store-dialog").close();
                stock = await api("/store/stock");
                stockDetail = await api("/store/stock/" + d.product.id);
                renderStockDetail();
                message("Stock count saved.");
            });
        };
    }
    function renderShifts() {
        const own = shifts.find(
            (x) => x.operatorId === session.id && !x.closedUnix,
        );
        $("#store-view").innerHTML =
            `<p class="store-hint">${esc(t("Open your shift before taking payments. Each cashier has a separate cash balance. Cash sales and refunds are recorded once; card payments are excluded. Sales made without an open shift are not included."))}</p><div class="store-toolbar">${own ? button("Open my shift", "open-shift", own.id) : button("Start shift", "start-shift")}${button("Refresh", "refresh-shifts")}</div>${table(["Operator", "Opened", "Closed", "Opening cash", "Expected cash", "Counted cash", "Difference", ""], shifts.map((s) => `<tr><td>${esc(s.operatorName)}</td><td>${date(s.openedUnix)}</td><td>${s.closedUnix ? date(s.closedUnix) : esc(t("Open"))}</td><td>${money(s.openingCents)}</td><td>${money(s.expectedCents)}</td><td>${s.countedCents == null ? "—" : money(s.countedCents)}</td><td>${s.countedCents == null ? "—" : money(s.countedCents - s.expectedCents)}</td><td>${button("Open", "open-shift", s.id)}</td></tr>`).join(""))}`;
    }
    function shiftDialog(id) {
        const s = shifts.find((x) => x.id === id);
        dialog(
            "Cashier shift",
            `<p>${esc(s.operatorName)} · ${esc(t("Expected cash"))}: <strong>${money(s.expectedCents)}</strong></p>${s.closedUnix ? `<p>${esc(t("Counted cash"))}: ${money(s.countedCents)} · ${esc(t("Difference"))}: ${money(s.countedCents - s.expectedCents)}</p><p>${esc(s.note)}</p>` : `<div class="button-row">${button("Cash in / out", "shift-cash", s.id)}${button("Close shift", "close-shift", s.id)}</div>`}${table(["Date", "Movement", "Amount", "Receipt", "Notes"], s.entries.map((e) => `<tr><td>${date(e.time)}</td><td>${esc(t(e.kind))}</td><td>${money(e.amountCents)}</td><td>${esc(e.receiptId ? "#" + e.receiptId : "—")}</td><td>${esc(e.note)}</td></tr>`).join(""))}`,
        );
    }
    function simpleForm(title, body, submit) {
        dialog(
            title,
            `<form id="action-form">${body}<div class="button-row"><button>${esc(t("Save"))}</button></div></form>`,
        );
        $("#action-form").onsubmit = (e) => {
            e.preventDefault();
            const values = Object.fromEntries(new FormData(e.target));
            run(() => submit(values));
        };
    }
    async function reloadShifts() {
        shifts = await api("/shifts/");
        $("#store-dialog").close();
        renderShifts();
    }
    async function action(name, id, target) {
        if (name === "upload") {
            $("#invoice-file").value = "";
            return $("#invoice-file").click();
        }
        if (name === "new-invoice") {
            if (discard()) newInvoice();
            return;
        }
        if (name === "back-purchases") return selectTab("purchases");
        if (name === "open-invoice") return openInvoice(id);
        if (name === "new-supplier" || name === "edit-supplier")
            return supplierDialog(id || 0);
        if (name === "new-product") return productDialog();
        if (name === "read-invoice") {
            if (!confirm(t("Read the original again? This replaces the suggested lines and any unsaved edits. Stock will not change."))) return;
            message("Reading invoice…");
            const result = await api(`/store/purchases/${invoice.id}/read`, {
                revision: invoice.revision,
                reviewed: true,
            });
            if (result.changed !== false) {
                dirty = false;
                await openInvoice(invoice.id);
            }
            message(result.warning);
            return;
        }
        if (name === "add-line") {
            $("#purchase-lines").insertAdjacentHTML("beforeend", lineRow());
            dirty = true;
            $("#purchase-reviewed").checked = false;
            calculateTotal();
            return;
        }
        if (name === "remove-line") {
            target.closest("tr").remove();
            dirty = true;
            $("#purchase-reviewed").checked = false;
            calculateTotal();
            return;
        }
        if (name === "confirm-purchase") {
            if (!$("#purchase-reviewed").checked)
                throw Error(
                    t(
                        "Review the invoice and received goods before confirming.",
                    ),
                );
            await saveDraft(true);
            try {
                await api(`/store/purchases/${invoice.id}/confirm`, {
                    revision: invoice.revision,
                    reviewed: true,
                });
                await openInvoice(invoice.id);
                message("Invoice confirmed. Stock updated.");
            } catch (e) {
                // Confirmation can commit even when its response is lost.
                // Read the saved state before offering another confirmation.
                const saved = await api("/store/purchases/" + invoice.id).catch(() => null);
                if (saved) invoice = saved;
                renderInvoice();
                if (saved?.status === "Confirmed") {
                    message("Invoice confirmed. Stock updated.");
                    return;
                }
                throw e;
            }
            return;
        }
        if (name === "cancel-invoice")
            return simpleForm(
                "Cancel invoice",
                field(
                    "Reason",
                    "reason",
                    "",
                    "text",
                    'required minlength="3" maxlength="500"',
                ),
                async (v) => {
                    await api(`/store/purchases/${invoice.id}/cancel`, {
                        revision: invoice.revision,
                        reason: v.reason,
                    });
                    $("#store-dialog").close();
                    dirty = false;
                    await openInvoice(invoice.id);
                },
            );
        if (name === "pay-invoice") {
            const commandId = crypto.randomUUID();
            return simpleForm(
                "Record supplier payment",
                `<p class="store-hint">${esc(t("This records a supplier payment. If cash came from your till, also record Cash out in your shift."))}</p>${field("Amount", "amount", "", "number", 'required min="0.01" step="0.01"')}<label>${esc(t("Method"))}<select name="method">${["BankTransfer", "Cash", "Other"].map((x) => option(x, t(x), "BankTransfer")).join("")}</select></label>${field("Notes", "note", "", "text", 'maxlength="500"')}`,
                async (v) => {
                    await api(`/store/purchases/${invoice.id}/payments`, {
                        commandId,
                        amount: +v.amount,
                        method: v.method,
                        note: v.note,
                    });
                    $("#store-dialog").close();
                    await openInvoice(invoice.id);
                },
            );
        }
        if (name === "refresh-stock") return selectTab("stock");
        if (name === "open-stock") {
            stockDetail = await api("/store/stock/" + id);
            renderStockDetail();
            return;
        }
        if (name === "count-stock") return countDialog();
        if (name === "refresh-shifts") return selectTab("shifts");
        if (name === "open-shift") {
            shifts = await api("/shifts/");
            return shiftDialog(id);
        }
        if (name === "start-shift") {
            const commandId = crypto.randomUUID();
            return simpleForm(
                "Start shift",
                field(
                    "Opening cash",
                    "openingCash",
                    0,
                    "number",
                    'required min="0" step="0.01"',
                ),
                async (v) => {
                    await api("/shifts/open", {
                        commandId,
                        openingCash: +v.openingCash,
                    });
                    await reloadShifts();
                },
            );
        }
        if (name === "close-shift") {
            shifts = await api("/shifts/");
            const shift = shifts.find((s) => s.id === id);
            if (!shift || shift.closedUnix) throw Error(t("This shift is closed."));
            return simpleForm(
                "Close shift",
                `<p>${esc(t("Expected cash"))}: <strong>${money(shift.expectedCents)}</strong></p>` + field(
                    "Counted cash",
                    "countedCash",
                    "",
                    "number",
                    'required min="0" step="0.01"',
                ) +
                    field(
                        "Explain any difference",
                        "note",
                        "",
                        "text",
                        'maxlength="500"',
                    ),
                async (v) => {
                    await api(`/shifts/${id}/close`, {
                        countedCash: +v.countedCash,
                        note: v.note,
                        expectedCents: shift.expectedCents,
                    });
                    await reloadShifts();
                },
            );
        }
        if (name === "shift-cash") {
            const commandId = crypto.randomUUID();
            return simpleForm(
                "Cash in / out",
                `<label>${esc(t("Movement"))}<select name="kind">${option("CashIn", t("CashIn"), "CashIn")}${option("CashOut", t("CashOut"), "CashIn")}</select></label>${field("Amount", "amount", "", "number", 'required min="0.01" step="0.01"')}${field("Reason", "note", "", "text", 'required minlength="3" maxlength="500"')}`,
                async (v) => {
                    await api(`/shifts/${id}/cash`, {
                        commandId,
                        amount: +v.amount,
                        kind: v.kind,
                        note: v.note,
                    });
                    await reloadShifts();
                },
            );
        }
    }
    document.addEventListener("click", (e) => {
        const b = e.target.closest("[data-act]");
        if (b) run(() => action(b.dataset.act, b.dataset.id, b));
        const nav = e.target.closest("[data-tab]");
        if (nav) run(() => selectTab(nav.dataset.tab));
    });
    $("#store-dialog-close").onclick = () => {
        if (!busy && (!modalDirty || confirm(t("Discard unsaved changes?")))) $("#store-dialog").close();
    };
    $("#store-dialog").addEventListener("input", () => { modalDirty = true; });
    $("#store-dialog").addEventListener("close", () => { modalDirty = false; });
    $("#store-dialog").addEventListener("cancel", (e) => {
        if (busy || (modalDirty && !confirm(t("Discard unsaved changes?")))) e.preventDefault();
    });
    document.addEventListener("keydown", (e) => {
        if (busy && e.target.closest("#store-view, #store-dialog")) e.preventDefault();
    }, true);
    window.addEventListener("beforeunload", (e) => {
        if (dirty || modalDirty) {
            e.preventDefault();
            e.returnValue = "";
        }
    });
    document.addEventListener("pos-language-changed", () => {
        if (invoice && invoice.status === "Draft") {
            const draft = readDraft();
            invoice = {
                ...invoice,
                ...draft,
                declaredTotalCents: Math.round(draft.declaredTotal * 100),
            };
        }
        render();
    });
    run(async () => {
        session = await api("/session");
        if (session.role === "Manager") {
            await loadCatalog();
            await selectTab("purchases");
        } else await selectTab("shifts");
    });
})();
