# Thesis POS

A local Windows point-of-sale application for a bachelor thesis presentation. The interface uses a persistent touch catalog and live ticket, slide-over tools, PIN cashier switching, and a separate manager dashboard.

## Run locally

Requires Windows and the .NET SDK pinned in `global.json`.

```powershell
dotnet restore ThesisPos.slnx --locked-mode
dotnet build ThesisPos.slnx --no-restore
dotnet run --project src/ThesisPos -- --Leva:Mode=Simulation --Leva:DataRoot=.data/thesis
```

Open http://127.0.0.1:5187. The initial administrator password is written to the selected data root under `Simulation/initial-login.txt`. Use the PIN setup link on the login screen to enroll a six-digit PIN, then use the demonstration setup button to populate an empty simulation catalog. Never use real payment or customer information in the presentation.

## Interface

- The catalog stays in a stable order, with category colors and 48px or larger touch controls. Search accepts a product name or its barcode/SKU identifier; Enter adds an exact barcode match.
- The ticket scrolls independently. Totals and Pay stay visible. Tap an item name for quantity and manager-only line adjustments.
- Drawers contain discounts, payment allocation, sale options, recent sales, and cashier selection. Switching cashiers uses the existing PIN authentication endpoint and requires an empty ticket, so an unfinished sale is not silently discarded.
- Customer lookup shows an explicit unavailable state: this backend has no customer directory or customer association on a sale.
- Split payments use the existing `Leva:Features:SplitPaymentsEnabled` setting and remain disabled by default. When enabled, the payment drawer supports multiple tenders on one receipt; it does not create separate fiscal bills.
- The sync badge reflects the existing server delivery queue, offline state, and loss of server connectivity. It does not add browser-side offline checkout.
- Manager reports show actual totals, tax and tender breakdowns, receipt rows, date/operator filters, and the existing CSV/PDF exports.
- F2 focuses product search, F8 issues the current sale, F9 reprints the latest sale, and Escape closes a drawer.
- Albanian and Serbian remain supported, including the new interface controls.

## Verification

```powershell
dotnet run --project tests/ThesisPos.Checks --no-build
```

The deterministic checks cover fiscal calculations, authorization, issuance, recovery, printing, and other existing workflows. The UI smoke checks in `scripts/ui-smoke.cjs` use an isolated simulation instance; see the script header for execution details.

## Scope and compatibility

API routes, payloads, fiscal calculations, feature defaults, signed records, and database schema are unchanged. Source projects, presentation branding, exports, and packaging are named Thesis POS. The copied product manuals, submission PDFs, certification application materials, and their generators have been removed.

A small number of internal configuration, encryption, cookie, and pending-checkout identifiers retain their original values for compatibility with existing data and interrupted requests. These are not displayed as branding. Do not rename these persisted identifiers or delete the original data folder to perform a visual rebrand. For an isolated thesis presentation, explicitly select a separate data root as shown above.

The application retains its existing Simulation/Test restrictions. Third-party notices and upstream protocol references remain under `THIRD-PARTY-NOTICES.md`, `docs/licenses`, and `reference`.
