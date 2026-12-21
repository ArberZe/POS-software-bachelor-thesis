using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ThesisPos.Infrastructure;

namespace ThesisPos.Pages;

[Authorize(Policy = "Manage")]
public sealed class DemoModel(RuntimeOptions runtime) : PageModel
{
    public IActionResult OnGet() => runtime.Simulation ? Page() : NotFound();
}
