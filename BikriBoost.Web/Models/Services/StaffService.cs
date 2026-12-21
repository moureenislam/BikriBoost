using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using static BikriBoost.Web.Models.Data.ReferenceData.RoleNames;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 15 · Roles (staff accounts and their roles).
///
/// Role-based access itself — what each of the four roles can do — was already enforced everywhere
/// by [Authorize(Roles = ...)] before this feature. What was missing was a screen for the Owner to
/// actually assign or change a staff member's role. This works directly against ASP.NET Identity's
/// own role tables (Roles / UserRoles, already present via IdentityDbContext) rather than
/// UserManager, so it stays a plain, testable service like every other one in this project.
/// The Owner can also add a staff account and switch an account off or back on. A switched-off
/// account cannot sign in, and an existing session is signed out on its next request (AppController).
/// Every change is written to the audit log (Feature 15's other half).
/// </summary>
public class StaffService(AppDbContext db, ICurrentMerchant currentMerchant, AuditService audit)
{
    public static readonly string[] AssignableRoles = [Owner, Moderator, WarehouseClerk, Marketer];
    private static readonly PasswordHasher<AppUser> Hasher = new();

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

    /// <summary>Creates a staff account in the current shop with one role. Same password rules as sign-up.</summary>
    public async Task<AppUser> AddStaffAsync(string fullName, string email, string password, string role, string addedByUserId)
    {
        fullName = (fullName ?? "").Trim();
        email = (email ?? "").Trim();
        if (fullName == "") throw new RuleViolationException("Enter the staff member's name.");
        if (email == "" || !new EmailAddressAttribute().IsValid(email)) throw new RuleViolationException("Enter a valid email address.");
        if (!AssignableRoles.Contains(role)) throw new RuleViolationException("Choose a role.");
        CheckPassword(password);

        var merchantId = currentMerchant.MerchantId ?? throw new RuleViolationException("Sign in to a shop first.");
        var normalized = email.ToUpperInvariant();
        if (await db.Users.AnyAsync(u => u.NormalizedEmail == normalized || u.NormalizedUserName == normalized))
            throw new RuleViolationException("An account with this email already exists.");
        var roleRow = await db.Roles.FirstOrDefaultAsync(r => r.Name == role)
            ?? throw new RuleViolationException("That role does not exist.");

        var user = new AppUser
        {
            UserName = email, NormalizedUserName = normalized,
            Email = email, NormalizedEmail = normalized, EmailConfirmed = true,
            FullName = fullName, MerchantId = merchantId, IsActive = true,
            LockoutEnabled = true, SecurityStamp = Guid.NewGuid().ToString(),
        };
        user.PasswordHash = Hasher.HashPassword(user, password);
        db.Users.Add(user);
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = roleRow.Id });
        await db.SaveChangesAsync();

        await audit.LogAsync(addedByUserId, AuditAction.Create, "Staff", user.Id, new { fullName, email, role });
        return user;
    }

    /// <summary>Switches an account off (cannot sign in) or back on. The Owner cannot switch themselves off.</summary>
    public async Task SetActiveAsync(string targetUserId, bool active, string changedByUserId)
    {
        if (targetUserId == changedByUserId && !active)
            throw new RuleViolationException("You cannot switch off your own account.");

        var merchantId = currentMerchant.MerchantId ?? throw new RuleViolationException("Sign in to a shop first.");
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == targetUserId && u.MerchantId == merchantId)
            ?? throw new RuleViolationException("Staff member not found in this shop.");
        if (user.IsActive == active)
            throw new RuleViolationException($"{user.FullName}'s account is already {(active ? "on" : "off")}.");

        user.IsActive = active;
        user.SecurityStamp = Guid.NewGuid().ToString(); // invalidates any open session
        // Second guard: Identity itself refuses the password while the account is off.
        user.LockoutEnabled = true;
        user.LockoutEnd = active ? null : DateTimeOffset.MaxValue;
        user.AccessFailedCount = 0;
        await db.SaveChangesAsync();

        await audit.LogAsync(changedByUserId, AuditAction.Update, "Staff", targetUserId,
            new { user.FullName, isActive = active });
    }

    /// <summary>Mirrors ASP.NET Identity's default password rules (Program.cs sets the length to 8).</summary>
    private static void CheckPassword(string? password)
    {
        password ??= "";
        if (password.Length < 8 || !password.Any(char.IsUpper) || !password.Any(char.IsLower)
            || !password.Any(char.IsDigit) || password.All(char.IsLetterOrDigit))
            throw new RuleViolationException(
                "The password needs at least 8 characters, with an upper-case letter, a lower-case letter, a digit and a symbol.");
    }
}
