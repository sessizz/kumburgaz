using System.Security.Claims;
using Kumburgaz.Web.Data;
using Kumburgaz.Web.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Kumburgaz.Web.Areas.Identity.Pages.Account;

public class LogoutModel(
    SignInManager<ApplicationUser> signInManager,
    ApplicationDbContext db) : PageModel
{
    public async Task<IActionResult> OnPost(string? returnUrl = null, string? pushEndpoint = null)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!string.IsNullOrWhiteSpace(userId) && !string.IsNullOrWhiteSpace(pushEndpoint))
        {
            var existing = await db.PushSubscriptions
                .FirstOrDefaultAsync(x => x.UserId == userId && x.Endpoint == pushEndpoint);
            if (existing is not null)
            {
                db.PushSubscriptions.Remove(existing);
                await db.SaveChangesAsync();
            }
        }

        await signInManager.SignOutAsync();
        return RedirectToPage("/Account/Login");
    }
}
