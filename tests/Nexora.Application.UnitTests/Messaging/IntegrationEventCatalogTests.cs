using FluentAssertions;

using Nexora.Application.Common.Messaging.Integration;
using Nexora.Domain.Common;
using Nexora.Domain.Inventory.Events;
using Nexora.Domain.Purchasing.Events;

namespace Nexora.Application.UnitTests.Messaging;

public class IntegrationEventCatalogTests
{
    private sealed record LocalOnly : DomainEvent;
    private sealed record Another : DomainEvent;

    private static readonly IntegrationEventCatalog Catalog = new(IntegrationEventDefinitions.All());

    [Fact]
    public void A_listed_domain_event_becomes_a_draft_with_the_same_id_and_time()
    {
        var domainEvent = new ProductCreated(Guid.NewGuid(), "SKU-1", "Widget");

        var draft = Catalog.TryCreateDraft(domainEvent);

        draft.Should().NotBeNull();
        draft!.RoutingKey.Should().Be("inventory.product.created");
        draft.EventId.Should().Be(domainEvent.EventId, "one fact keeps one id from creation to consumer");
        draft.OccurredAtUtc.Should().Be(domainEvent.OccurredAtUtc);
    }

    [Fact]
    public void An_unlisted_domain_event_stays_in_process()
    {
        Catalog.TryCreateDraft(new LocalOnly()).Should().BeNull();
    }

    [Fact]
    public void Week_1_and_3_events_that_are_not_published_stay_in_process()
    {
        Catalog.TryCreateDraft(new StockTransferCompleted(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [])).Should().BeNull();
    }

    // ── payload contracts: the JSON a consumer will receive ──

    [Fact]
    public void Product_created_payload_is_camelCase_json()
    {
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");

        Catalog.TryCreateDraft(new ProductCreated(id, "SKU-1", "Widget"))!.PayloadJson
            .Should().Be("""{"productId":"11111111-1111-1111-1111-111111111111","sku":"SKU-1","name":"Widget"}""");
    }

    [Fact]
    public void Stock_changed_payload_carries_the_new_balance()
    {
        var p = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var w = Guid.Parse("22222222-2222-2222-2222-222222222222");

        var draft = Catalog.TryCreateDraft(new StockLevelChanged(p, w, 40, 5))!;

        draft.RoutingKey.Should().Be("inventory.stock.changed");
        draft.PayloadJson.Should().Be("""{"productId":"11111111-1111-1111-1111-111111111111","warehouseId":"22222222-2222-2222-2222-222222222222","quantityOnHand":40,"quantityReserved":5}""");
    }

    [Fact]
    public void Purchase_request_events_have_stable_payloads()
    {
        var pr = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var requester = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        var manager = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        var at = new DateTime(2026, 11, 4, 12, 30, 0, DateTimeKind.Utc);

        var submitted = Catalog.TryCreateDraft(new PurchaseRequestSubmitted(pr, "PR-000007", requester, 2, 65.5m))!;
        var approved = Catalog.TryCreateDraft(new PurchaseRequestApproved(pr, "PR-000007", requester, manager, at))!;
        var rejected = Catalog.TryCreateDraft(new PurchaseRequestRejected(pr, "PR-000007", requester, manager, "Too expensive", at))!;

        submitted.RoutingKey.Should().Be("purchasing.pr.submitted");
        submitted.PayloadJson.Should().Be("""{"purchaseRequestId":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa","requestNumber":"PR-000007","requestedByUserId":"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb","lineCount":2,"estimatedTotal":65.5}""");
        approved.RoutingKey.Should().Be("purchasing.pr.approved");
        approved.PayloadJson.Should().Be("""{"purchaseRequestId":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa","requestNumber":"PR-000007","requestedByUserId":"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb","approvedByUserId":"cccccccc-cccc-cccc-cccc-cccccccccccc","approvedAtUtc":"2026-11-04T12:30:00Z"}""");
        rejected.RoutingKey.Should().Be("purchasing.pr.rejected");
        rejected.PayloadJson.Should().Contain("\"reason\":\"Too expensive\"").And.Contain("\"rejectedByUserId\":\"cccccccc-cccc-cccc-cccc-cccccccccccc\"");
    }

    [Fact]
    public void The_shipped_definitions_are_unique_and_well_formed()
    {
        Catalog.RoutingKeys.Should().BeEquivalentTo(new[]
        {
            "inventory.product.created", "inventory.stock.changed",
            "purchasing.pr.submitted", "purchasing.pr.approved", "purchasing.pr.rejected",
            "purchasing.po.created", "purchasing.gr.received", "purchasing.invoice.recorded"      // Week 5
        }, "the catalog is the list of events that leave the process");
        Catalog.IsKnown("purchasing.pr.approved").Should().BeTrue();
        Catalog.IsKnown("purchasing.pr.typo").Should().BeFalse();
    }

    // ── guard rails on the definitions themselves ──

    [Theory]
    [InlineData("Purchasing.Pr.Approved")]
    [InlineData("purchasing")]
    [InlineData("purchasing.pr.approved.extra")]
    [InlineData("purchasing..approved")]
    [InlineData("purchasing.pr.*")]
    [InlineData("")]
    public void A_routing_key_must_look_like_module_aggregate_fact(string key)
    {
        var act = () => new IntegrationEventCatalog([IntegrationEventDefinition.Of<LocalOnly, object>(key, _ => new { })]);

        act.Should().Throw<ArgumentException>().WithMessage("*module.aggregate.fact*");
    }

    [Fact]
    public void The_same_routing_key_cannot_be_defined_twice()
    {
        var act = () => new IntegrationEventCatalog(
        [
            IntegrationEventDefinition.Of<LocalOnly, object>("system.one", _ => new { }),
            IntegrationEventDefinition.Of<Another, object>("system.one", _ => new { })
        ]);

        act.Should().Throw<ArgumentException>().WithMessage("*defined twice*");
    }

    [Fact]
    public void The_same_domain_event_cannot_be_mapped_twice()
    {
        var act = () => new IntegrationEventCatalog(
        [
            IntegrationEventDefinition.Of<LocalOnly, object>("system.one", _ => new { }),
            IntegrationEventDefinition.Of<LocalOnly, object>("system.two", _ => new { })
        ]);

        act.Should().Throw<ArgumentException>().WithMessage("*mapped twice*");
    }
}