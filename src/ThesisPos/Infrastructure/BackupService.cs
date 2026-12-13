using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ThesisPos.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ThesisPos.Infrastructure;

public sealed class BackupService(IDbContextFactory<FiscalDb> factory, Administration admin, RuntimeOptions runtime, SecretStore secrets)
{
    public Task<byte[]> Create(string password, string actor) => admin.Write(actor, "BackupCreated", new { format = "SEFBK1", encrypted = true }, async db =>
    {
        if (password.Length < 16 || password.Length > 200) throw new RuleException("Backup passphrase must have 16–200 characters.");
        var temporary = Path.Combine(runtime.DataPath, "backup-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            // Run backup on a separate read connection: the administrative audit transaction has not committed yet.
            await using var reader = await factory.CreateDbContextAsync();
            await reader.Database.OpenConnectionAsync();
            using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temporary, Password = Convert.ToBase64String(secrets.Read("database")), Pooling = false }.ToString());
            target.Open(); ((SqliteConnection)reader.Database.GetDbConnection()).BackupDatabase(target); target.Close();
            using var zipBytes = new MemoryStream();
            using (var zip = new ZipArchive(zipBytes, ZipArchiveMode.Create, true))
            {
                void Add(string name, byte[] bytes) { var entry = zip.CreateEntry(name, CompressionLevel.Optimal); using var stream = entry.Open(); stream.Write(bytes); }
                Add("fiscal.db", await File.ReadAllBytesAsync(temporary));
                foreach (var file in Directory.GetFiles(runtime.DataPath, "*.protected")) { var name = Path.GetFileNameWithoutExtension(file); Add("secrets/" + name, secrets.Read(name)); }
                Add("manifest.json", Encoding.UTF8.GetBytes(Json.Write(new { runtime.Mode, runtime.Version, createdUtc = DateTimeOffset.UtcNow, restoreRequiresIndependentReconciliation = true })));
            }
            return Encrypt(zipBytes.ToArray(), password);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    });
    public static byte[] Encrypt(byte[] content, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16); var nonce = RandomNumberGenerator.GetBytes(12);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, 600000, HashAlgorithmName.SHA256, 32);
        try { using var aes = new AesGcm(key, 16); var cipher = new byte[content.Length]; var tag = new byte[16]; aes.Encrypt(nonce, content, cipher, tag, "SEFBK1"u8); return [.. "SEFBK1"u8.ToArray(), .. salt, .. nonce, .. tag, .. cipher]; }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(content); }
    }
    public static byte[] Decrypt(byte[] file, string password)
    {
        if (file.Length < 50 || !file.AsSpan(0, 6).SequenceEqual("SEFBK1"u8)) throw new RuleException("Invalid backup format.");
        var key = Rfc2898DeriveBytes.Pbkdf2(password, file.AsSpan(6, 16), 600000, HashAlgorithmName.SHA256, 32);
        try { using var aes = new AesGcm(key, 16); var plain = new byte[file.Length - 50]; aes.Decrypt(file.AsSpan(22, 12), file.AsSpan(50), file.AsSpan(34, 16), plain, "SEFBK1"u8); return plain; }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    public static void Restore(byte[] file, string password, RuntimeOptions runtime, SecretStore secrets)
    {
        // CLI-only, with exclusive application lock held; never overwrite an existing installation.
        if (File.Exists(Path.Combine(runtime.DataPath, "fiscal.db")) || Directory.GetFiles(runtime.DataPath, "*.protected").Length > 0) throw new RuleException("Restore destination must be a new empty data root. Existing installation is preserved.");
        var bytes = Decrypt(file, password);
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var manifest = zip.GetEntry("manifest.json") ?? throw new RuleException("Missing backup manifest.");
            using var reader = new StreamReader(manifest.Open()); using var doc = System.Text.Json.JsonDocument.Parse(reader.ReadToEnd());
            if (doc.RootElement.GetProperty("mode").GetString() != runtime.Mode) throw new RuleException("Backup environment mismatch.");
            var db = zip.GetEntry("fiscal.db") ?? throw new RuleException("Missing database.");
            new Continuity(runtime, secrets).Block("RESTORED BACKUP: issuance disabled until all later receipts, counters and queue entries are reconciled against independent records. No self-service unlock is available.");
            foreach (var entry in zip.Entries.Where(x => x.FullName.StartsWith("secrets/", StringComparison.Ordinal)))
            {
                var name = entry.FullName[8..]; if (name.Length == 0 || name.Any(x => !char.IsAsciiLetterOrDigit(x) && x != '-')) throw new RuleException("Invalid secret entry.");
                using var stream = entry.Open(); using var m = new MemoryStream(); stream.CopyTo(m); secrets.Write(name, m.ToArray());
            }
            using var source = db.Open(); using var output = new FileStream(Path.Combine(runtime.DataPath, "fiscal.db"), FileMode.CreateNew, FileAccess.Write, FileShare.None); source.CopyTo(output); output.Flush(true);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
