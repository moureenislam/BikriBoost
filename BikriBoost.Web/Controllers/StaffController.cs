using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Controllers;

/// <summary>Feature 15 · Roles &amp; Audit Log. Owner-only: view staff and change roles.</summary>
[Authorize(Roles = Owner)]
public class StaffController(StaffService staff) : AppController
{
    public async Task<IActionResult> Index()
    {
        var rows = await staff.ListStaffAsync();
        return View(new StaffIndexViewModel
        {
            Staff = rows.Select(r => (r.User.Id, r.User.FullName, r.User.Email, r.Role)).ToList(),
            AssignableRoles = StaffService.AssignableRoles,
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangeRole(string targetUserId, string newRole)
    {
        await TryRunAsync(() => staff.ChangeRoleAsync(targetUserId, newRole, UserId), "Role updated.");
        return RedirectToAction(nameof(Index));
    }
}
