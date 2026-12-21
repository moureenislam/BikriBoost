using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 15 (first half) · Roles.
///
/// Role-based access itself — what each of the four roles can do — was already enforced everywhere
/// by [Authorize(Roles = ...)] before this feature. What was missing was a screen for the Owner to
/// actually assign or change a staff member's role. This works directly against ASP.NET Identity's
/// own role tables (Roles / UserRoles, already present via IdentityDbContext) rather than
/// UserManager, so it stays a plain, testable service like every other one in this project.
/// Every change is written to the audit log (Feature 15's other half).
/// </summary>
public class StaffService(AppDbContext db, ICurrentMerchant currentMerchant, AuditService audit)
{
    public static readonly string[] AssignableRoles = [Owner, Moderator, WarehouseClerk, Marketer];

    public async Task<List<(AppUser User, string? Role)>> ListStaffAsync()
    {
        var merchantId = currentMerchant.MerchantId ?? throw new RuleViolationException("Sign in to a shop first.");
        var staff = await db.Users.Where(u => u.MerchantId == merchantId).OrderBy(u => u.FullName).ToListAsync();
        var staffIds = staff.Select(s => s.Id).ToList();

        var userRoles = await db.UserRoles.Where(ur => staffIds.Contains(ur.UserId)).ToListAsync();
        var roleNames = await db.Roles.ToDictionaryAsync(r => r.Id, r => r.Name);

        return staff.Select(u =>
        {
            var roleId = userRoles.FirstOrDefault(ur => ur.UserId == u.Id)?.RoleId;
            var roleName = roleId is not null && roleNames.TryGetValue(roleId, out var n) ? n : null;
            return (u, roleName);
        }).ToList();
    }

    public async Task ChangeRoleAsync(string targetUserId, string newRole, string changedByUserId)
    {
        if (!AssignableRoles.Contains(newRole)) throw new RuleViolationException("Not a recognised role.");
        if (targetUserId == changedByUserId) throw new RuleViolationException("You cannot change your own role.");

        var merchantId = currentMerchant.MerchantId ?? throw new RuleViolationException("Sign in to a shop first.");
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == targetUserId && u.MerchantId == merchantId)
            ?? throw new RuleViolationException("Staff member not found in this shop.");
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Name == newRole)
            ?? throw new RuleViolationException("That role does not exist.");

        var existing = await db.UserRoles.Where(ur => ur.UserId == targetUserId).ToListAsync();
        string? previousRoleName = null;
        if (existing.Count > 0)
            previousRoleName = (await db.Roles.FirstOrDefaultAsync(r => r.Id == existing[0].RoleId))?.Name;
        if (previousRoleName == newRole)
            throw new RuleViolationException($"{user.FullName} already has the {newRole} role.");

        db.UserRoles.RemoveRange(existing);
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = targetUserId, RoleId = role.Id });
        await db.SaveChangesAsync();

        await audit.LogAsync(changedByUserId, AuditAction.Update, "StaffRole", targetUserId,
            new { user.FullName, from = previousRoleName, to = newRole });
    }
}
