using BikriBoost.Web.Models.Entities;
namespace BikriBoost.Web.ViewModels;

public sealed record InvoiceIndex(List<Order> Orders, Dictionary<int, Invoice> LatestByOrder, Invoice? Selected, List<PaymentClaim> Claims);
