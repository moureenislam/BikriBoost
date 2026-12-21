using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Tests.Unit;

/// <summary>Feature 11 · Exchanges create their replacement order automatically.</summary>
public class Feature11ExchangeTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public Feature11ExchangeTests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    private async Task<Order> DeliveredOrderAsync()
    {
        var order = await _s.NewOrderAsync(sku: "FROCK-KIDS", qty: 1, userId: TestDb.Moderator1);
        await _s.Lifecycle.ConfirmAsync(order.Id, TestDb.Owner1);
        await _s.Lifecycle.DispatchAsync(order.Id, (await _s.Db.Couriers.FirstAsync()).Id, "CN-EX-1", 70m, TestDb.Owner1);
        await _s.Lifecycle.MarkDeliveredAsync(order.Id, TestDb.Owner1, isOwner: true);
        return order;
    }

    [Fact]
    public async Task Closing_an_exchange_without_an_order_id_creates_a_pending_replacement_with_the_same_items()
    {
        var original = await DeliveredOrderAsync();
        var returnCase = await _s.Returns.OpenAsync(original.Id, ReturnType.Exchange, "wrong size", TestDb.Owner1);
        await _s.Returns.ReceiveAsync(returnCase.Id);
        await _s.Returns.InspectAsync(returnCase.Id, QcGrade.Pass, null, 0, TestDb.Owner1);

        var replacementId = await _s.Returns.CloseAsync(returnCase.Id, null, TestDb.Owner1);

        Assert.NotNull(replacementId);
        var replacement = await _s.Db.Orders.Include(o => o.Items).AsNoTracking().FirstAsync(o => o.Id == replacementId);
        Assert.Equal(OrderStatus.Pending, replacement.Status);
        Assert.Equal(original.ShippingPhone, replacement.ShippingPhone);
        var item = Assert.Single(replacement.Items);
        Assert.Equal(await _s.VariantId("FROCK-KIDS"), item.ProductVariantId);
        Assert.Equal(1, item.Quantity);
        Assert.Null(replacement.AttributedModeratorUserId); // no second commission on the same sale

        var closed = await _s.Db.ReturnCases.AsNoTracking().FirstAsync(r => r.Id == returnCase.Id);
        Assert.Equal(ReturnStatus.Closed, closed.Status);
        Assert.Equal(replacementId, closed.ExchangeOrderId);
    }

    [Fact]
    public async Task A_plain_return_does_not_create_a_replacement()
    {
        var original = await DeliveredOrderAsync();
        await _s.Lifecycle.MarkReturnedAsync(original.Id, TestDb.Owner1, isOwner: true, "refused");
        var returnCase = await _s.Returns.OpenAsync(original.Id, ReturnType.Return, "refused at door", TestDb.Owner1);
        await _s.Returns.ReceiveAsync(returnCase.Id);
        await _s.Returns.InspectAsync(returnCase.Id, QcGrade.Damaged, null, 80m, TestDb.Owner1);

        var replacementId = await _s.Returns.CloseAsync(returnCase.Id, null, TestDb.Owner1);

        Assert.Null(replacementId);
        Assert.Equal(1, await _s.Db.Orders.CountAsync());
    }
}
