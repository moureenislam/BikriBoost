using BikriBoost.Web.Models.Entities;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace BikriBoost.Web.ViewModels;

/// <summary>Settlements/Index: upload a courier sheet, past sheets and missing parcels (Feature 9).</summary>
public class SettlementsIndexViewModel
{
    public List<SettlementBatch> Batches { get; set; } = [];
    public SelectList Couriers { get; set; } = null!;
    public List<Order> MissingParcels { get; set; } = [];
    public bool IsOwner { get; set; }
}

/// <summary>Settlements/Review: every line of one uploaded sheet and what was wrong with it.</summary>
public class SettlementReviewViewModel
{
    public SettlementBatch Batch { get; set; } = null!;
    public List<(SettlementLine Line, Discrepancy? Problem, string? OrderNumber, int? OrderId)> Lines { get; set; } = [];
}
