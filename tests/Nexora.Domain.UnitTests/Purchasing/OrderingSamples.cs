using FluentAssertions;
using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;

namespace Nexora.Domain.UnitTests.Purchasing;

/// <summary>Builders shared by the three Week 5 test files: an approved request, an active supplier, an order that already received something.</summary>
internal static class OrderingSamples
{
    public static readonly DateTime Now = new(2026, 11, 9, 10, 0, 0, DateTimeKind.Utc);
    public static readonly Guid Requester = Guid.NewGuid();
    public static readonly Guid Manager = Guid.NewGuid();
    public static readonly Guid Clerk = Guid.NewGuid();
    public static readonly Guid Warehouse = Guid.NewGuid();

    public static PurchaseRequestLineInput RequestLine(int qty = 10, decimal estimate = 2.5m) => new(Guid.NewGuid(), qty, estimate);

    public static PurchaseRequest Request(PurchaseRequestStatus status = PurchaseRequestStatus.Approved, params PurchaseRequestLineInput[] lines)
    {
        var pr = PurchaseRequest.CreateDraft("PR-000001", Requester, Now, lines.Length == 0 ? [RequestLine()] : lines);
        if (status != PurchaseRequestStatus.Draft) pr.Submit(Now);
        if (status == PurchaseRequestStatus.Approved) pr.Approve(Manager, Now);
        if (status == PurchaseRequestStatus.Rejected) pr.Reject(Manager, "too expensive", Now);
        pr.ClearDomainEvents();
        return pr;
    }

    public static Supplier ActiveSupplier() => Supplier.Create("Acme Trading", "sales@acme.test", null, Now, Manager);

    public static PurchaseOrder Order(params PurchaseRequestLineInput[] lines)
    {
        var order = PurchaseOrder.Issue("PO-000001", Request(PurchaseRequestStatus.Approved, lines), ActiveSupplier(), Clerk, Now, null, null);
        order.ClearDomainEvents();
        return order;
    }

    /// <summary>An order of the given quantities (price 10.00 each) that has already received the given quantities in one receipt.</summary>
    public static PurchaseOrder OrderReceived(int[] ordered, int[] received)
    {
        var order = Order(ordered.Select(q => RequestLine(q, 10m)).ToArray());
        var inputs = received.Select((q, i) => new GoodsReceiptLineInput(order.Lines[i].Id, q)).Where(i => i.Quantity > 0).ToList();
        order.Receive("GR-000001", Warehouse, Clerk, Now, inputs);
        order.ClearDomainEvents();
        return order;
    }

    public static string CodeOf(Action act) => act.Should().Throw<DomainException>().Which.Code;
}
