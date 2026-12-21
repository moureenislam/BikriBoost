using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Tests.Unit;

/// <summary>Feature 13 · disciplinary deductions and corrected runs keeping their commission.</summary>
public class Feature13CorrectionTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public Feature13CorrectionTests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    /// <summary>Moderator on Tk 26,000 with 2% commission, and one settled order credited to them.</summary>
    private async Task<decimal> SalaryAndCommissionAsync()
    {
        await _s.Payroll.SetSalaryStructureAsync(TestDb.Moderator1, 26000m, 150m, 26, 2m, new DateOnly(2026, 1, 1));
        var order = await _s.NewOrderAsync(userId: TestDb.Moderator1);
        var tracked = await _s.Db.Orders.FirstAsync(o => o.Id == order.Id);
        tracked.Status = OrderStatus.Settled;
        await _s.Db.SaveChangesAsync();
        await _s.Commissions.CreditForSettledOrderAsync(order.Id);
        return (await _s.Db.CommissionEntries.SingleAsync()).Amount;
    }

    private async Task<Payslip> ModeratorPayslipAsync(int runId) =>
        await _s.Db.Payslips.AsNoTracking().SingleAsync(p => p.PayrollRunId == runId && p.UserId == TestDb.Moderator1);

    [Fact]
    public async Task Correcting_an_approved_run_keeps_the_commission_exactly_once()
    {
        var commission = await SalaryAndCommissionAsync();
        var original = await _s.Payroll.CreateRunAsync(2026, 1, TestDb.Owner1);
        await _s.Payroll.ApproveRunAsync(original.Id, TestDb.Owner1);
        Assert.Equal(CommissionStatus.Paid, (await _s.Db.CommissionEntries.AsNoTracking().SingleAsync()).Status);

        var corrected = await _s.Payroll.CorrectRunAsync(original.Id, TestDb.Owner1);

        var payslip = await ModeratorPayslipAsync(corrected.Id);
        Assert.Equal(commission, payslip.CommissionTotal);
        var entry = await _s.Db.CommissionEntries.AsNoTracking().SingleAsync();
        Assert.Equal(payslip.Id, entry.PayslipId);
        Assert.Equal(CommissionStatus.Credited, entry.Status); // Paid again when the corrected run is approved

        await _s.Payroll.ApproveRunAsync(corrected.Id, TestDb.Owner1);
        Assert.Equal(CommissionStatus.Paid, (await _s.Db.CommissionEntries.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task A_disciplinary_deduction_lowers_net_pay_on_a_draft()
    {
        await SalaryAndCommissionAsync();
        var run = await _s.Payroll.CreateRunAsync(2026, 1, TestDb.Owner1);
        var before = await ModeratorPayslipAsync(run.Id);

        await _s.Payroll.AddDeductionAsync(before.Id, 500m, "Late three times");

        var after = await ModeratorPayslipAsync(run.Id);
        Assert.Equal(before.Deductions + 500m, after.Deductions);
        Assert.Equal(before.NetPay - 500m, after.NetPay);
    }

    [Fact]
    public async Task A_deduction_needs_a_reason_a_positive_amount_and_a_draft_run()
    {
        await SalaryAndCommissionAsync();
        var run = await _s.Payroll.CreateRunAsync(2026, 1, TestDb.Owner1);
        var payslip = await ModeratorPayslipAsync(run.Id);

        var noReason = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Payroll.AddDeductionAsync(payslip.Id, 100m, "  "));
        Assert.Contains("reason", noReason.Message);
        var zero = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Payroll.AddDeductionAsync(payslip.Id, 0m, "x"));
        Assert.Contains("more than Tk 0", zero.Message);
        var tooMuch = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Payroll.AddDeductionAsync(payslip.Id, 1_000_000m, "x"));
        Assert.Contains("cannot be more than the net pay", tooMuch.Message);

        await _s.Payroll.ApproveRunAsync(run.Id, TestDb.Owner1);
        var locked = await Assert.ThrowsAsync<RuleViolationException>(() => _s.Payroll.AddDeductionAsync(payslip.Id, 100m, "late"));
        Assert.Contains("Draft", locked.Message);
    }
}
