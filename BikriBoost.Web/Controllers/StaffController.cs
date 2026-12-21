using BikriBoost.Web.Models.Services;
using BikriBoost.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Controllers;

/// <summary>Feature 15 · Roles &amp; Audit Log. Owner-only: add staff, change roles, switch accounts off/on.</summary>
[Authorize(Roles = Owner)]
public class StaffController(StaffService staff) : AppController
{
    public async Task<IActionResult> Index()
    {
        var rows = await staff.ListStaffAsync();
        return View(new StaffIndexViewModel
        {
            Staff = rows.Select(r => (r.User.Id, r.User.FullName, r.User.Email, r.Role, r.User.IsActive)).ToList(),
            AssignableRoles = StaffService.AssignableRoles,
            CurrentUserId = UserId,
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(string fullName, string email, string password, string role)
    {
        await TryRunAsync(() => staff.AddStaffAsync(fullName, email, password, role, UserId),
            $"Account created for {fullName}. They can sign in with {email} and the password you set.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangeRole(string targetUserId, string newRole)
    {
        await TryRunAsync(() => staff.ChangeRoleAsync(targetUserId, newRole, UserId), "Role updated.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SetActive(string targetUserId, bool active)
    {
        await TryRunAsync(() => staff.SetActiveAsync(targetUserId, active, UserId),
            active ? "Account switched back on." : "Account switched off. That person can no longer sign in.");
        return RedirectToAction(nameof(Index));
    }
}
