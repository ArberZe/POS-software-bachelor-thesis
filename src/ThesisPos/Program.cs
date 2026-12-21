using System.Net;
using ThesisPos.Catalog;
using ThesisPos.Domain;
using ThesisPos.Fiscal;
using ThesisPos.Infrastructure;
using ThesisPos.Inventory;
using ThesisPos.Printing;
using ThesisPos.Reports;
using ThesisPos.Security;
using ThesisPos.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using PdfSharp.Fonts;

var builder = WebApplication.CreateBuilder(args);
var uiOptions = new UiOptions(builder.Configuration);
builder.Services.AddSingleton(uiOptions);
var runtime = new RuntimeOptions(builder.Configuration, builder.Environment.ContentRootPath);
using var processLock = new FileStream(Path.Combine(runtime.DataPath, "application.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
var secrets = new SecretStore(runtime);
if (args.Contains("--restore-backup"))
{
    var index = Array.IndexOf(args, "--restore-backup");
    if (index + 1 >= args.Length)
        throw new ArgumentException("Provide backup path after --restore-backup.");
    Console.Write("Backup passphrase (hidden): ");
    var pass = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(true);
        if (key.Key == ConsoleKey.Enter)
            break;
        if (key.Key == ConsoleKey.Backspace)
        {
            if (pass.Length > 0)
                pass.Length--;
        }
        else if (!char.IsControl(key.KeyChar))
            pass.Append(key.KeyChar);
    }
    BackupService.Restore(File.ReadAllBytes(args[index + 1]), pass.ToString(), runtime, secrets);
    Console.WriteLine("\nBackup restored with issuance disabled. See recovery guide.");
    return;
}
SQLitePCL.Batteries_V2.Init();
GlobalFontSettings.FontResolver = new WindowsFontResolver();
builder.Services.AddSingleton(runtime);
builder.Services.AddSingleton(secrets);
builder.Services.AddSingleton<WriteGate>();
builder.Services.AddSingleton<IFiscalClock, FiscalClock>();
builder.Services.AddDbContextFactory<FiscalDb>(o => o.UseSqlite(DatabaseConfig.Connection(runtime, secrets)));
builder.Services.AddSingleton<AuditTrail>();
builder.Services.AddSingleton<Continuity>();
builder.Services.AddSingleton<Administration>();
builder.Services.AddSingleton<PurchaseService>();
builder.Services.AddSingleton<InventoryService>();
builder.Services.AddSingleton<InvoiceScanner>();
builder.Services.AddSingleton<ShiftService>();
builder.Services.AddSingleton<OfficialCodes>();
builder.Services.AddSingleton<CertificateStore>();
builder.Services.AddSingleton<CouponSigner>();
builder.Services.AddSingleton<Issuance>();
builder.Services.AddSingleton<MockAtkService>();
builder.Services.AddSingleton<IAtkTransport, AtkTransport>();
builder.Services.AddSingleton<DeliveryQueue>();
builder.Services.AddHostedService<QueueWorker>();
builder.Services.AddSingleton<Enrollment>();
builder.Services.AddSingleton<ReceiptRenderer>();
builder.Services.AddSingleton<IReceiptPrinter, WindowsPrinter>();
builder.Services.AddSingleton<PrintService>();
builder.Services.AddSingleton<ReportService>();
builder.Services.AddSingleton<BackupService>();
builder.Services.AddSingleton<OperatorAccess>();
builder.Services.AddScoped<CookieValidation>();
builder.Services.AddHttpClient("atk", client =>
{
    client.BaseAddress = new Uri(AtkTransport.TestUrl);
    client.Timeout = TimeSpan.FromSeconds(20);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("ThesisPOS/0.1.0");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

var protection = builder.Services.AddDataProtection()
    .SetApplicationName("Leva-sef-" + runtime.Mode)
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(runtime.DataPath, "cookies")));
if (OperatingSystem.IsWindows())
    protection.ProtectKeysWithDpapi();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.LoginPath = "/Login";
    o.AccessDeniedPath = "/Login";
    o.Cookie.Name = "LevaSef." + runtime.Mode;
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
    o.SlidingExpiration = false;
    o.EventsType = typeof(CookieValidation);
});
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Manage", policy => policy.RequireRole("Manager"));
    options.AddPolicy("Maintain", policy => policy.RequireRole("Manager", "Maintenance"));
    options.AddPolicy("Sell", policy => policy.RequireRole("Manager", "Cashier"));
    options.AddPolicy("Connectivity", policy => policy.RequireRole("Manager", "Maintenance", "Cashier"));
});
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.SameSite = SameSiteMode.Strict;
});
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/");
    options.Conventions.AllowAnonymousToPage("/Login");
    options.Conventions.AllowAnonymousToPage("/Error");
});
var app = builder.Build();
await ThesisPos.Infrastructure.Startup.Initialize(app.Services);
if (builder.Configuration["import-demo-catalog"] is { } catalogPath)
{
    var result = await DemoCatalog.Import(catalogPath, app.Services);
    Console.WriteLine($"Catalog imported into {runtime.DataPath}: {result.Added} added, {result.Skipped} skipped, {result.Total} total products; {result.Receipts} existing receipts preserved.");
    await app.DisposeAsync();
    return;
}
app.Use(async (context, next) =>
{
    var language = uiOptions.SelectLanguage(context.Request.Cookies[UiText.CookieName]);
    System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
    context.Response.Headers.ContentLanguage = language;
    await next();
});
app.UseAuthentication();
app.Use(async (context, next) =>
{
    if (context.Connection.RemoteIpAddress == null || !IPAddress.IsLoopback(context.Connection.RemoteIpAddress) || context.Request.Host.Host is not ("127.0.0.1" or "localhost" or "[::1]"))
    {
        context.Response.StatusCode = 403;
        return;
    }
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Cache-Control"] = "no-store";
    context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; frame-src 'self' blob:; frame-ancestors 'none'; form-action 'self'; base-uri 'none'";
    try
    {
        if (context.Request.Path.StartsWithSegments("/api") && HttpMethods.IsPost(context.Request.Method))
            await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);
        await next();
    }
    catch (AntiforgeryValidationException)
    {
        context.Response.StatusCode = 400;
        await context.Response.WriteAsJsonAsync(new { error = UiText.T("Session verification failed. Reload the page.") });
    }
    catch (RuleException ex)
    {
        context.Response.StatusCode = 400;
        await context.Response.WriteAsJsonAsync(new { error = UiText.T(ex.Message) });
    }
    catch (Exception ex) when (context.Request.Path.StartsWithSegments("/api"))
    {
        app.Logger.LogError("Request {Path} failed with {Type}", context.Request.Path, ex.GetType().Name);
        context.Response.StatusCode = 500;
        await context.Response.WriteAsJsonAsync(new { error = UiText.T("Operation failed; check receipt history before retrying.") });
    }
});
app.UseStaticFiles();
app.UseRouting();
app.UseAuthorization();
app.MapRazorPages();
app.MapPosApi();
app.MapDemoApi();
app.MapStoreApi();
app.Logger.LogInformation("ThesisPOS {Mode}. Initial login file: {Path}", runtime.Mode, Path.Combine(runtime.DataPath, "initial-login.txt"));
await app.RunAsync();
public partial class Program;
