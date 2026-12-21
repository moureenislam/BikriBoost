using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;

namespace BikriBoost.Web.ViewModels;

/// <summary>Risk/Queue: Medium and High orders still waiting to ship (Feature 6).</summary>
public class RiskQueueViewModel
{
    public List<RiskQueueRow> Rows { get; set; } = [];
}

public record RiskQueueRow(int OrderId, string OrderNumber, string Customer, decimal Total, int Score, RiskLevel Level,
    List<RiskScorer.Factor> Factors, bool Locked, decimal AdvanceDue, string? OverrideReason, OrderStatus Status);
