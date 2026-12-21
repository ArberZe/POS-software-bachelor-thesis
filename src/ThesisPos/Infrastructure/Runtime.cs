using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace ThesisPos.Infrastructure;

public sealed class RuntimeOptions
{
    public string Mode { get; }
    public string DataPath { get; }
    public string Version => "0.1.0-candidate";
    public bool Simulation => Mode == "Simulation";
    public bool ContinuityAnchorEnabled { get; }
    public bool SplitPaymentsEnabled { get; }
    public RuntimeOptions(IConfiguration configuration, string contentRoot)
    {
        Mode = configuration["Leva:Mode"] ?? throw new InvalidOperationException("Set Leva:Mode in appsettings.json.");
        ContinuityAnchorEnabled = configuration.GetValue<bool>("Leva:Features:ContinuityAnchorEnabled");
        SplitPaymentsEnabled = configuration.GetValue<bool>("Leva:Features:SplitPaymentsEnabled");
        if (Mode is not ("Simulation" or "Test"))
            throw new InvalidOperationException("This candidate cannot issue production receipts. ATK certification is pending.");
        var dataRoot = configuration["Leva:DataRoot"];
        if (string.IsNullOrWhiteSpace(dataRoot))
            throw new InvalidOperationException("Set Leva:DataRoot in appsettings.json.");
        DataPath = Path.GetFullPath(Path.Combine(dataRoot, Mode), contentRoot);
        Directory.CreateDirectory(DataPath);
        if (OperatingSystem.IsWindows())
        {
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { WindowsIdentity.GetCurrent().User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
                acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(DataPath).SetAccessControl(acl);
        }
        else
            throw new PlatformNotSupportedException("This release targets Windows and uses Windows DPAPI.");
    }
}
public sealed class SecretStore(RuntimeOptions options)
{
    // Compatibility: preserve DPAPI entropy so existing encrypted data remains readable.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Leva-sef/v1");
    public byte[] GetOrCreate(string name, int length = 32)
    {
        if (Exists(name))
            return Read(name);
        var value = RandomNumberGenerator.GetBytes(length);
        Write(name, value);
        return value;
    }
    public bool Exists(string name) => File.Exists(Path.Combine(options.DataPath, name + ".protected"));
    public void Write(string name, byte[] value)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        AtomicFile.Write(Path.Combine(options.DataPath, name + ".protected"), ProtectedData.Protect(value, Entropy, DataProtectionScope.CurrentUser));
    }
    public byte[] Read(string name)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        return ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(options.DataPath, name + ".protected")), Entropy, DataProtectionScope.CurrentUser);
    }
    public string Mac(string text) => Convert.ToHexString(HMACSHA256.HashData(GetOrCreate("integrity"), Encoding.UTF8.GetBytes(text)));
}
public static class AtomicFile
{
    public static void Write(string path, byte[] bytes)
    {
        var temp = path + ".new";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        File.Move(temp, path, true);
    }
}
public sealed class WriteGate
{
    public SemaphoreSlim Mutex { get; } = new(1, 1);
}
public interface IFiscalClock
{
    DateTimeOffset UtcNow
    {
        get;
    }
}
public sealed class FiscalClock : IFiscalClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
public static class KosovoTime
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Central European Standard Time");
    public static DateTimeOffset Local(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, Zone);
}
