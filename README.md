# Thesis POS

A Windows-based point-of-sale application for a bachelor thesis on **issuing and safely storing receipts without internet, then synchronizing them with Kosovo's Tax Administration (ATK)**.

Built with **ASP.NET Core / .NET 10, Razor Pages, JavaScript, and SQLite**. The server and database run locally; the browser provides the interface.

## How offline receipts work

1. **Save first:** the receipt and its delivery queue entry are saved in one database transaction: both commit, or neither does. Stock and cash changes commit with the receipt, so sending retries do not apply them twice.
2. **Keep the queue on disk:** delivery status, attempt count, and next retry time survive application restarts.
3. **Send in order:** a background worker checks eligible work approximately every **5 seconds**. It sends one receipt at a time and continues immediately after a successful delivery.
4. **Retry safely:** failures known to occur before delivery use exponential backoff with random jitter: **5–10, 10–20, 20–40, 40–80, 80–160, then 150–300 seconds**. There is no fixed attempt limit.
5. **Handle uncertainty:** a timeout may mean ATK saved the receipt but its reply was lost. Uncertain or rejected receipts block the queue for review rather than being blindly resent. Interrupted sends also require recovery handling.

| Delivery status | Meaning |
|---|---|
| `Pending` | Waiting to send or retry |
| `Sending` | Attempt in progress |
| `Accepted` | Valid acceptance received from ATK TEST |
| `Simulated` | Completed locally in simulation, not official acceptance |
| `Rejected` | Explicit rejection requiring review |
| `Ambiguous` | Acceptance unknown; verification required |

See [Issuance.cs](src/ThesisPos/Fiscal/Issuance.cs), [DeliveryQueue.cs](src/ThesisPos/Fiscal/DeliveryQueue.cs), and [AtkTransport.cs](src/ThesisPos/Fiscal/AtkTransport.cs).

## Demonstrate the thesis

Sign in as a **Manager** and open **ATK simulator** (`/Demo`). The screen shows queued receipts, attempts, retry countdowns, responses, and audit events.

- **POS offline:** create sales and watch the local queue grow. **ATK accepts receipts** resumes delivery.
- **Cannot reach ATK:** demonstrate safe retries and increasing delays.
- **ATK rejects receipts:** demonstrate a blocked queue requiring review.
- **Confirmation lost:** the mock stores acceptance but returns no confirmation. **Check receipt and continue** verifies that stored result without sending again.

The mock never contacts ATK. Its result checks read local data, even while simulated offline; rejection recovery is simplified. These are demonstration controls, not verified ATK recovery procedures.

## Current boundaries

- Turning off Wi-Fi still allows local checkout. Browser DevTools' Offline mode can also block the local API; browser-only offline checkout is not implemented.
- Manual offline mode pauses sending. Real retryable failures resume on the next scheduled attempt; immediate network-reconnection detection is not implemented.
- ATK duplicate-handling and status-lookup guarantees remain unconfirmed. The project does not claim end-to-end exactly-once delivery or production approval.
- Encrypted backups include the database and recovery secrets. Restore blocks new receipts; the complete reconciliation and unlock workflow is not implemented.

## Run locally

Requires Windows and a .NET 10-capable SDK.

```powershell
cd src/ThesisPos
dotnet build
dotnet run
```

Open **http://127.0.0.1:5187**. Stop with **Ctrl+C**. After code changes, stop and run again.

The default mode is **Simulation**. Initial credentials are in `.data/thesis/Simulation/initial-login.txt` relative to the application directory; enroll a six-digit PIN on the login screen. Settings are in [appsettings.json](src/ThesisPos/appsettings.json); Simulation and Test use separate data folders.

Other features include role-based access, supplier invoice OCR and review, stock management, cashier shifts, reports, and Albanian/English interfaces. OCR suggestions require manual verification.

Third-party notices: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
