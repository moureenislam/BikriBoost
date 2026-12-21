using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;

namespace BikriBoost.Web.ViewModels;

/// <summary>FraudRegistry/Index: this shop's reports and a phone lookup (Feature 7).</summary>
public class FraudRegistryViewModel
{
    public List<(FraudReport Report, string OrderNumber, string MaskedPhone)> MyReports { get; set; } = [];
    public string? LookupPhone { get; set; }
    public string? LookupError { get; set; }
    public RegistryLookup? Lookup { get; set; }
    public bool IsOwner { get; set; }
}
