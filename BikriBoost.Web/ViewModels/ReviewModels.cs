using BikriBoost.Web.Models.Entities;
namespace BikriBoost.Web.ViewModels;

public sealed record ReviewIndex(List<Order> Delivered, Dictionary<int, ReviewInvite> Invites, List<Review> Reviews, string ShopSlug);
