using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Atk;
using Google.Protobuf;
using ThesisPos.Catalog;
using ThesisPos.Domain;
using ThesisPos.Fiscal;
using ThesisPos.Infrastructure;
using ThesisPos.Printing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

var results = new List<object>();
void Check(string name, bool ok) { if (!ok) throw new Exception(name); results.Add(new { scenario = name, result = "PASS", kind = "Local deterministic check" }); Console.WriteLine("PASS " + name); }
async Task Reject(string name, Func<Task> action) { try { await action(); } catch (RuleException) { Check(name, true); return; } throw new Exception("Expected rejection: " + name); }
string Uuid() => Guid.NewGuid().ToString();
var root = Path.GetFullPath(args.FirstOrDefault() ?? ".data/checks-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"));
if (!OperatingSystem.IsWindowsVersionAtLeast(10)) throw new PlatformNotSupportedException();
IConfiguration Config(string path, string mode = "Simulation", bool? anchorEnabled = null) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["Leva:DataRoot"] = path, ["Leva:Mode"] = mode, ["Leva:Features:ContinuityAnchorEnabled"] = anchorEnabled?.ToString() }).Build();
SQLitePCL.Batteries_V2.Init();
var runtime = new RuntimeOptions(Config(root)); var secrets = new SecretStore(runtime); var clock = new TestClock(); var transport = new TestTransport();
var services = new ServiceCollection();
services.AddSingleton(runtime).AddSingleton(secrets).AddSingleton<IFiscalClock>(clock).AddSingleton<WriteGate>().AddSingleton<AuditTrail>().AddSingleton<Continuity>().AddSingleton<OfficialCodes>().AddSingleton<Administration>().AddSingleton<CertificateStore>().AddSingleton<CouponSigner>().AddSingleton<Issuance>().AddSingleton<BackupService>().AddSingleton<IAtkTransport>(transport).AddSingleton<DeliveryQueue>();
services.AddDbContextFactory<FiscalDb>(o => o.UseSqlite(DatabaseConfig.Connection(runtime, secrets)));
await using var provider = services.BuildServiceProvider(); await Startup.Initialize(provider);
var admin = provider.GetRequiredService<Administration>(); var issue = provider.GetRequiredService<Issuance>(); var factory = provider.GetRequiredService<IDbContextFactory<FiscalDb>>(); var queue = provider.GetRequiredService<DeliveryQueue>();
await admin.Seed("test");
await using var db = await factory.CreateDbContextAsync();
var products = await db.Products.ToDictionaryAsync(x => x.Id); var item = products.Values.Single(x => x.Barcode == "1001");
CheckoutCommand Sale(decimal quantity = 1, bool offline = false) => new(Uuid(), [new(item.Id, quantity)], [new("Cash", quantity, quantity)], Offline: offline);
var lines = Calculations.Lines([new(item.Id, 1), new(item.Id, 2)], products, true, 0);
Check("Identical product grouped; inclusive 18% tax", lines.Count == 1 && lines[0].Quantity == 3 && lines[0].GrossCents == 300 && lines[0].TaxCents == 46);
Check("Half-cent rounds away from zero", Calculations.Cents(.005m) == 1 && Calculations.Cents(-.005m) == -1);
Check("Largest remainder preserves cents", Calculations.Allocate([.5m,.5m,.5m]).SequenceEqual(new long[] { 1,1,0 }));
var adjusted = Calculations.Lines(products.Values.Select(x => new DraftLine(x.Id,.333m,10)).ToList(), products, true,12.5m);
Check("Mixed VAT fractional quantities and discounts balance", adjusted.All(x => x.GrossCents >= x.TaxCents) && Calculations.Taxes(adjusted).Sum(x => x.NetCents + x.TaxCents) == adjusted.Sum(x => x.GrossCents));
Check("Non VAT merchant uses exemption", Calculations.Lines([new(item.Id,1)],products,false,0)[0].TaxCode == "A");
var groupedDiscount=Calculations.Lines([new(item.Id,1,0),new(item.Id,1,20)],products,true,0);
Check("Identical products with different discounts still group",groupedDiscount.Count==1 && groupedDiscount[0].GrossCents==180 && groupedDiscount[0].DiscountPercent==10);
Calculations.ValidatePayments([new("Cash",1,.4m),new("CreditCard",.6m,.6m)],100);Check("Split tender reconciles with cash change",true);
var bigCatalog=Enumerable.Range(1,1500).ToDictionary(i=>i,i=>new Product{Id=i,Name="Artikull i gjatë — ë ç č ć š ž đ "+i,Barcode=i.ToString(),Price=1.25m,TaxCode=i%2==0?"E":"D"});
var bigBasket=Calculations.Lines(bigCatalog.Keys.Take(250).Select(id=>new DraftLine(id,1)).ToList(),bigCatalog,true,0);
Check("Large catalog and 250-line basket balance without fiscal cap",bigBasket.Count==250 && bigBasket.Sum(x=>x.GrossCents)==31250 && Calculations.Taxes(bigBasket).Sum(x=>x.GrossCents)==31250);
await Reject("Insufficient payment rejected", () => issue.Checkout(Sale() with { Payments = [new("Cash",.99m,.99m)] },1));
var cmd = Sale(); var concurrent = await Task.WhenAll(Enumerable.Range(0,8).Select(_ => issue.Checkout(cmd,1)));
var first = concurrent[0]; Check("Eight concurrent identical requests create one receipt", concurrent.All(r=>r.Id==first.Id) && await db.Receipts.CountAsync()==1);
await Reject("Conflicting idempotency key rejected", () => issue.Checkout(cmd with { Offline=true },1));
Check("Stored dual ECDSA signatures verify", CouponSigner.Verify(first));
using(var png=new MemoryStream(ReceiptRenderer.QrPng(first))) using(var bitmap=new System.Drawing.Bitmap(png)) {
    var rgb=new byte[bitmap.Width*bitmap.Height*3];var offset=0;
    for(var y=0;y<bitmap.Height;y++)for(var x=0;x<bitmap.Width;x++){var pixel=bitmap.GetPixel(x,y);rgb[offset++]=pixel.R;rgb[offset++]=pixel.G;rgb[offset++]=pixel.B;}
    var decoded=new ZXing.BarcodeReaderGeneric().Decode(new ZXing.RGBLuminanceSource(rgb,bitmap.Width,bitmap.Height,ZXing.RGBLuminanceSource.BitmapFormat.RGB24));
    Check("Independent QR decoder matches signed citizen payload",decoded?.Text==ReceiptRenderer.QrText(first));
}
var raster=WindowsPrinter.Raster(first,false,false);Check("80 mm raster includes ESC/POS initialization and cut",raster[0]==0x1b && raster[1]==0x40 && raster[^3]==0x1d && raster[^2]==0x56);
ReceiptLayoutChecks.Run(first, Check);
var integritySample=Json.Read<Receipt>(Json.Write(first));integritySample.GrossCents++;Check("Changed fiscal report scalar fails integrity verification",!CouponSigner.Verify(integritySample));
var wire = PosCoupon.Parser.ParseFrom(Convert.FromBase64String(first.PosPayload));
var citizen = CitizenCoupon.Parser.ParseFrom(Convert.FromBase64String(first.CitizenPayload));
Check("Protobuf money units and citizen totals", wire.Items[0].Price==10000 && wire.Total==100 && wire.TotalTax==15 && wire.TotalNoTax==85 && citizen.Total==wire.Total && citizen.VerificationNo==wire.VerificationNo);
using(var k = ECDsa.Create()) { k.ImportSubjectPublicKeyInfo(Convert.FromBase64String(first.PublicKey),out _); Check("Signature covers Base64 UTF8, not raw protobuf", !k.VerifyData(Convert.FromBase64String(first.PosPayload),Convert.FromBase64String(first.PosSignature),HashAlgorithmName.SHA256)); }
var ret1 = await issue.Correct(new(Uuid(),first.Id,3,"Partial return",new(){{1,.333m}}),1);
var ret2 = await issue.Correct(new(Uuid(),first.Id,3,"Final return",new(){{1,.667m}}),1);
Check("Partial returns exhaust exact gross and tax cents",ret1.GrossCents+ret2.GrossCents==first.GrossCents && ret1.TaxCents+ret2.TaxCents==first.TaxCents);
Check("Correction wire positive and linked", PosCoupon.Parser.ParseFrom(Convert.FromBase64String(ret1.PosPayload)).ReferenceNo==(ulong)first.Id && ret1.GrossCents>0);
await Reject("Over-return blocked",()=>issue.Correct(new(Uuid(),first.Id,3,"Extra return",new(){{1,.001m}}),1));
await Reject("Cancellation after partial return blocked",()=>issue.Correct(new(Uuid(),first.Id,2,"Cancellation",new()),1));
var sale2 = await issue.Checkout(Sale(),1); var cancel = await issue.Correct(new(Uuid(),sale2.Id,2,"Wrong sale",new()),1);
Check("Cancellation preserves original tax",cancel.TaxCents==sale2.TaxCents);
await Reject("Double cancellation blocked",()=>issue.Correct(new(Uuid(),sale2.Id,2,"Again",new()),1));
var concurrentSale=await issue.Checkout(Sale(),1);
var returnAttempts=await Task.WhenAll(Enumerable.Range(0,4).Select(async _=>{try{return await issue.Correct(new(Uuid(),concurrentSale.Id,3,"Concurrent partial return",new(){{1,.6m}}),1);}catch(RuleException){return null;}}));
Check("Concurrent distinct partial returns cannot exceed sold quantity",returnAttempts.Count(x=>x!=null)==1);
var cashier = await admin.User("cashier","Cashier","Cashier","Local-test-only-password","test");
await Reject("Cashier cannot correct receipt",()=>issue.Correct(new(Uuid(),sale2.Id,2,"Denied",new()),cashier));
var maintainer = await admin.User("maintainer","Maintainer","Maintenance","Local-test-only-password","test");
await Reject("Maintainer cannot issue sale",()=>issue.Checkout(Sale(),maintainer));
var config=await db.Merchant() ?? throw new Exception(); await admin.Configure(config with { VatRegistered=false },"test");
using(var certKey=ECDsa.Create(ECCurve.NamedCurves.nistP256)) {
    var subject=new X500DistinguishedNameBuilder();subject.AddCountryOrRegion("XK");subject.AddOrganizationName("1");subject.AddOrganizationalUnitName("1");subject.AddLocalityName("1");subject.AddCommonName(config.LegalName);
    var request=new CertificateRequest(subject.Build(),certKey,HashAlgorithmName.SHA256);
    using var certificate=request.CreateSelfSigned(clock.UtcNow.AddDays(-1),clock.UtcNow.AddDays(1));
    CertificateStore.Validate(certificate,certKey,config,clock.UtcNow);Check("P256 certificate subject and key pairing",true);
    await Reject("Expired certificate rejected",()=>{CertificateStore.Validate(certificate,certKey,config,clock.UtcNow.AddDays(2));return Task.CompletedTask;});
    using var wrongKey=ECDsa.Create(ECCurve.NamedCurves.nistP256);
    await Reject("Mismatched private key rejected",()=>{CertificateStore.Validate(certificate,wrongKey,config,clock.UtcNow);return Task.CompletedTask;});
}
var exempt = await issue.Checkout(Sale(),1); Check("VAT registration change takes effect prospectively",exempt.TaxCents==0 && first.TaxCents==15);
await admin.Configure(config,"test");
clock.UtcNow=clock.UtcNow.AddDays(1); var nextDay=await issue.Checkout(Sale(),1);
Check("Daily counter resets, global counter advances",nextDay.DailyNumber==1 && nextDay.Id>exempt.Id);
clock.UtcNow=clock.UtcNow.AddHours(-1); await Reject("Clock rollback blocks issuance",()=>issue.Checkout(Sale(),1)); clock.UtcNow=clock.UtcNow.AddHours(1);
Check("Kosovo DST conversion",KosovoTime.Local(new DateTimeOffset(2026,3,29,0,30,0,TimeSpan.Zero)).Hour==1 && KosovoTime.Local(new DateTimeOffset(2026,3,29,1,30,0,TimeSpan.Zero)).Hour==3);
await admin.SetOffline(true,"test"); Check("Offline queue does not transmit",!await queue.SendNext() && transport.Calls==0);
await admin.SetOffline(false,"test"); transport.Result=new("Ambiguous","Simulated lost acknowledgement");
Check("Ambiguous send stops queue",!await queue.SendNext() && !await queue.SendNext() && transport.Calls==1);
await admin.Resolve(first.Id,"RetrySamePayload","LOCAL TEST evidence: simulated no acceptance","test"); transport.Result=new("Simulated","Local fake transport");
while(await queue.SendNext()) { }
Check("Ordered queue reuses byte-identical payload",transport.Payloads.Take(2).Distinct().Count()==1 && await db.Deliveries.AllAsync(x=>x.State=="Simulated"));
var accepted=AtkTransport.Parse(HttpStatusCode.OK,"{\"message\":\"Coupon received successfully\",\"transaction_id\":123}");
Check("Only explicit protocol acknowledgement is accepted",accepted.State=="Accepted" && accepted.TransactionNo=="123" && AtkTransport.Parse(HttpStatusCode.OK,"{}").State=="Ambiguous" && AtkTransport.Parse(HttpStatusCode.InternalServerError,"timeout").State=="Ambiguous" && AtkTransport.Parse(HttpStatusCode.BadRequest,"invalid").State=="Rejected");
Check("Malformed success structures never imply acceptance",new[]{"[]","null","{\"transaction_id\":3,\"message\":4}"}.All(body=>AtkTransport.Parse(HttpStatusCode.OK,body).State=="Ambiguous"));
var advance=await admin.CreateOrder("Advance","EUR 40 contract",40,"E","test");
Task<Receipt> OrderSale(string id,decimal amount,string method)=>issue.Checkout(new(Uuid(),[],[new(method,amount,amount)],OrderId:id,OrderAmount:amount),1);
var a=await OrderSale(advance,10,"Cash"); var b=await OrderSale(advance,30,"Cash"); Check("Advance 10 + settlement 30 records 40 once",a.GrossCents+b.GrossCents==4000);
await Reject("Over-settlement blocked",()=>OrderSale(advance,1,"Cash"));
var deferred=await admin.CreateOrder("Deferred","Deferred EUR 40",40,"E","test"); await OrderSale(deferred,40,"Deferred"); var count=await db.Receipts.CountAsync(); var collectionId=Uuid(); await admin.Collect(collectionId,deferred,40,"BankTransfer",1,"test"); await admin.Collect(collectionId,deferred,40,"BankTransfer",1,"test");
Check("Deferred collection idempotent without duplicate turnover",await db.Receipts.CountAsync()==count && await db.Collections.CountAsync()==1);
try { await db.Database.ExecuteSqlRawAsync("UPDATE Receipts SET GrossCents=1 WHERE Id=1"); throw new Exception("Trigger failed"); } catch(SqliteException) { Check("Database trigger rejects fiscal edits",true); }
Check("Audit HMAC chain verifies",await provider.GetRequiredService<AuditTrail>().Verify(db));
var backup=await provider.GetRequiredService<BackupService>().Create("Local-backup-acceptance-passphrase","test");
using(var raw = new FileStream(Path.Combine(runtime.DataPath,"fiscal.db"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite)) { var header=new byte[16];raw.ReadExactly(header);Check("Backup encrypted; database header not plaintext SQLite",backup.AsSpan(0,6).SequenceEqual("SEFBK1"u8) && !header.AsSpan().SequenceEqual("SQLite format 3\0"u8)); }
try { BackupService.Decrypt(backup,"Incorrect-password"); throw new Exception("Wrong password accepted"); } catch(CryptographicException) { Check("Wrong backup password rejected",true); }
var restored=new RuntimeOptions(Config(root+"-restored"));var restoredSecrets=new SecretStore(restored);BackupService.Restore(backup,"Local-backup-acceptance-passphrase",restored,restoredSecrets);
var later=await issue.Checkout(Sale(),1);Check("Older backup test includes a later issued coupon",later.Id>count);
Check("Restore forces reconciliation lock",File.Exists(Path.Combine(restored.DataPath,"recovery.lock")));
await Reject("Restore refuses overwriting existing data",()=>{BackupService.Restore(backup,"Local-backup-acceptance-passphrase",restored,restoredSecrets);return Task.CompletedTask;});
using(var restoredDb=new FiscalDb(new DbContextOptionsBuilder<FiscalDb>().UseSqlite(DatabaseConfig.Connection(restored,restoredSecrets)).Options)) Check("Older encrypted backup restores its original receipt count",await restoredDb.Receipts.CountAsync()==count);
try { _=new RuntimeOptions(Config(root+"-production","Production")); throw new Exception("Production allowed"); } catch(InvalidOperationException ex) when(ex.Message.Contains("certification")) { Check("Uncertified production issuance unavailable",true); }
Check("Continuity anchor defaults off and sales do not create an anchor", !runtime.ContinuityAnchorEnabled && !File.Exists(Path.Combine(runtime.DataPath, "continuity.anchor")));
var anchorOptions = new RuntimeOptions(Config(root + "-anchor", anchorEnabled: true));
var anchorSecrets = new SecretStore(anchorOptions);
var missingAnchor = new Continuity(anchorOptions, anchorSecrets);
await missingAnchor.Check(db);
Check("Enabled anchor blocks a missing reference for existing receipts", missingAnchor.BlockReason != null);
var anchorLock = Path.Combine(anchorOptions.DataPath, "recovery.lock");
File.Delete(anchorLock);
var validAnchor = new Continuity(anchorOptions, anchorSecrets);
validAnchor.Advance(later);
await validAnchor.Check(db);
Check("Enabled anchor accepts a matching latest receipt", validAnchor.BlockReason == null);
validAnchor.Advance(first);
var staleAnchor = new Continuity(anchorOptions, anchorSecrets);
await staleAnchor.Check(db);
Check("Enabled anchor blocks an outdated reference", staleAnchor.BlockReason != null);
var disabledOptions = new RuntimeOptions(Config(root + "-anchor", anchorEnabled: false));
var disabledAnchor = new Continuity(disabledOptions, anchorSecrets);
await disabledAnchor.Check(db);
var anchorPath = Path.Combine(anchorOptions.DataPath, "continuity.anchor");
var oldAnchorText = File.ReadAllText(anchorPath);
disabledAnchor.Advance(later);
Check("Disabled anchor ignores its old mismatch lock and leaves the file untouched", disabledAnchor.BlockReason == null && File.ReadAllText(anchorPath) == oldAnchorText);
File.WriteAllText(anchorLock, Continuity.AnchorWriteFailure);
var disabledWriteFailure = new Continuity(disabledOptions, anchorSecrets);
await disabledWriteFailure.Check(db);
Check("Disabled anchor bypasses a previous anchor-write failure", disabledWriteFailure.BlockReason == null);
disabledAnchor.Block("Audit chain verification failed. Issuance disabled.");
var integrityGuard = new Continuity(disabledOptions, anchorSecrets);
await integrityGuard.Check(db);
Check("Disabled anchor still honors integrity failure locks", integrityGuard.BlockReason != null);
var restoredGuard = new Continuity(restored, restoredSecrets);
await restoredGuard.Check(db);
Check("Disabled anchor still honors backup restore locks", restoredGuard.BlockReason?.StartsWith("RESTORED BACKUP:") == true);
await WorkflowChecks.Run(provider, first, clock, Check);
Directory.CreateDirectory("artifacts/evidence");await File.WriteAllTextAsync("artifacts/evidence/core-checks.json",Json.Write(new { createdUtc=DateTimeOffset.UtcNow,results }));
Console.WriteLine($"Completed {results.Count} checks. No ATK production acceptance is implied.");

sealed class TestClock : IFiscalClock { public DateTimeOffset UtcNow { get; set; }=new(2026,11,28,12,0,0,TimeSpan.Zero); }
sealed class TestTransport : IAtkTransport { public int Calls; public List<string> Payloads { get; }=[]; public TransportResult Result=new("Simulated","Local fake transport"); public Task<TransportResult> Send(Receipt receipt,CancellationToken token) { Calls++;Payloads.Add(receipt.PosPayload);return Task.FromResult(Result); } }
