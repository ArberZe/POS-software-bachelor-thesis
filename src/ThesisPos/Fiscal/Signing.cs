using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Formats.Asn1;
using Atk;
using Google.Protobuf;
using ThesisPos.Domain;
using ThesisPos.Infrastructure;

namespace ThesisPos.Fiscal;

public sealed record SigningIdentity(string Environment, string Nui, string Branch, string Pos, string Application, string KeyName, string CertificatePem, string Provenance);
public sealed class CertificateStore(SecretStore secrets, RuntimeOptions runtime, IFiscalClock clock)
{
    public SigningIdentity? Identity => secrets.Exists("identity") ? Json.Read<SigningIdentity>(Encoding.UTF8.GetString(secrets.Read("identity"))) : null;
    public ECDsa OpenKey(MerchantConfig config)
    {
        if (runtime.Simulation)
        {
            if (!secrets.Exists("simulation-signing")) { using var created = ECDsa.Create(ECCurve.NamedCurves.nistP256); secrets.Write("simulation-signing", created.ExportPkcs8PrivateKey()); }
            var local = ECDsa.Create(); local.ImportPkcs8PrivateKey(secrets.Read("simulation-signing"), out _); return local;
        }
        var identity = Identity ?? throw new RuleException("Regjistroni certifikatën TEST / Registrujte TEST sertifikat.");
        if (identity.Environment != runtime.Mode || identity.Nui != config.Nui || identity.Branch != config.BranchId || identity.Pos != config.PosId || identity.Application != config.ApplicationId) throw new RuleException("Certificate identity/environment mismatch.");
        var key = ECDsa.Create();
        try { key.ImportPkcs8PrivateKey(secrets.Read(identity.KeyName), out _); using var cert = X509Certificate2.CreateFromPem(identity.CertificatePem); Validate(cert, key, config, clock.UtcNow); return key; }
        catch { key.Dispose(); throw; }
    }
    public static void Validate(X509Certificate2 cert, ECDsa key, MerchantConfig config, DateTimeOffset now)
    {
        if (now.UtcDateTime < cert.NotBefore.ToUniversalTime() || now.UtcDateTime >= cert.NotAfter.ToUniversalTime()) throw new RuleException("Certificate is expired or not yet valid.");
        using var pub = cert.GetECDsaPublicKey() ?? throw new RuleException("Certificate must use ECDSA.");
        if (key.KeySize != 256 || key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value || !pub.ExportSubjectPublicKeyInfo().SequenceEqual(key.ExportSubjectPublicKeyInfo())) throw new RuleException("Certificate/key pair is invalid or not P-256.");
        var names = ReadSubject(cert.SubjectName.RawData);
        if (names.GetValueOrDefault("2.5.4.10") != ulong.Parse(config.Nui).ToString() || names.GetValueOrDefault("2.5.4.11") != ulong.Parse(config.PosId).ToString() || names.GetValueOrDefault("2.5.4.7") != ulong.Parse(config.BranchId).ToString() || names.GetValueOrDefault("2.5.4.3") != config.LegalName) throw new RuleException("Certificate subject does not match NUI, branch, POS and business name.");
    }
    private static Dictionary<string,string> ReadSubject(byte[] raw)
    {
        var result = new Dictionary<string,string>(); var sequence = new AsnReader(raw, AsnEncodingRules.DER).ReadSequence();
        while (sequence.HasData) { var set = sequence.ReadSetOf(); while (set.HasData) { var pair = set.ReadSequence(); var oid = pair.ReadObjectIdentifier(); var tag = pair.PeekTag(); result.Add(oid, pair.ReadCharacterString((UniversalTagNumber)tag.TagValue)); } }
        return result;
    }
    public static string Csr(ECDsa key, MerchantConfig c)
    {
        var subject = new X500DistinguishedNameBuilder();
        subject.AddCountryOrRegion("XK"); subject.AddOrganizationName(ulong.Parse(c.Nui).ToString()); subject.AddOrganizationalUnitName(ulong.Parse(c.PosId).ToString()); subject.AddLocalityName(ulong.Parse(c.BranchId).ToString()); subject.AddCommonName(c.LegalName);
        return new CertificateRequest(subject.Build(), key, HashAlgorithmName.SHA256).CreateSigningRequestPem();
    }
    public void Store(MerchantConfig c, ECDsa key, string certificatePem, string provenance)
    {
        using var cert = X509Certificate2.CreateFromPem(certificatePem); Validate(cert, key, c, clock.UtcNow);
        var keyName = "key-" + cert.Thumbprint;
        secrets.Write(keyName, key.ExportPkcs8PrivateKey());
        secrets.Write("identity", Encoding.UTF8.GetBytes(Json.Write(new SigningIdentity(runtime.Mode, c.Nui, c.BranchId, c.PosId, c.ApplicationId, keyName, certificatePem, provenance))));
    }
}
public sealed record SignedCoupons(string PosPayload, string PosSignature, string CitizenPayload, string CitizenSignature, string PublicKey);
public sealed class CouponSigner(CertificateStore certificates)
{
    public static DSASignatureFormat Format(string value) => value == "DER" ? DSASignatureFormat.Rfc3279DerSequence : DSASignatureFormat.IeeeP1363FixedFieldConcatenation;
    public SignedCoupons Sign(ReceiptSnapshot s)
    {
        var p = Build(s);
        var c = new CitizenCoupon { BusinessId = p.BusinessId, CouponId = p.CouponId, BranchId = p.BranchId, PosId = p.PosId, VerificationNo = p.VerificationNo, Type = p.Type, Time = p.Time, Total = p.Total, TotalNoTax = p.TotalNoTax, TotalTax = p.TotalTax };
        c.TaxGroups.Add(p.TaxGroups.Select(g => g.Clone()));
        using var key = certificates.OpenKey(s.Merchant);
        var pos = Convert.ToBase64String(p.ToByteArray()); var citizen = Convert.ToBase64String(c.ToByteArray());
        string Sig(string data) => Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(data), HashAlgorithmName.SHA256, Format(s.Merchant.SignatureFormat)));
        return new(pos, Sig(pos), citizen, Sig(citizen), Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }
    public static PosCoupon Build(ReceiptSnapshot s)
    {
        var p = new PosCoupon { BusinessId = ulong.Parse(s.Merchant.Nui), CouponId = checked((ulong)s.CouponId), BranchId = ulong.Parse(s.Merchant.BranchId), Location = s.Merchant.BranchAddress, OperatorId = s.OperatorId.ToString(), PosId = ulong.Parse(s.Merchant.PosId), ApplicationId = ulong.Parse(s.Merchant.ApplicationId), VerificationNo = s.VerificationNo, Type = (CouponType)s.Type, Time = s.PaperIssuedUnix ?? s.IssuedUnix, Total = s.GrossCents, TotalTax = s.TaxCents, TotalNoTax = s.NetCents, ReferenceNo = checked((ulong)(s.ReferenceId ?? 0)), TotalDiscount = s.DiscountCents };
        p.Items.Add(s.Lines.Select(l => new CouponItem { Name = l.Name, Price = Calculations.PriceUnits(l.UnitPrice), Unit = l.Unit, Quantity = (float)l.Quantity, Total = l.GrossCents, TaxRate = l.TaxCode, Type = l.Category }));
        p.TaxGroups.Add(s.Taxes.Select(g => new TaxGroup { TaxRate = g.Code, TotalForTax = g.NetCents, TotalTax = g.TaxCents }));
        p.Payments.Add(s.Payments.GroupBy(x => PaymentCode(x.Method)).Select(g => new Payment { Type = g.Key, Amount = g.Sum(x => Calculations.Cents(x.Applied)) }));
        return p;
    }
    public static PaymentType PaymentCode(string method) => method switch { "Cash" => PaymentType.Cash, "CreditCard" or "DebitCard" => PaymentType.CreditCard, "Voucher" => PaymentType.Voucher, "Cheque" => PaymentType.Cheque, "CryptoCurrency" => PaymentType.CryptoCurrency, _ => PaymentType.Other };
    public static bool Verify(Receipt r)
    {
        var s = Json.Read<ReceiptSnapshot>(r.Snapshot);
        if (r.Id != s.CouponId || r.VerificationNo != s.VerificationNo || r.IssuedUnix != s.IssuedUnix || r.LocalDate != s.LocalDate || r.DailyNumber != s.DailyNumber || r.OperatorId != s.OperatorId || r.Type != s.Type || r.ReferenceId != s.ReferenceId || r.GrossCents != s.GrossCents || r.TaxCents != s.TaxCents || r.PaperSerial != s.PaperSerial || r.OrderId != s.OrderId || r.PosPayload != Convert.ToBase64String(Build(s).ToByteArray())) return false;
        var citizen = CitizenCoupon.Parser.ParseFrom(Convert.FromBase64String(r.CitizenPayload));
        if (citizen.BusinessId != ulong.Parse(s.Merchant.Nui) || citizen.CouponId != (ulong)s.CouponId || citizen.BranchId != ulong.Parse(s.Merchant.BranchId) || citizen.PosId != ulong.Parse(s.Merchant.PosId) || citizen.Type != (CouponType)s.Type || citizen.Time != (s.PaperIssuedUnix ?? s.IssuedUnix) || citizen.VerificationNo != s.VerificationNo || citizen.Total != s.GrossCents || citizen.TotalTax != s.TaxCents || citizen.TotalNoTax != s.NetCents || !citizen.TaxGroups.SequenceEqual(Build(s).TaxGroups)) return false;
        using var key = ECDsa.Create(); key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(r.PublicKey), out _);
        var format = Format(Json.Read<ReceiptSnapshot>(r.Snapshot).Merchant.SignatureFormat);
        return key.VerifyData(Encoding.UTF8.GetBytes(r.PosPayload), Convert.FromBase64String(r.PosSignature), HashAlgorithmName.SHA256, format) && key.VerifyData(Encoding.UTF8.GetBytes(r.CitizenPayload), Convert.FromBase64String(r.CitizenSignature), HashAlgorithmName.SHA256, format);
    }
}
