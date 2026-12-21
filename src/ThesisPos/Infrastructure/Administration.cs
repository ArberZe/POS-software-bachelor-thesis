using ThesisPos.Catalog;
using ThesisPos.Domain;
using ThesisPos.Fiscal;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ThesisPos.Infrastructure;

public sealed class Administration(
    IDbContextFactory<FiscalDb> factory,
    WriteGate gate,
    AuditTrail audit,
    RuntimeOptions runtime,
    OfficialCodes codes,
    IFiscalClock clock)
{
    public async Task<T> Write<T>(string actor, string action, object detail, Func<FiscalDb, Task<T>> change)
    {
        await gate.Mutex.WaitAsync();
        try
        {
            await using var db = await factory.CreateDbContextAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            var result = await change(db);
            await audit.Add(db, actor, action, Json.Write(detail));
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return result;
        }
        finally
        {
            gate.Mutex.Release();
        }
    }

    public Task<bool> Log(string actor, string action, object detail) =>
        Write(actor, action, detail, _ => Task.FromResult(true));

    public Task<bool> Configure(MerchantConfig c, string actor) =>
        Write(actor, "ConfigurationChanged", c, async db =>
        {
            c.Validate();
            var old = await db.Merchant();
            if (old != null && await db.Receipts.AnyAsync() && (old.Nui != c.Nui ||
                old.BranchId != c.BranchId ||
                old.PosId != c.PosId ||
                old.ApplicationId != c.ApplicationId))
            {
                throw new RuleException("Issued installation identity cannot be changed. Use the documented device-replacement process.");
            }

            await db.Put("merchant", Json.Write(c));
            await db.Put("configEffectiveUnix", clock.UtcNow.ToUnixTimeSeconds().ToString());
            return true;
        });

    public Task<int> Product(Product p, string actor) =>
        Write(actor, "ProductChanged", p, async db =>
        {
            if (string.IsNullOrWhiteSpace(p.Name) ||
                p.Name.Length > 240 ||
                string.IsNullOrWhiteSpace(p.Barcode) ||
                p.Barcode.Length > 80 ||
                p.Price < 0 ||
                decimal.Round(p.Price, 4) != p.Price ||
                !codes.Units.Any(x => x.Code == p.Unit) ||
                !codes.Categories.Any(x => x.Code == p.Category))
            {
                throw new RuleException("Invalid product name/barcode/price/unit/category.");
            }

            _ = Calculations.Rate(p.TaxCode);
            if (await db.Products.AnyAsync(x => x.Id != p.Id && x.Barcode == p.Barcode))
            {
                throw new RuleException("Barcode already exists.");
            }

            if (p.Id == 0)
            {
                db.Products.Add(p);
            }
            else
            {
                var old = await db.Products.FindAsync(p.Id) ?? throw new RuleException("Product not found.");
                db.Entry(old).CurrentValues.SetValues(p);
            }

            await db.SaveChangesAsync();
            return p.Id;
        });

    internal static MerchantConfig SimulationMerchant() => new MerchantConfig
            {
                LegalName = "BIZNES DEMONSTRUES — JO FISKAL",
                TradeName = "Dyqani demonstrues",
                Nui = "1",
                BranchId = "001",
                PosId = "01",
                ApplicationId = "1",
                Address = "Adresë demonstrimi",
                BranchAddress = "Prishtinë — vetëm simulim",
                VatRegistered = true,
                VatNumber = "SIMULATION",
                DeveloperName = "Identiteti i aplikuesit në pritje",
                MaintainerName = "Mirëmbajtësi në pritje"
            };

    public Task<bool> Seed(string actor) =>
        Write(actor, "SimulationFixturesCreated", new { mode = runtime.Mode }, async db =>
        {
            if (!runtime.Simulation)
            {
                throw new RuleException("Fixtures are allowed only in Simulation.");
            }

            if (await db.Receipts.AnyAsync() ||
                await db.Products.AnyAsync())
            {
                throw new RuleException("Fixtures require an empty simulation catalog.");
            }

            await db.Put("merchant", Json.Write(SimulationMerchant()));
            db.Products.AddRange(new Product
            {
                Barcode = "1001",
                Name = "Artikull prove €1.00",
                Price = 1m,
                Unit = "CP",
                Category = "TT",
                TaxCode = "E"
            }, new Product
            {
                Barcode = "1002",
                Name = "Bukë",
                Price = .60m,
                Unit = "CP",
                Category = "AU",
                TaxCode = "D"
            }, new Product
            {
                Barcode = "1003",
                Name = "Mollë",
                Price = 1.25m,
                Unit = "KGN",
                Category = "PP",
                TaxCode = "D"
            }, new Product
            {
                Barcode = "1004",
                Name = "Artikull me normë zero",
                Price = 2m,
                Unit = "CP",
                Category = "TT",
                TaxCode = "C"
            }, new Product
            {
                Barcode = "1005",
                Name = "Artikull i përjashtuar",
                Price = 3m,
                Unit = "CP",
                Category = "TT",
                TaxCode = "A"
            });
            return true;
        });

    public Task<int> User(string username, string name, string role, string password, string actor) =>
        Write(actor, "OperatorCreated", new { username, name, role }, async db =>
        {
            username = username.Trim().ToLowerInvariant();
            if (username.Length < 3 ||
                username.Length > 50 ||
                string.IsNullOrWhiteSpace(name) ||
                name.Length > 100 ||
                role is not ("Cashier" or "Manager" or "Maintenance") ||
                password.Length < 12 ||
                password.Length > 200)
            {
                throw new RuleException("Use a unique username, name, role and password of 12–200 characters.");
            }

            if (await db.Operators.AnyAsync(x => x.Username == username))
            {
                throw new RuleException("Username already exists.");
            }

            var user = new Operator
            {
                Username = username,
                Name = name,
                Role = role
            };
            user.PasswordHash = new PasswordHasher<Operator>().HashPassword(user, password);
            db.Operators.Add(user);
            await db.SaveChangesAsync();
            return user.Id;
        });

    public Task<bool> SetOffline(bool offline, string actor) =>
        Write(actor, "ConnectivityModeChanged", new { offline }, async db =>
        {
            await SetConnectivity(db, offline);
            return true;
        });

    // Called inside the caller's audited transaction, including mock scenario changes.
    internal async Task SetConnectivity(FiscalDb db, bool offline)
    {
        await db.Put("forceOffline", offline.ToString().ToLowerInvariant());
        if (offline && await db.Value("outageStart") == null)
        {
            await db.Put("outageStart", clock.UtcNow.ToUnixTimeSeconds().ToString());
        }
        if (!offline && !await db.Deliveries.AnyAsync(x => x.State != "Accepted" && x.State != "Simulated"))
        {
            var outage = await db.Settings.FindAsync("outageStart");
            if (outage != null) db.Settings.Remove(outage);
        }
    }

    public Task<int> UserWithPin(string username, string name, string role, string pin, string actor) =>
        Write(actor, "OperatorCreated", new { username, name, role, credential = "PIN" }, async db =>
        {
            username = username.Trim().ToLowerInvariant(); name = name.Trim();
            if (username.Length is < 3 or > 50 || name.Length is < 1 or > 100 || role is not ("Cashier" or "Manager" or "Maintenance")) throw new RuleException("invalidStaffDetails");
            if (await db.Operators.AnyAsync(x => x.Username == username)) throw new RuleException("Username already exists.");
            var user = new Operator { Username = username, Name = name, Role = role };
            Security.OperatorAccess.SetPin(user, pin);
            db.Operators.Add(user); await db.SaveChangesAsync(); return user.Id;
        });

    public Task<bool> ResetPin(int id, string pin, string actor) => Write(actor, "OperatorPinReset", new { id }, async db =>
    {
        var user = await db.Operators.FindAsync(id) ?? throw new RuleException("Operator missing.");
        Security.OperatorAccess.SetPin(user, pin); return true;
    });

    public Task<bool> Resolve(long id, string decision, string evidence, string actor) =>
        Write(actor, "TransmissionReconciliation", new { id, decision, evidence }, async db =>
        {
            if (evidence.Trim().Length < 10 ||
                evidence.Length > 2000)
            {
                throw new RuleException("Record the official support/verification evidence and reason.");
            }

            var job = await db.Deliveries.FindAsync(id) ?? throw new RuleException("Receipt missing.");
            if (runtime.Simulation && job.Response.Contains("MOCK ATK:", StringComparison.Ordinal))
            {
                throw new RuleException("Use the simulation controls to check the mock results before retrying.");
            }
            if (job.State is not ("Ambiguous" or "Rejected" or "Pending"))
            {
                throw new RuleException("Receipt cannot be retried in its present state.");
            }

            if (decision != "RetrySamePayload")
            {
                throw new RuleException("Only a documented same-payload retry is supported. This screen cannot fabricate ATK acceptance.");
            }

            await audit.Add(db, actor, "TransmissionRetryAuthorized", Json.Write(new
            {
                id,
                previousState = job.State,
                previousResponse = job.Response,
                evidence
            }));
            job.State = "Pending";
            job.NextAttemptUnix = 0;
            return true;
        });

    public Task<string> CreateOrder(string kind, string description, decimal amount, string tax, string actor) =>
        Write(actor, "OrderCreated", new { kind, description, amount, tax }, async db =>
        {
            if (!runtime.Simulation)
            {
                throw new RuleException("Advance and deferred treatment require ATK confirmation before enabling in TEST.");
            }

            if (kind is not ("Advance" or "Deferred") ||
                string.IsNullOrWhiteSpace(description) ||
                description.Length > 240 ||
                amount <= 0 ||
                decimal.Round(amount, 2) != amount)
            {
                throw new RuleException("Invalid order.");
            }

            _ = Calculations.Rate(tax);
            var config = await db.Merchant() ?? throw new RuleException("Configure the merchant first.");
            var id = Guid.NewGuid().ToString("N");
            db.Orders.Add(new OrderRecord
            {
                Id = id,
                Kind = kind,
                Description = description,
                ContractCents = Calculations.Cents(amount),
                TaxCode = tax,
                CreatedConfig = Json.Write(config)
            });
            return id;
        });

    public Task<bool> Collect(string commandId, string orderId, decimal amount, string method, int operatorId, string actor) =>
        Write(actor, "DeferredCollection", new { commandId, orderId, amount, method }, async db =>
        {
            if (!Guid.TryParse(commandId, out _))
            {
                throw new RuleException("Command UUID required.");
            }

            var old = await db.Collections.SingleOrDefaultAsync(x => x.CommandId == commandId);
            if (old != null)
            {
                if (old.OrderId != orderId ||
                    old.AmountCents != Calculations.Cents(amount) ||
                    old.Payment != method ||
                    old.OperatorId != operatorId)
                {
                    throw new RuleException("Command mismatch.");
                }

                return true;
            }

            var order = await db.Orders.FindAsync(orderId) ?? throw new RuleException("Order missing.");
            if (order.Kind != "Deferred" ||
                !await db.Receipts.AnyAsync(x => x.OrderId == orderId))
            {
                throw new RuleException("Issue the deferred supply receipt first.");
            }

            var paid = await db.Collections.Where(x => x.OrderId == orderId).SumAsync(x => x.AmountCents);
            if (amount <= 0 ||
                Calculations.Cents(amount) + paid > order.ContractCents)
            {
                throw new RuleException("Collection exceeds receivable.");
            }
            Calculations.ValidatePayments([new(method, amount, amount)], Calculations.Cents(amount));
            db.Collections.Add(new Collection
            {
                CommandId = commandId,
                OrderId = orderId,
                AmountCents = Calculations.Cents(amount),
                Payment = method,
                OperatorId = operatorId,
                Time = clock.UtcNow.ToUnixTimeSeconds()
            });
            if (method == "Cash")
            {
                var shift = await db.CashShifts.SingleOrDefaultAsync(x => x.OperatorId == operatorId && x.ClosedUnix == null);
                if (shift != null) db.CashEntries.Add(new() { Id = "collection:" + commandId, ShiftId = shift.Id,
                    AmountCents = Calculations.Cents(amount), Kind = "Collection", Note = orderId, Time = clock.UtcNow.ToUnixTimeSeconds() });
            }
            return true;
        });
}
