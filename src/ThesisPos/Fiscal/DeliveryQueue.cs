using ThesisPos.Domain;
using ThesisPos.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ThesisPos.Fiscal;

public sealed class DeliveryQueue(IDbContextFactory<FiscalDb> factory, WriteGate gate, IAtkTransport transport, AuditTrail audit, IFiscalClock clock, RuntimeOptions runtime)
{
    private readonly SemaphoreSlim sender = new(1, 1);
    public async Task<bool> SendNext(CancellationToken token = default)
    {
        if (!await sender.WaitAsync(0, token))
            return false;
        try
        {
            Receipt receipt;
            await gate.Mutex.WaitAsync(token);
            try
            {
                await using var db = await factory.CreateDbContextAsync(token);
                // Holding sender means no request in this process is still using these rows.
                // Recover a prior failed attempt even while delivery is manually paused.
                await RecoverInterrupted(db);
                await db.SaveChangesAsync(CancellationToken.None);
                if (await db.Value("forceOffline") == "true")
                    return false;
                var job = await db.Deliveries.Where(x => x.State != "Accepted" && x.State != "Simulated").OrderBy(x => x.ReceiptId).FirstOrDefaultAsync(token);
                if (job == null || job.State != "Pending" || job.NextAttemptUnix > clock.UtcNow.ToUnixTimeSeconds())
                    return false;
                receipt = await db.Receipts.SingleAsync(x => x.Id == job.ReceiptId, token);
                if (receipt.ReferenceId != null && !await db.Deliveries.AnyAsync(x => x.ReceiptId == receipt.ReferenceId && (x.State == "Accepted" || x.State == "Simulated"), token))
                    return false;
                job.State = "Sending";
                job.Attempts++;
                job.LastAttemptUnix = clock.UtcNow.ToUnixTimeSeconds();
                await audit.Add(db, "system", "TransmissionStarted", Json.Write(new
                {
                    receipt.Id,
                    job.Attempts
                }));
                await db.SaveChangesAsync(token);
            }
            finally { gate.Mutex.Release(); }
            TransportResult result;
            try
            {
                result = token.IsCancellationRequested
                    ? new("Pending", "No request started: application is stopping.")
                    : await transport.Send(receipt, token);
            }
            catch (Exception ex)
            {
                // A failed sender does not prove that the receiver did nothing.
                result = Interrupted("Sender stopped with " + ex.GetType().Name + ".");
            }
            await gate.Mutex.WaitAsync(CancellationToken.None);
            try
            {
                await using var db = await factory.CreateDbContextAsync();
                var job = await db.Deliveries.FindAsync(receipt.Id) ?? throw new InvalidOperationException();
                job.State = result.State;
                job.Response = result.Response;
                job.TransactionNo = result.TransactionNo;
                job.NextAttemptUnix = result.State == "Pending"
                    ? clock.UtcNow.ToUnixTimeSeconds() + RetryDelay(job.Attempts)
                    : 0;
                if (result.State is "Accepted" or "Simulated")
                {
                    await db.Put("lastSuccess", clock.UtcNow.ToUnixTimeSeconds().ToString());
                    if (await db.Value("forceOffline") != "true" && !await db.Deliveries.AnyAsync(x => x.ReceiptId != receipt.Id && x.State != "Accepted" && x.State != "Simulated"))
                    {
                        var outage = await db.Settings.FindAsync("outageStart");
                        if (outage != null)
                            db.Settings.Remove(outage);
                    }
                }
                else if (await db.Value("outageStart") == null && result.State != "Rejected")
                    await db.Put("outageStart", clock.UtcNow.ToUnixTimeSeconds().ToString());
                await audit.Add(db, "system", "Transmission" + result.State, Json.Write(new
                {
                    receipt.Id,
                    result.Response,
                    result.TransactionNo,
                    simulation = runtime.Simulation
                }));
                await db.SaveChangesAsync();
                return result.State is "Accepted" or "Simulated";
            }
            finally { gate.Mutex.Release(); }
        }
        finally { sender.Release(); }
    }

    // Startup calls this before the worker starts; SendNext calls it under sender + WriteGate.
    // The caller commits recovery changes and their audit entries together.
    internal async Task RecoverInterrupted(FiscalDb db)
    {
        var interrupted = await db.Deliveries.Where(x => x.State == "Sending").ToListAsync();
        foreach (var job in interrupted)
        {
            var previousResponse = job.Response;
            job.State = "Ambiguous";
            job.Response = Interrupted("Previous attempt ended without a saved result.").Response;
            job.NextAttemptUnix = 0;
            await audit.Add(db, "system", "TransmissionInterrupted", Json.Write(new
            {
                job.ReceiptId,
                job.Attempts,
                job.LastAttemptUnix,
                previousResponse,
                job.Response
            }));
        }
        if (interrupted.Count > 0 && await db.Value("outageStart") == null)
        {
            var firstAttempt = interrupted.Min(x => x.LastAttemptUnix);
            await db.Put("outageStart", (firstAttempt > 0 ? firstAttempt : clock.UtcNow.ToUnixTimeSeconds()).ToString());
        }
    }

    private TransportResult Interrupted(string reason) => new("Ambiguous",
        runtime.Simulation
            ? "MOCK ATK: " + reason + " Check the mock results before retry."
            : reason + " ATK acceptance is unknown. Obtain official evidence before retry.");

    private static long RetryDelay(int attempts)
    {
        var maximum = Math.Min(300, 5L << Math.Min(attempts, 6));
        return Random.Shared.NextInt64(Math.Max(1, maximum / 2), maximum + 1);
    }

    public async Task AttemptBeforePrint(long id)
    {
        // Drain earlier eligible work before this receipt; never overtake an ambiguous/rejected receipt.
        while (await SendNext())
        {
            await using var db = await factory.CreateDbContextAsync();
            if (await db.Deliveries.AnyAsync(x => x.ReceiptId == id && (x.State == "Accepted" || x.State == "Simulated")))
                return;
        }
    }
}
public sealed class QueueWorker(DeliveryQueue queue, ILogger<QueueWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await queue.SendNext(stoppingToken))
                {
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError("Queue paused after {ErrorType}; retained records require review.", ex.GetType().Name); }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
            catch (OperationCanceledException) { break; }
        }
    }
}
