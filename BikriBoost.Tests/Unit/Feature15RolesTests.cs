using BikriBoost.Web.Models.Services;

namespace BikriBoost.Tests.Unit;

/// <summary>Feature 15 (first half) · Roles — assigning/changing a staff member's role.</summary>
public class Feature15RolesTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public Feature15RolesTests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task A_staff_member_with_no_role_starts_out_that_way()
    {
        var staff = await _s.Staff.ListStaffAsync(); // current shop is Shop1 (Owner1, Moderator1)
        var mod = staff.Single(s => s.User.Id == TestDb.Moderator1);
        Assert.Null(mod.Role);
    }

    [Fact]
    public async Task Assigning_a_role_shows_up_in_the_staff_list()
    {
        await _s.Staff.ChangeRoleAsync(TestDb.Moderator1, "WarehouseClerk", TestDb.Owner1);

        var staff = await _s.Staff.ListStaffAsync();
        Assert.Equal("WarehouseClerk", staff.Single(s => s.User.Id == TestDb.Moderator1).Role);
    }

    [Fact]
    public async Task Reassigning_replaces_the_old_role_rather_than_adding_a_second_one()
    {
        await _s.Staff.ChangeRoleAsync(TestDb.Moderator1, "WarehouseClerk", TestDb.Owner1);
        await _s.Staff.ChangeRoleAsync(TestDb.Moderator1, "Marketer", TestDb.Owner1);

        Assert.Equal("Marketer", (await _s.Staff.ListStaffAsync()).Single(s => s.User.Id == TestDb.Moderator1).Role);
    }

    [Fact]
    public async Task Assigning_the_role_someone_already_has_is_refused()
    {
        await _s.Staff.ChangeRoleAsync(TestDb.Moderator1, "WarehouseClerk", TestDb.Owner1);
        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Staff.ChangeRoleAsync(TestDb.Moderator1, "WarehouseClerk", TestDb.Owner1));
        Assert.Contains("already has", e.Message);
    }

    [Fact]
    public async Task An_owner_cannot_change_their_own_role()
    {
        var e = await Assert.ThrowsAsync<RuleViolationException>(() =>
            _s.Staff.ChangeRoleAsync(TestDb.Owner1, "Moderator", TestDb.Owner1));
        Assert.Contains("cannot change your own role", e.Message);
    }

    [Fact]
    public async Task Changing_a_role_writes_an_audit_entry()
    {
        await _s.Staff.ChangeRoleAsync(TestDb.Moderator1, "Marketer", TestDb.Owner1);

        var events = await _s.Audit.ListAsync(entityType: "StaffRole");
        Assert.Single(events);
        Assert.Equal(TestDb.Owner1, events[0].UserId);
    }
}
