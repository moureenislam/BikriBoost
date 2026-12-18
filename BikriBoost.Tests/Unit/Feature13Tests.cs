using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Tests.Unit;

/// <summary>Feature 13 · Payroll — built from attendance (12) and commission (14).</summary>
public class Feature13Tests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public Feature13Tests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    /// <summary>20 Present, 2 HalfDay, 3 Absent, 120 minutes overtime total, all in January 2026.</summary>
    private async Task SeedJanuaryAttendanceAsync()
    {
        var day = new DateOnly(2026, 1, 1);
        for (var i = 0; i < 20; i++)
            _s.Db.AttendanceRecords.Add(new AttendanceRecord { UserId = TestDb.Moderator1, Date = day.AddDays(i), Status = AttendanceStatus.Present, OvertimeMinutes = i < 2 ? 60 : 0 });
        for (var i = 20; i < 22; i++)
            _s.Db.AttendanceRecords.Add(new AttendanceRecord { UserId = TestDb.Moderator1, Date = day.AddDays(i), Status = AttendanceStatus.HalfDay });
        for (var i = 22; i < 25; i++)
            _s.Db.AttendanceRecords.Add(new AttendanceRecord { UserId = TestDb.Moderator1, Date = day.AddDays(i), Status = AttendanceStatus.Absent });
        await _s.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task Setting_a_new_salary_structure_deactivates_the_old_one()
    {
        var first = await _s.Payroll.SetSalaryStructureAsync(TestDb.Moderator1, 25000m, 150m, 26, 3m, new DateOnly(2026, 1, 1));
        var second = await _s.Payroll.SetSalaryStructureAsync(TestDb.Moderator1, 30000m, 200m, 25, 5m, new DateOnly(2026, 2, 1));

        var reread = await _s.Db.SalaryStructures.AsNoTracking().ToListAsync();
        Assert.False(reread.Single(s => s.Id == first.Id).IsActive);
        Assert.True(reread.Single(s => s.Id == second.Id).IsActive);
    }

    [Fact]
    public async Task A_payroll_run_computes_pay_from_attendance()
    {
        await SeedJanuaryAttendanceAsync();
        await _s.Payroll.SetSalaryStructureAsync(TestDb.Moderator1, 30000m, 200m, 25, 5m, new DateOnly(2026, 1, 1));

        var run = await _s.Payroll.CreateRunAsync(2026, 1, TestDb.Owner1);
        var payslip = (await _s.Payroll.GetRunAsync(run.Id))!.Payslips.Single(p => p.UserId == TestDb.Moderator1);

        Assert.Equal(22, payslip.DaysWorked);       // 20 Present + 2 HalfDay
        Assert.Equal(3, payslip.UnpaidAbsences);
        Assert.Equal(2m, payslip.OvertimeHours);     // 120 minutes
        Assert.Equal(400m, payslip.OvertimePay);     // 2h * 200
        Assert.Equal(4800m, payslip.Deductions);     // dailyRate 1200 * 3 absences + 600 * 2 half-days
        Assert.Equal(0m, payslip.CommissionTotal);
        Assert.Equal(25600m, payslip.NetPay);        // 30000 - 4800 + 400
    }

    [Fact]
    public async Task Commission_already_credited_is_pulled_into_the_run_and_linked()
    {
        await SeedJanuaryAttendanceAsync();
        await _s.Payroll.SetSalaryStructureAsync(TestDb.Moderator1, 30000m, 200m, 25, 5m, new DateOnly(2026, 1, 1));
        var order = await _s.NewOrderAsync(userId: TestDb.Moderator1);
        _s.Db.Orders.First(o => o.Id == order.Id).Status = OrderStatus.Settled; // F9 is not in this repo yet; set directly
        await _s.Db.SaveChangesAsync();
        await _s.Commissions.CreditForSettledOrderAsync(order.Id);

        var run = await _s.Payroll.CreateRunAsync(2026, 1, TestDb.Owner1);
        var payslip = (await _s.Payroll.GetRunAsync(run.Id))!.Payslips.Single(p => p.UserId == TestDb.Moderator1);
        Assert.True(payslip.CommissionTotal > 0);

        var entry = await _s.Db.CommissionEntries.AsNoTracking().FirstAsync(c => c.OrderId == order.Id);
        Assert.Equal(payslip.Id, entry.PayslipId);
        Assert.Equal(CommissionStatus.Credited, entry.Status); // still Credited until the run is Approved

        await _s.Payroll.ApproveRunAsync(run.Id, TestDb.Owner1);
        entry = await _s.Db.CommissionEntries.AsNoTracking().FirstAsync(c => c.OrderId == order.Id);
        Assert.Equal(CommissionStatus.Paid, entry.Status);
    }

    [Fact]
    public async Task A_second_run_for_the_same_period_is_refused_unless_the_first_is_superseded()
    {
        await _s.Payroll.CreateRunAsync(2026, 1, TestDb.Owner1);
        var e = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Payroll.CreateRunAsync(2026, 1, TestDb.Owner1));
        Assert.Contains("already exists", e.Message);
    }

    [Fact]
    public async Task Approving_a_run_locks_it_and_cannot_be_approved_twice()
    {
        var run = await _s.Payroll.CreateRunAsync(2026, 1, TestDb.Owner1);
        await _s.Payroll.ApproveRunAsync(run.Id, TestDb.Owner1);

        var e = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Payroll.ApproveRunAsync(run.Id, TestDb.Owner1));
        Assert.Contains("Draft run can be approved", e.Message);
    }

    [Fact]
    public async Task Correcting_a_run_supersedes_the_old_one_and_opens_a_new_draft()
    {
        var original = await _s.Payroll.CreateRunAsync(2026, 1, TestDb.Owner1);
        var corrected = await _s.Payroll.CorrectRunAsync(original.Id, TestDb.Owner1);

        Assert.Equal(PayrollRunStatus.Superseded, (await _s.Db.PayrollRuns.AsNoTracking().FirstAsync(r => r.Id == original.Id)).Status);
        Assert.Equal(original.Id, corrected.SupersedesRunId);
        Assert.Equal(PayrollRunStatus.Draft, corrected.Status);
    }
}
