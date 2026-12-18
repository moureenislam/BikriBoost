namespace BikriBoost.Web.ViewModels;

public class CommissionLedgerViewModel
{
    public List<(string UserId, string Name, decimal Credited, decimal Paid)> Rows { get; set; } = [];
}
