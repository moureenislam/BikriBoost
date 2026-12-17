using BikriBoost.Web.Models.Entities;
namespace BikriBoost.Web.ViewModels;

public sealed record TrackingIndex(List<Shipment> Shipments, HashSet<int> WithActiveLink, Shipment? Selected, List<TrackingToken> Tokens, Merchant Merchant);
