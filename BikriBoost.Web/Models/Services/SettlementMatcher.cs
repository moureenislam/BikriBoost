using System.Globalization;
using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using CsvHelper;
using CsvHelper.Configuration;
using Microsoft.EntityFrameworkCore;

namespace BikriBoost.Web.Models.Services;

/// <summary>
/// Feature 9 · Automated Courier COD Settlement Reconciliation.
/// The owner uploads the courier's payment sheet (CSV). Each line is matched to a dispatched
/// parcel by consignment ID and checked:
///   unknown consignment · already settled · customer paid less or more than the COD amount ·
///   courier charged more than agreed (Tk 1 tolerance) · payout ≠ collected − charge.
/// A line that passes every check is "matched", and a matched Delivered order moves to Settled.
/// This is the ONLY way an order becomes Settled, so commission (14) and ROI (22) count only real money.
/// Each order settled here is credited to its moderator's commission (Feature 14) in the same transaction.
///
/// CSV columns: consignment_id, collected_amount, charge, paid_amount
/// </summary>
public class SettlementMatcher(AppDbContext db, OrderLifecycleService lifecycle, CommissionService commissions,
    ICurrentMerchant currentMerchant)
{
    public static readonly string[] RequiredColumns = ["consignment_id", "collected_amount", "charge", "paid_amount"];
    public const int MissingAfterDays = 7;
    public const decimal ChargeTolerance = 1m;

    public record SheetRow(string ConsignmentId, decimal Collected, decimal Charge, decimal Paid);

    public async Task<SettlementBatch> ImportAsync(int courierId, Stream csv, string fileName, string userId)
    {
        var merchantId = currentMerchant.MerchantId ?? throw new RuleViolationException("Sign in to a shop first.");
        if (!await db.Couriers.AnyAsync(c => c.Id == courierId)) throw new RuleViolationException("Choose the courier.");
        var rows = ReadSheet(csv);

        await using var tx = await db.Database.BeginTransactionAsync();
        var batch = new SettlementBatch
        {
            MerchantId = merchantId, CourierId = courierId, FileName = Path.GetFileName(fileName),
            UploadedByUserId = userId, Status = SettlementBatchStatus.Uploaded,
        };
        db.SettlementBatches.Add(batch);

        var settledNow = new List<Order>();
        foreach (var row in rows)
            await ReconcileLineAsync(batch, courierId, row, userId, settledNow);

        batch.TotalLines = batch.Lines.Count;
        batch.MatchedLines = batch.Lines.Count(l => l.IsMatched);
        batch.TotalPayout = batch.Lines.Sum(l => l.NetPayout);
        batch.Status = SettlementBatchStatus.Applied;

        await db.SaveChangesAsync();
        foreach (var order in settledNow)
            await commissions.CreditForSettledOrderAsync(order.Id); // Feature 14: commission only on real, settled money
        await tx.CommitAsync();
        return batch;
    }

    private async Task ReconcileLineAsync(SettlementBatch batch, int courierId, SheetRow row, string userId, List<Order> settledNow)
    {
        var line = new SettlementLine
        {
            MerchantId = batch.MerchantId, ConsignmentId = row.ConsignmentId,
            CollectedAmount = row.Collected, DeliveryFee = row.Charge, NetPayout = row.Paid,
        };
        batch.Lines.Add(line);

        void Flag(DiscrepancyType type, decimal expected, decimal actual, string note) =>
            batch.Discrepancies.Add(new Discrepancy
            {
                MerchantId = batch.MerchantId, SettlementLine = line, Shipment = line.Shipment,
                Type = type, ExpectedAmount = expected, ActualAmount = actual, Note = note,
            });

        var shipment = await db.Shipments.Include(s => s.Order)
            .FirstOrDefaultAsync(s => s.CourierId == courierId && s.ConsignmentId == row.ConsignmentId);
        var order = shipment?.Order;

        if (shipment is null || order is null || order.Status is OrderStatus.Pending or OrderStatus.Confirmed or OrderStatus.Cancelled)
        {
            Flag(DiscrepancyType.UnknownConsignment, 0, row.Paid, "No dispatched parcel with this consignment ID for this courier.");
            return;
        }
        line.Shipment = shipment;

        if (order.Status == OrderStatus.Settled)
        {
            Flag(DiscrepancyType.AlreadySettled, 0, row.Paid, $"Order {order.OrderNumber} was already settled.");
            return;
        }

        var expectedCollect = order.Status == OrderStatus.Returned ? 0m : shipment.CodAmount;
        var expectedCharge = shipment.DeliveryCharge;

        if (row.Collected < expectedCollect)
            Flag(DiscrepancyType.ShortCollected, expectedCollect, row.Collected, $"Customer should have paid Tk {expectedCollect:N2}.");
        else if (row.Collected > expectedCollect)
            Flag(DiscrepancyType.OverCollected, expectedCollect, row.Collected, $"Customer should have paid only Tk {expectedCollect:N2}.");
        else if (row.Charge > expectedCharge + ChargeTolerance)
            Flag(DiscrepancyType.FeeMismatch, expectedCharge, row.Charge, $"Agreed courier charge is Tk {expectedCharge:N2}.");
        else if (row.Paid != row.Collected - row.Charge)
            Flag(DiscrepancyType.ShortPayment, row.Collected - row.Charge, row.Paid,
                $"Collected minus charge is Tk {row.Collected - row.Charge:N2}.");
        else
        {
            line.IsMatched = true;
            if (order.Status == OrderStatus.Delivered)
            {
                lifecycle.MarkSettled(order, userId); // only matched money counts as revenue
                settledNow.Add(order);
            }
        }
    }

    /// <summary>Delivered parcels the courier has not paid for after <see cref="MissingAfterDays"/> days.</summary>
    public Task<List<Order>> MissingParcelsAsync()
    {
        var cutoff = DateTime.UtcNow.AddDays(-MissingAfterDays);
        return db.Orders.Include(o => o.Shipment!).ThenInclude(s => s.Courier)
            .Where(o => o.Status == OrderStatus.Delivered && o.DeliveredAt < cutoff)
            .OrderBy(o => o.DeliveredAt).ToListAsync();
    }

    /// <summary>A sheet pre-filled with what the courier should pay for each unsettled delivered parcel (for demos and checking).</summary>
    public async Task<string> ExpectedSheetCsvAsync(int courierId)
    {
        var shipments = await db.Shipments.Include(s => s.Order)
            .Where(s => s.CourierId == courierId && s.Order!.Status == OrderStatus.Delivered)
            .OrderBy(s => s.Id).ToListAsync();
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        writer.WriteLine(string.Join(",", RequiredColumns));
        foreach (var s in shipments)
            writer.WriteLine(string.Join(",", s.ConsignmentId,
                Num(s.CodAmount), Num(s.DeliveryCharge), Num(s.CodAmount - s.DeliveryCharge)));
        return writer.ToString();

        static string Num(decimal d) => d.ToString("0.00", CultureInfo.InvariantCulture);
    }

    /// <summary>Reads and validates the sheet. Throws a RuleViolation naming the first problem.</summary>
    public static List<SheetRow> ReadSheet(Stream csv)
    {
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            PrepareHeaderForMatch = a => a.Header.Trim().ToLowerInvariant(),
            MissingFieldFound = null,
            BadDataFound = null,
        };
        using var reader = new StreamReader(csv);
        using var parser = new CsvReader(reader, config);

        if (!parser.Read() || !parser.ReadHeader())
            throw new RuleViolationException("The file is empty.");
        var header = parser.HeaderRecord!.Select(h => h.Trim().ToLowerInvariant()).ToList();
        var missing = RequiredColumns.Except(header).ToList();
        if (missing.Count > 0)
            throw new RuleViolationException($"The CSV is missing column(s): {string.Join(", ", missing)}.");

        var rows = new List<SheetRow>();
        while (parser.Read())
        {
            var id = (parser.GetField("consignment_id") ?? "").Trim();
            var values = RequiredColumns.Skip(1).Select(c => (parser.GetField(c) ?? "").Trim()).ToArray();
            if (id == "" && values.All(v => v == "")) continue; // blank line
            if (id == "") throw new RuleViolationException($"Row {parser.Parser.Row}: consignment_id is empty.");

            var numbers = new decimal[3];
            for (var i = 0; i < 3; i++)
            {
                if (!decimal.TryParse(values[i], NumberStyles.Number, CultureInfo.InvariantCulture, out numbers[i]) || numbers[i] < 0)
                    throw new RuleViolationException($"Row for {id}: {RequiredColumns[i + 1]} must be a number of 0 or more.");
            }
            rows.Add(new SheetRow(id, numbers[0], numbers[1], numbers[2]));
        }
        if (rows.Count == 0) throw new RuleViolationException("The CSV has no payment lines.");
        return rows;
    }
}
