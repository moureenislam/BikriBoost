using System.Net;
using BikriBoost.Tests.Integration;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.EntityFrameworkCore;
namespace BikriBoost.Tests.Unit;

public class Feature8Tests
{
    private static readonly Courier Pathao = new() { Id = 1, Name = "Pathao" }, Steadfast = new() { Id = 2, Name = "Steadfast" };
    private static readonly CourierHistory None = new(0, 0, null);

    [Fact]
    public void SuccessRateIsDeliveredOverFinishedParcels()
    {
        Assert.Equal(0.9m, new CourierHistory(90, 10, null).SuccessRate);
        Assert.Equal(0m, None.SuccessRate);
    }

    [Fact]
    public void EvidencePrefersDistrictThenShopThenDivision()
    {
        Assert.Equal(EvidenceSource.District, CourierRecommender.Choose(Pathao, new(18, 2, 30), new(25, 0, null), new(500, 50, 40), "Dhaka", 20).Source);
        Assert.Equal(EvidenceSource.ShopHistory, CourierRecommender.Choose(Pathao, new(5, 2, 30), new(19, 1, null), new(500, 50, 40), "Dhaka", 20).Source);
        Assert.Equal(EvidenceSource.Division, CourierRecommender.Choose(Pathao, new(5, 2, 30), new(3, 0, null), new(500, 50, 40), "Dhaka", 20).Source);
        var none = CourierRecommender.Choose(Pathao, new(5, 2, 30), new(3, 0, null), null, "Dhaka", 20);
        Assert.Equal(EvidenceSource.NotEnough, none.Source);
        Assert.Contains("Only 7", none.Reason);
    }

    [Fact]
    public void HigherSuccessWinsAndTiesGoToFasterCourier()
    {
        var slow = CourierRecommender.Choose(Pathao, new(90, 10, 60), None, null, "", 20);
        var fast = CourierRecommender.Choose(Steadfast, new(90, 10, 30), None, null, "", 20);
        Assert.Equal("Steadfast", CourierRecommender.Rank([slow, fast])[0].Courier.Name);
        var better = CourierRecommender.Choose(Pathao, new(95, 5, 60), None, null, "", 20);
        Assert.Equal("Pathao", CourierRecommender.Rank([fast, better])[0].Courier.Name);
    }

    [Fact]
    public void CourierWithoutEnoughDataNeverOutranksOneWithEnough()
    {
        var thin = CourierRecommender.Choose(Pathao, new(5, 0, 10), None, null, "", 20);
        var solid = CourierRecommender.Choose(Steadfast, new(60, 40, 50), None, null, "", 20);
        Assert.Equal("Steadfast", CourierRecommender.Rank([thin, solid])[0].Courier.Name);
    }

    [Fact]
    public async Task RecommendationUsesDistrictStatsShopParcelsAndDivisionFallback()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using var db = f.Db();
        var dhaka = await db.Districts.SingleAsync(d => d.NameEn == "Dhaka");
        var gazipur = await db.Districts.SingleAsync(d => d.NameEn == "Gazipur");
        db.DeliveryStats.AddRange(
            new DeliveryStat { DistrictId = dhaka.Id, CourierId = 1, Parcels = 100, Delivered = 80, Returned = 20, AvgDeliveryHours = 30 },
            new DeliveryStat { DistrictId = dhaka.Id, CourierId = 2, Parcels = 100, Delivered = 95, Returned = 5, AvgDeliveryHours = 40 },
            new DeliveryStat { DistrictId = gazipur.Id, CourierId = 3, Parcels = 4, Delivered = 4, Returned = 0, AvgDeliveryHours = 20 });
        await db.SaveChangesAsync();
        var s = new CourierRecommender(db);

        var inDhaka = await s.Recommend(dhaka.Id);
        Assert.Equal(2, inDhaka.Best!.Courier.Id);
        Assert.Equal(EvidenceSource.District, inDhaka.Best.Source);

        // Gazipur has almost no data, so Dhaka division totals decide; RedX's 4 parcels are not enough anywhere.
        var inGazipur = await s.Recommend(gazipur.Id);
        Assert.Equal(EvidenceSource.Division, inGazipur.Best!.Source);
        Assert.Equal(2, inGazipur.Best.Courier.Id);
        Assert.Equal(EvidenceSource.NotEnough, inGazipur.Ranked.Single(o => o.Courier.Id == 3).Source);
    }

    [Fact]
    public async Task ShopHistoryCountsOnlyThisShopsFinishedParcels()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        await using (var db = f.Db())
        {
            (await db.Merchants.SingleAsync(m => m.Id == 1)).MinParcelsForRecommendation = 2;
            (await db.Merchants.SingleAsync(m => m.Id == 2)).MinParcelsForRecommendation = 2;
            var customer2 = new Customer { MerchantId = 2, Name = "Other" };
            for (var i = 0; i < 3; i++)
            {
                db.Shipments.Add(new Shipment { CourierId = 3, ConsignmentId = $"A{i}", Status = ShipmentStatus.Delivered, Order = new Order { OrderNumber = $"S1-{i}", CustomerId = 1, DistrictId = 1, ShippingPhone = "01711000000" } });
                db.Shipments.Add(new Shipment { MerchantId = 2, CourierId = 1, ConsignmentId = $"B{i}", Status = ShipmentStatus.Delivered, Order = new Order { MerchantId = 2, OrderNumber = $"S2-{i}", Customer = customer2, DistrictId = 1, ShippingPhone = "01711000000" } });
            }
            await db.SaveChangesAsync();
        }
        await using var shop1 = f.Db();
        var advice = await new CourierRecommender(shop1).Recommend(1);
        Assert.Equal(3, advice.Best!.Courier.Id);
        Assert.Equal(EvidenceSource.ShopHistory, advice.Best.Source);
        Assert.Equal(EvidenceSource.NotEnough, advice.Ranked.Single(o => o.Courier.Id == 1).Source);
    }

    [Fact]
    public async Task PageIsForOperationsRoles()
    {
        using var f = new MarketingFactory();
        await f.Seed();
        using var clerk = f.Client("WarehouseClerk");
        Assert.Equal(HttpStatusCode.OK, (await clerk.GetAsync("/Couriers?districtId=1")).StatusCode);
        using var marketer = f.Client("Marketer");
        Assert.Equal(HttpStatusCode.Forbidden, (await marketer.GetAsync("/Couriers")).StatusCode);
    }
}
