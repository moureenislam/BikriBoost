using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Tests.Unit;

/// <summary>Feature 15 · adding staff accounts and switching them off/on.</summary>
public class Feature15StaffTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public Feature15StaffTests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task The_owner_can_add_a_staff_member_with_a_role()
    {
        var user = await _s.Staff.AddStaffAsync("Test Clerk", "test.clerk@demo.test", "Test@12345", "WarehouseClerk", TestDb.Owner1);

        var row = (await _s.Staff.ListStaffAsync()).Single(s => s.User.Id == user.Id);
        Assert.Equal("WarehouseClerk", row.Role);
        Assert.True(row.User.IsActive);
        Assert.Equal(TestDb.Shop1, row.User.MerchantId);
        Assert.NotNull(row.User.PasswordHash);
        Assert.NotEqual("Test@12345", row.User.PasswordHash); // stored hashed, never as plain text
        Assert.Single(await _s.Audit.ListAsync(entityType: "Staff"));
    }

    [Fact]
    public async Task A_duplicate_email_is_refused_whatever_its_case()
    {
        await _s.Staff.AddStaffAsync("First", "same@demo.test", "Test@12345", "Moderator", TestDb.Owner1);
        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Staff.AddStaffAsync("Second", "SAME@demo.test", "Test@12345", "Moderator", TestDb.Owner1));
        Assert.Contains("already exists", e.Message);
    }

    [Theory]
    [InlineData("short1!")]      // too short
    [InlineData("alllower1!")]   // no upper-case
    [InlineData("NoDigits!!")]   // no digit
    [InlineData("NoSymbol123")]  // no symbol
    public async Task A_weak_password_is_refused(string password)
    {
        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Staff.AddStaffAsync("Weak", "weak@demo.test", password, "Moderator", TestDb.Owner1));
        Assert.Contains("password", e.Message);
    }

    [Fact]
    public async Task Bad_name_email_or_role_is_refused()
    {
        await Assert.ThrowsAsync<RuleViolationException>(() => _s.Staff.AddStaffAsync(" ", "a@demo.test", "Test@12345", "Moderator", TestDb.Owner1));
        await Assert.ThrowsAsync<RuleViolationException>(() => _s.Staff.AddStaffAsync("A", "not-an-email", "Test@12345", "Moderator", TestDb.Owner1));
        await Assert.ThrowsAsync<RuleViolationException>(() => _s.Staff.AddStaffAsync("A", "a@demo.test", "Test@12345", "Boss", TestDb.Owner1));
    }

    [Fact]
    public async Task An_account_can_be_switched_off_and_on_and_each_change_is_logged()
    {
        await _s.Staff.SetActiveAsync(TestDb.Moderator1, false, TestDb.Owner1);
        var off = await _s.Db.Users.AsNoTracking().FirstAsync(u => u.Id == TestDb.Moderator1);
        Assert.False(off.IsActive);
        Assert.Equal(DateTimeOffset.MaxValue, off.LockoutEnd); // Identity also refuses the password

        var twice = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Staff.SetActiveAsync(TestDb.Moderator1, false, TestDb.Owner1));
        Assert.Contains("already off", twice.Message);

        await _s.Staff.SetActiveAsync(TestDb.Moderator1, true, TestDb.Owner1);
        var on = await _s.Db.Users.AsNoTracking().FirstAsync(u => u.Id == TestDb.Moderator1);
        Assert.True(on.IsActive);
        Assert.Null(on.LockoutEnd); // can sign in again straight away
        Assert.Equal(2, (await _s.Audit.ListAsync(entityType: "Staff")).Count);
    }

    [Fact]
    public async Task The_owner_cannot_switch_off_their_own_account()
    {
        var e = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Staff.SetActiveAsync(TestDb.Owner1, false, TestDb.Owner1));
        Assert.Contains("your own account", e.Message);
    }

    [Fact]
    public async Task Staff_from_another_shop_cannot_be_switched_off()
    {
        var e = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Staff.SetActiveAsync(TestDb.Owner2, false, TestDb.Owner1));
        Assert.Contains("not found in this shop", e.Message);
    }
}
