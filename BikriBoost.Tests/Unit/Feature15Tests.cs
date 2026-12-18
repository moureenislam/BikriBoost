using BikriBoost.Web.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Tests.Unit;

/// <summary>Feature 15 · Roles &amp; Audit Log.</summary>
public class Feature15Tests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly Services _s;
    public Feature15Tests() => _s = new Services(_t);
    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task The_first_entry_chains_from_an_empty_previous_hash()
    {
        await _s.Audit.LogAsync(TestDb.Owner1, AuditAction.Create, "Product", "1", new { name = "test" });
        var row = await _s.Db.AuditEvents.AsNoTracking().SingleAsync();
        Assert.Equal("", row.PreviousHash);
        Assert.NotEqual("", row.Hash);
    }

    [Fact]
    public async Task Each_entry_chains_to_the_hash_of_the_one_before_it()
    {
        await _s.Audit.LogAsync(TestDb.Owner1, AuditAction.Create, "Product", "1");
        await _s.Audit.LogAsync(TestDb.Owner1, AuditAction.Update, "Product", "1");
        await _s.Audit.LogAsync(TestDb.Moderator1, AuditAction.Delete, "Product", "1");

        var rows = await _s.Db.AuditEvents.AsNoTracking().OrderBy(e => e.Id).ToListAsync();
        Assert.Equal(rows[0].Hash, rows[1].PreviousHash);
        Assert.Equal(rows[1].Hash, rows[2].PreviousHash);
    }

    [Fact]
    public async Task VerifyChain_passes_on_an_untouched_log()
    {
        await _s.Audit.LogAsync(TestDb.Owner1, AuditAction.Create, "Product", "1");
        await _s.Audit.LogAsync(TestDb.Owner1, AuditAction.Update, "Product", "1");

        var (intact, brokenAt) = await _s.Audit.VerifyChainAsync();
        Assert.True(intact);
        Assert.Null(brokenAt);
    }

    [Fact]
    public async Task VerifyChain_detects_a_row_edited_after_the_fact()
    {
        await _s.Audit.LogAsync(TestDb.Owner1, AuditAction.Create, "Product", "1");
        await _s.Audit.LogAsync(TestDb.Owner1, AuditAction.Update, "Product", "1");

        // Simulate direct tampering with the row (something the audit log is meant to catch).
        var firstRow = await _s.Db.AuditEvents.OrderBy(e => e.Id).FirstAsync();
        firstRow.EntityId = "999"; // changed after the hash was computed
        await _s.Db.SaveChangesAsync();

        var (intact, brokenAt) = await _s.Audit.VerifyChainAsync();
        Assert.False(intact);
        Assert.Equal(firstRow.Id, brokenAt);
    }

    [Fact]
    public async Task Filtering_by_entity_type_and_date_narrows_the_list()
    {
        await _s.Audit.LogAsync(TestDb.Owner1, AuditAction.Create, "Product", "1");
        await _s.Audit.LogAsync(TestDb.Owner1, AuditAction.Create, "ReturnCase", "5");

        var productOnly = await _s.Audit.ListAsync(entityType: "Product");
        Assert.Single(productOnly);
        Assert.Equal("Product", productOnly[0].EntityType);

        var future = await _s.Audit.ListAsync(from: DateTime.UtcNow.AddDays(1));
        Assert.Empty(future);
    }
}
