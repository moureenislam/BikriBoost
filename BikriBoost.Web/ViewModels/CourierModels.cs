using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
namespace BikriBoost.Web.ViewModels;

public sealed record CourierIndex(List<District> Districts, CourierAdvice Advice, List<Order> Waiting, Dictionary<int, CourierAdvice> AdviceByDistrict);
