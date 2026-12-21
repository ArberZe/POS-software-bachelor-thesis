using ThesisPos.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;

namespace ThesisPos.Infrastructure;

public sealed class FiscalDb(DbContextOptions<FiscalDb> options) : DbContext(options)
{
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.AddInterceptors(new SqliteDurabilityInterceptor());
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Operator> Operators => Set<Operator>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<Receipt> Receipts => Set<Receipt>();
    public DbSet<Delivery> Deliveries => Set<Delivery>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<OrderRecord> Orders => Set<OrderRecord>();
    public DbSet<Collection> Collections => Set<Collection>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<PurchaseInvoice> PurchaseInvoices => Set<PurchaseInvoice>();
    public DbSet<SupplierPayment> SupplierPayments => Set<SupplierPayment>();
    public DbSet<InventoryItem> InventoryItems => Set<InventoryItem>();
    public DbSet<StockBatch> StockBatches => Set<StockBatch>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<CashShift> CashShifts => Set<CashShift>();
    public DbSet<CashEntry> CashEntries => Set<CashEntry>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Product>().HasIndex(x => x.Barcode).IsUnique();
        b.Entity<PurchaseInvoice>().HasIndex(x => new { x.SupplierId, x.NumberKey }).IsUnique().HasFilter("\"NumberKey\" <> '' AND \"Status\" <> 'Cancelled'");
        b.Entity<PurchaseInvoice>().HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<SupplierPayment>().HasOne<PurchaseInvoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<InventoryItem>().HasKey(x => x.ProductId);
        b.Entity<InventoryItem>().HasOne<Product>().WithOne().HasForeignKey<InventoryItem>(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<StockBatch>().HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<StockBatch>().HasOne<PurchaseInvoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<StockMovement>().HasIndex(x => x.Source).IsUnique();
        b.Entity<StockMovement>().HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<StockMovement>().HasOne<StockBatch>().WithMany().HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<StockMovement>().HasOne<Receipt>().WithMany().HasForeignKey(x => x.ReceiptId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<StockMovement>().HasOne<PurchaseInvoice>().WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<CashShift>().HasIndex(x => x.OperatorId).IsUnique().HasFilter("\"ClosedUnix\" IS NULL");
        b.Entity<CashShift>().HasOne<Operator>().WithMany().HasForeignKey(x => x.OperatorId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<CashEntry>().HasOne<CashShift>().WithMany().HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<CashEntry>().HasOne<Receipt>().WithMany().HasForeignKey(x => x.ReceiptId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Operator>().HasIndex(x => x.Username).IsUnique();
        b.Entity<Receipt>().Property(x => x.Id).ValueGeneratedNever();
        b.Entity<Receipt>().HasIndex(x => x.CommandId).IsUnique();
        b.Entity<Receipt>().HasIndex(x => x.VerificationNo).IsUnique();
        b.Entity<Receipt>().HasIndex(x => new { x.LocalDate, x.DailyNumber }).IsUnique();
        b.Entity<Receipt>().HasIndex(x => x.PaperSerial).IsUnique();
        b.Entity<Receipt>().HasOne<Receipt>().WithMany().HasForeignKey(x => x.ReferenceId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Receipt>().HasOne<Operator>().WithMany().HasForeignKey(x => x.OperatorId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Delivery>().HasKey(x => x.ReceiptId);
        b.Entity<Delivery>().HasOne<Receipt>().WithOne().HasForeignKey<Delivery>(x => x.ReceiptId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Collection>().HasIndex(x => x.CommandId).IsUnique();
        b.Entity<Collection>().HasOne<OrderRecord>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        foreach (var prop in b.Model.GetEntityTypes().SelectMany(t => t.GetProperties()).Where(p => p.ClrType == typeof(decimal))) prop.SetColumnType("TEXT");
    }
    public async Task<string?> Value(string key) => (await Settings.FindAsync(key))?.Value;
    public async Task Put(string key, string value)
    {
        var row = await Settings.FindAsync(key);
        if (row == null) Settings.Add(new Setting { Id = key, Value = value }); else row.Value = value;
    }
    public async Task<MerchantConfig?> Merchant() => await Value("merchant") is { } s ? Json.Read<MerchantConfig>(s) : null;
    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var e in ChangeTracker.Entries().Where(x => x.Entity is Receipt or AuditEntry or Collection or OrderRecord or StockMovement or SupplierPayment or CashEntry))
            if (e.State is EntityState.Modified or EntityState.Deleted) throw new InvalidOperationException("Fiscal records are append-only.");
        return base.SaveChangesAsync(cancellationToken);
    }
}
public sealed class SqliteDurabilityInterceptor : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    { using var command = connection.CreateCommand(); command.CommandText = "PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON;"; command.ExecuteNonQuery(); }
    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    { await using var command = connection.CreateCommand(); command.CommandText = "PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON;"; await command.ExecuteNonQueryAsync(cancellationToken); }
}
public sealed class DesignFactory : IDesignTimeDbContextFactory<FiscalDb>
{
    public FiscalDb CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<FiscalDb>().UseSqlite("Data Source=design-only.db").Options);
}
public static class DatabaseConfig
{
    public static string Connection(RuntimeOptions runtime, SecretStore secrets) => new SqliteConnectionStringBuilder { DataSource = Path.Combine(runtime.DataPath, "fiscal.db"), Password = Convert.ToBase64String(secrets.GetOrCreate("database")), ForeignKeys = true, DefaultTimeout = 30, Pooling = true }.ToString();
}
