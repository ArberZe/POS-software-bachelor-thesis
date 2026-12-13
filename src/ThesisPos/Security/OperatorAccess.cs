using System.Security.Claims;
using ThesisPos.Domain;
using ThesisPos.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ThesisPos.Security;

public sealed class OperatorAccess(Administration admin, IFiscalClock clock)
{
    public static bool ValidPin(string? pin) => pin is { Length: 6 } && pin.All(c => c is >= '0' and <= '9');
    private bool Check(Operator? user, string? hash, string secret)
    {
        if (user == null || !user.Active || user.LockedUntil > clock.UtcNow.ToUnixTimeSeconds()) return false;
        if (string.IsNullOrEmpty(hash) || new PasswordHasher<Operator>().VerifyHashedPassword(user, hash, secret) == PasswordVerificationResult.Failed)
        {
            user.FailedLogins++;
            if (user.FailedLogins >= 5) { user.LockedUntil = clock.UtcNow.AddMinutes(15).ToUnixTimeSeconds(); user.FailedLogins = 0; }
            return false;
        }
        user.FailedLogins = 0; user.LockedUntil = 0; return true;
    }
    public Task<Operator?> AuthenticatePin(string username, string pin) => admin.Write("login", "PinLoginAttempt", new { username = username.Trim().ToLowerInvariant() }, async db =>
    {
        var user = await db.Operators.SingleOrDefaultAsync(x => x.Username == username.Trim().ToLowerInvariant());
        return Check(user, user?.PinHash, pin) ? user : null;
    });
    public Task<Operator?> EnrollPin(string username, string password, string pin) => admin.Write("login", "PinEnrollmentAttempt", new { username = username.Trim().ToLowerInvariant() }, async db =>
    {
        if (!ValidPin(pin)) throw new RuleException("pinSixDigits");
        var user = await db.Operators.SingleOrDefaultAsync(x => x.Username == username.Trim().ToLowerInvariant());
        if (user?.PinHash != null || !Check(user, user?.PasswordHash, password)) return null;
        SetPin(user!, pin); return user;
    });
    public Task<bool> ChangePin(int id, string current, string pin, string actor) => admin.Write(actor, "PinChanged", new { id }, async db =>
    {
        if (!ValidPin(pin)) throw new RuleException("pinSixDigits");
        var user = await db.Operators.FindAsync(id);
        if (!Check(user, user?.PinHash, current)) return false;
        SetPin(user!, pin); return true;
    });
    public static void SetPin(Operator user, string pin)
    {
        if (!ValidPin(pin)) throw new RuleException("pinSixDigits");
        user.PinHash = new PasswordHasher<Operator>().HashPassword(user, pin);
        user.PasswordHash = ""; user.FailedLogins = 0; user.LockedUntil = 0;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
    }
    public Task<Operator?> Authenticate(string username, string password) => admin.Write("login", "LoginAttempt", new { username = username.Trim().ToLowerInvariant() }, async db =>
    {
        var user = await db.Operators.SingleOrDefaultAsync(x => x.Username == username.Trim().ToLowerInvariant());
        if (user == null || user.PinHash != null || !user.Active || user.LockedUntil > clock.UtcNow.ToUnixTimeSeconds()) return null;
        if (new PasswordHasher<Operator>().VerifyHashedPassword(user, user.PasswordHash, password) == PasswordVerificationResult.Failed)
        { user.FailedLogins++; if (user.FailedLogins >= 5) { user.LockedUntil = clock.UtcNow.AddMinutes(15).ToUnixTimeSeconds(); user.FailedLogins = 0; } return null; }
        user.FailedLogins = 0; user.LockedUntil = 0; return user;
    });
    public static ClaimsPrincipal Principal(Operator user) => new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Name, user.Username), new Claim(ClaimTypes.GivenName, user.Name), new Claim(ClaimTypes.Role, user.Role), new Claim("stamp", user.SecurityStamp) }, CookieAuthenticationDefaults.AuthenticationScheme));
}
public sealed class CookieValidation(IDbContextFactory<FiscalDb> factory) : CookieAuthenticationEvents
{
    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        await using var db = await factory.CreateDbContextAsync();
        var id = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = int.TryParse(id, out var i) ? await db.Operators.FindAsync(i) : null;
        if (user == null || !user.Active || context.Principal?.FindFirstValue("stamp") != user.SecurityStamp) { context.RejectPrincipal(); await context.HttpContext.SignOutAsync(); }
    }
}
