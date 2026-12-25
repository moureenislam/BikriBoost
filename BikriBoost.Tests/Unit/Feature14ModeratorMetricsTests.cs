namespace BikriBoost.Tests.Unit;

/// <summary>Feature 14 (second half) · Moderator Metrics.</summary>
public class Feature14ModeratorMetricsTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public Feature14ModeratorMetricsTests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    private static readonly DateTime Today = new(2026, 3, 10, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Handling_a_message_increments_the_days_count()
    {
        await _s.Metrics.RecordMessageHandledAsync(TestDb.Moderator1, Today);
        await _s.Metrics.RecordMessageHandledAsync(TestDb.Moderator1, Today.AddHours(1));

        var rows = await _s.Metrics.ListAsync(DateOnly.FromDateTime(Today), DateOnly.FromDateTime(Today));
        Assert.Single(rows);
        Assert.Equal(2, rows[0].MessagesHandled);
    }

    [Fact]
    public async Task Response_time_is_averaged_across_the_days_messages()
    {
        await _s.Metrics.RecordMessageHandledAsync(TestDb.Moderator1, Today);
        await _s.Metrics.RecordResponseAsync(TestDb.Moderator1, Today, TimeSpan.FromSeconds(60));
        await _s.Metrics.RecordMessageHandledAsync(TestDb.Moderator1, Today);
        await _s.Metrics.RecordResponseAsync(TestDb.Moderator1, Today, TimeSpan.FromSeconds(120));

        var rows = await _s.Metrics.ListAsync(DateOnly.FromDateTime(Today), DateOnly.FromDateTime(Today));
        Assert.Equal(90, rows[0].AvgResponseSeconds); // (60 + 120) / 2
    }

    [Fact]
    public async Task Confirming_an_order_increments_the_days_count()
    {
        await _s.Metrics.RecordOrderConfirmedAsync(TestDb.Moderator1, Today);
        await _s.Metrics.RecordOrderConfirmedAsync(TestDb.Moderator1, Today);
        await _s.Metrics.RecordOrderConfirmedAsync(TestDb.Moderator1, Today);

        var rows = await _s.Metrics.ListAsync(DateOnly.FromDateTime(Today), DateOnly.FromDateTime(Today));
        Assert.Equal(3, rows[0].OrdersConfirmed);
    }

    [Fact]
    public async Task Each_moderator_and_day_gets_its_own_row()
    {
        await _s.Metrics.RecordMessageHandledAsync(TestDb.Moderator1, Today);
        await _s.Metrics.RecordMessageHandledAsync(TestDb.Owner1, Today);
        await _s.Metrics.RecordMessageHandledAsync(TestDb.Moderator1, Today.AddDays(1));

        var rows = await _s.Metrics.ListAsync(DateOnly.FromDateTime(Today), DateOnly.FromDateTime(Today.AddDays(1)));
        Assert.Equal(3, rows.Count);
    }
}
