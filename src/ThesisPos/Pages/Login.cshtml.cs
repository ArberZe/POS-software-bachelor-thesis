using ThesisPos.Domain;
using ThesisPos.Infrastructure;
using ThesisPos.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace ThesisPos.Pages;
public sealed record LoginOperator(string Username, string Name, bool PinReady);
public sealed class LoginModel(OperatorAccess access, RuntimeOptions runtime, Administration admin, IDbContextFactory<FiscalDb> factory) : PageModel
{
    [BindProperty] public string Username { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
    [BindProperty] public string Pin { get; set; } = "";
    [BindProperty] public string ConfirmPin { get; set; } = "";
    public string? Error { get; set; }
    public bool Setup { get; set; }
    public List<LoginOperator> Operators { get; set; } = [];
    public string Mode => runtime.Mode;
    private async Task Load()
    {
        await using var db = await factory.CreateDbContextAsync();
        Operators = await db.Operators.Where(x => x.Active).OrderBy(x => x.Name).Select(x => new LoginOperator(x.Username, x.Name, x.PinHash != null)).ToListAsync();
    }
    public async Task OnGetAsync(bool setup = false) { Setup = setup; await Load(); }
    private async Task<IActionResult> Failure(string error, bool setup = false)
    {
        Error = error; Setup = setup; Password = ""; Pin = ""; ConfirmPin = "";
        ModelState.Clear(); await Load(); return Page();
    }
    private async Task<IActionResult> SignIn(Operator user)
    {
        await HttpContext.SignInAsync(OperatorAccess.Principal(user));
        await admin.Log(user.Username, "LoginSucceeded", new { user.Id, credential = "PIN" });
        return LocalRedirect("/");
    }
    public async Task<IActionResult> OnPostAsync()
    {
        if (string.IsNullOrWhiteSpace(Username) || Username.Length > 100 || !OperatorAccess.ValidPin(Pin)) return await Failure("pinLoginInvalid");
        var user = await access.AuthenticatePin(Username, Pin);
        return user == null ? await Failure("pinLoginInvalid") : await SignIn(user);
    }
    public async Task<IActionResult> OnPostSetupAsync()
    {
        if (string.IsNullOrWhiteSpace(Username) || Username.Length > 100 || string.IsNullOrEmpty(Password) || Password.Length > 200 || !OperatorAccess.ValidPin(Pin) || Pin != ConfirmPin) return await Failure("pinSetupInvalid", true);
        var user = await access.EnrollPin(Username, Password, Pin);
        if (user == null) return await Failure("pinSetupInvalid", true);
        var file = Path.Combine(runtime.DataPath, "initial-login.txt");
        if (user.Username == "admin" && System.IO.File.Exists(file)) System.IO.File.Delete(file);
        return await SignIn(user);
    }
    public async Task<IActionResult> OnPostLogoutAsync()
    {
        if (User.Identity?.IsAuthenticated == true) await admin.Log(User.Identity.Name!, "Logout", new { });
        await HttpContext.SignOutAsync(); return RedirectToPage();
    }
}

