using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ThesisPos.Domain;
using ThesisPos.Infrastructure;

namespace ThesisPos.Fiscal;

public sealed record TransportResult(string State, string Response, string TransactionNo = "");
public interface IAtkTransport { Task<TransportResult> Send(Receipt receipt, CancellationToken token); }
public sealed class AtkTransport(IHttpClientFactory clients, RuntimeOptions runtime) : IAtkTransport
{
    public const string TestUrl = "https://fiskalizimi-test.atk-ks.org/";
    public async Task<TransportResult> Send(Receipt receipt, CancellationToken token)
    {
        if (runtime.Simulation) return new("Simulated", "LOCAL SIMULATION: no request sent to ATK; no ATK acknowledgement.");
        if (Json.Read<ReceiptSnapshot>(receipt.Snapshot).Environment != "Test") throw new RuleException("Simulation data cannot be sent to ATK.");
        try
        {
            using var response = await clients.CreateClient("atk").PostAsJsonAsync("pos/coupon", new { details = receipt.PosPayload, signature = receipt.PosSignature }, token);
            var body = await response.Content.ReadAsStringAsync(token);
            return Parse(response.StatusCode, body);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError)
        { return new("Pending", "No request delivered: " + ex.HttpRequestError); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.IO.IOException)
        { return new("Ambiguous", "Delivery may have reached ATK. Reconcile before retry. " + ex.GetType().Name); }
    }
    public static TransportResult Parse(HttpStatusCode status, string body)
    {
        if (body.Length > 32768) return new("Ambiguous", "Oversized response. Acceptance is unconfirmed.");
        if (status == HttpStatusCode.OK)
        {
            try
            {
                using var doc = JsonDocument.Parse(body); var root = doc.RootElement;
                if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null && error.ToString() is not ("" or "{}")) return new("Rejected", body);
                if (root.TryGetProperty("transaction_id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetUInt64(out var n) && n > 0 && root.TryGetProperty("message", out var message) && message.GetString() == "Coupon received successfully") return new("Accepted", body, n.ToString());
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
            return new("Ambiguous", "Unrecognized success response: " + body);
        }
        if ((int)status is >= 400 and < 500 && status is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests)) return new("Rejected", $"HTTP {(int)status}: {body}");
        return new("Ambiguous", $"HTTP {(int)status}; acceptance is unknown: {body}");
    }
}
public sealed class Enrollment(IHttpClientFactory clients, CertificateStore certificates, SecretStore secrets, RuntimeOptions runtime, IFiscalClock clock)
{
    public async Task<string> Enroll(MerchantConfig config, string fiscalizationCode, CancellationToken token)
    {
        if (runtime.Simulation) throw new RuleException("Open the TEST installation for official enrollment.");
        config.Validate();
        if (string.IsNullOrWhiteSpace(fiscalizationCode)) throw new RuleException("Fiscalization code is required.");
        var client = clients.CreateClient("atk");
        using var verify = await client.PostAsJsonAsync($"ca/verify/{ulong.Parse(config.Nui)}", new { fiscalization_no = fiscalizationCode, pos_id = ulong.Parse(config.PosId), branch_id = ulong.Parse(config.BranchId), application_id = ulong.Parse(config.ApplicationId) }, token);
        if (!verify.IsSuccessStatusCode) throw new RuleException(ThesisPos.Web.UiText.Format("ATK verification failed: HTTP {0}. Use the official onboarder if already registered.", (int)verify.StatusCode));
        using var json = JsonDocument.Parse(await verify.Content.ReadAsStringAsync(token)); var root = json.RootElement;
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var code) && !string.IsNullOrEmpty(code.ToString())) throw new RuleException("ATK verification rejected the identity.");
        if (root.GetProperty("business_name").GetString() != config.LegalName) throw new RuleException("Legal name must exactly match the business name returned by ATK. Check the official enrollment identity.");
        var verification = root.GetProperty("verification_code");
        if (!ulong.TryParse(verification.ToString(), out var verificationNo) || verificationNo == 0) throw new RuleException("Unrecognized verification code response.");
        using var key = ECDsaKey();
        // Keep pending key protected across network loss after signing; never regenerate it silently.
        secrets.Write("enrollment-pending", key.ExportPkcs8PrivateKey());
        using var signed = await client.PostAsJsonAsync("ca/signcsr", new { business_name = config.LegalName, business_id = ulong.Parse(config.Nui), branch_id = ulong.Parse(config.BranchId), pos_id = ulong.Parse(config.PosId), application_id = ulong.Parse(config.ApplicationId), verification_no = verificationNo, csr = CertificateStore.Csr(key, config) }, token);
        if (!signed.IsSuccessStatusCode) throw new RuleException(ThesisPos.Web.UiText.Format("ATK CSR signing failed: HTTP {0}. Pending key retained. Do not repeat enrollment without reconciliation.", (int)signed.StatusCode));
        using var certificateJson = JsonDocument.Parse(await signed.Content.ReadAsStringAsync(token));
        var pem = certificateJson.RootElement.GetProperty("signed_certificate").GetString() ?? throw new RuleException("ATK did not return a certificate.");
        certificates.Store(config, key, pem, "Received from official TEST HTTPS ca/signcsr at " + clock.UtcNow.ToString("O"));
        return "TEST certificate enrolled and protected.";
    }
    private System.Security.Cryptography.ECDsa ECDsaKey()
    {
        if (secrets.Exists("enrollment-pending")) { var k = System.Security.Cryptography.ECDsa.Create(); k.ImportPkcs8PrivateKey(secrets.Read("enrollment-pending"), out _); return k; }
        return System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
    }
    public void Import(MerchantConfig config, string keyPem, string certPem, string caPem)
    {
        if (runtime.Simulation) throw new RuleException("Use TEST mode to import an ATK identity.");
        using var key = System.Security.Cryptography.ECDsa.Create(); key.ImportFromPem(keyPem);
        using var cert = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(certPem);
        using var ca = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(caPem);
        using var chain = new System.Security.Cryptography.X509Certificates.X509Chain();
        chain.ChainPolicy.TrustMode = System.Security.Cryptography.X509Certificates.X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca); chain.ChainPolicy.RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck;
        if (!chain.Build(cert)) throw new RuleException("Certificate chain does not match the supplied ATK TEST CA. Obtain the CA through an official channel.");
        certificates.Store(config, key, certPem, "Official onboarder import; owner-supplied TEST CA " + ca.Thumbprint);
    }
}
