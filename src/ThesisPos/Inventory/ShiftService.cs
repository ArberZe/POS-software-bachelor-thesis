using Microsoft.EntityFrameworkCore;
using ThesisPos.Domain;
using ThesisPos.Infrastructure;

namespace ThesisPos.Inventory;

public sealed class ShiftService(IDbContextFactory<FiscalDb> factory, Administration admin, IFiscalClock clock)
{
    public async Task<object> List(int operatorId, bool manager)
    {
        await using var db = await factory.CreateDbContextAsync();
        var shifts = await db.CashShifts.AsNoTracking().Where(x => manager || x.OperatorId == operatorId)
            .OrderBy(x => x.ClosedUnix != null).ThenByDescending(x => x.OpenedUnix).Take(100).ToListAsync();
        var ids = shifts.Select(x => x.Id).ToList();
        var entries = await db.CashEntries.AsNoTracking().Where(x => ids.Contains(x.ShiftId)).OrderByDescending(x => x.Time).ToListAsync();
        var names = await db.Operators.ToDictionaryAsync(x => x.Id, x => x.Name);
        return shifts.Select(x => new
        {
            x.Id,
            x.OperatorId,
            operatorName = names.GetValueOrDefault(x.OperatorId),
            x.OpenedUnix,
            x.ClosedUnix,
            x.OpeningCents,
            expectedCents = x.ExpectedCents ?? x.OpeningCents + entries.Where(e => e.ShiftId == x.Id).Sum(e => e.AmountCents),
            x.CountedCents,
            x.Note,
            entries = entries.Where(e => e.ShiftId == x.Id)
        }).ToList();
    }

    public Task<string> Open(OpenShiftRequest request, int operatorId, string actor) => admin.Write(actor, "CashShiftOpened", request, async db =>
    {
        InventoryService.Command(request.CommandId);
        var opening = InventoryService.Money(request.OpeningCash);
        if (await db.CashShifts.FindAsync(request.CommandId) is { } old)
        {
            if (old.OperatorId != operatorId || old.OpeningCents != opening)
                throw new RuleException("This action was already saved with different details.");
            return old.Id;
        }
        if (await db.CashShifts.AnyAsync(x => x.OperatorId == operatorId && x.ClosedUnix == null))
            throw new RuleException("You already have an open shift.");
        db.CashShifts.Add(new()
        {
            Id = request.CommandId,
            OperatorId = operatorId,
            OpeningCents = opening,
            OpenedUnix = clock.UtcNow.ToUnixTimeSeconds()
        });
        return request.CommandId;
    });

    public Task<bool> Close(string id, CloseShiftRequest request, int operatorId, bool manager, string actor) => admin.Write(actor, "CashShiftClosed", new
    {
        id,
        request
    }, async db =>
    {
        var counted = InventoryService.Money(request.CountedCash);
        InventoryService.Text(request.Note, 0, 500);
        var shift = await Access(db, id, operatorId, manager);
        if (shift.ClosedUnix != null)
        {
            if (shift.CountedCents != counted || shift.Note != request.Note)
                throw new RuleException("This shift is already closed with different details.");
            return true;
        }
        var expected = shift.OpeningCents + await db.CashEntries.Where(x => x.ShiftId == id).SumAsync(x => x.AmountCents);
        if (request.ExpectedCents != null && request.ExpectedCents != expected)
            throw new RuleException("The cash balance changed. Reopen the shift and count again before closing.");
        if (expected != counted && request.Note.Trim().Length < 3)
            throw new RuleException("Explain the cash difference before closing.");
        shift.ExpectedCents = expected;
        shift.CountedCents = counted;
        shift.Note = request.Note;
        shift.ClosedUnix = clock.UtcNow.ToUnixTimeSeconds();
        return true;
    });

    public Task<bool> MoveCash(string id, CashEntryRequest request, int operatorId, bool manager, string actor) => admin.Write(actor, "CashMovementRecorded", new
    {
        id,
        request
    }, async db =>
    {
        InventoryService.Command(request.CommandId);
        InventoryService.Text(request.Note, 3, 500);
        var amount = InventoryService.Money(request.Amount);
        if (amount == 0 || request.Kind is not ("CashIn" or "CashOut"))
            throw new RuleException("Choose cash in or cash out and enter an amount.");
        if (request.Kind == "CashOut")
            amount = -amount;
        var shift = await Access(db, id, operatorId, manager);
        if (await db.CashEntries.FindAsync(request.CommandId) is { } old)
        {
            if (old.ShiftId != id || old.AmountCents != amount || old.Note != request.Note || old.Kind != request.Kind)
                throw new RuleException("This action was already saved with different details.");
            return true;
        }
        if (shift.ClosedUnix != null)
            throw new RuleException("This shift is closed.");
        var available = shift.OpeningCents + await db.CashEntries.Where(x => x.ShiftId == id).SumAsync(x => x.AmountCents);
        if (available + amount < 0)
            throw new RuleException("Cash out exceeds the expected cash in this shift.");
        db.CashEntries.Add(new()
        {
            Id = request.CommandId,
            ShiftId = id,
            AmountCents = amount,
            Kind = request.Kind,
            Note = request.Note,
            Time = clock.UtcNow.ToUnixTimeSeconds()
        });
        return true;
    });

    private static async Task<CashShift> Access(FiscalDb db, string id, int operatorId, bool manager)
    {
        var shift = await db.CashShifts.FindAsync(id) ?? throw new RuleException("Shift not found.");
        if (!manager && shift.OperatorId != operatorId)
            throw new RuleException("You can only manage your own shift.");
        return shift;
    }

    public static async Task RecordReceipt(FiscalDb db, Receipt receipt, List<Tender> payments)
    {
        var cash = payments.Where(x => x.Method == "Cash").Sum(x => Calculations.Cents(x.Applied));
        if (cash == 0)
            return;
        var shift = await db.CashShifts.SingleOrDefaultAsync(x => x.OperatorId == receipt.OperatorId && x.ClosedUnix == null);
        if (shift == null)
            return; // Existing sales remain available; shift tracking starts when the cashier opens a shift.
        db.CashEntries.Add(new()
        {
            Id = "receipt:" + receipt.Id,
            ShiftId = shift.Id,
            ReceiptId = receipt.Id,
            AmountCents = receipt.Type == 1 ? cash : -cash,
            Kind = receipt.Type == 1 ? "Sale" : "Refund",
            Time = receipt.IssuedUnix
        });
    }
}
