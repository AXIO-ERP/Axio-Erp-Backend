using FluentAssertions;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Concurrency;
using Nexora.Application.Common.Models;
using Nexora.Application.Common.Security;
using Nexora.Application.Purchasing.Commands;
using Nexora.Application.Purchasing.Queries;
using Nexora.Domain.Purchasing;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Application.UnitTests.Purchasing;

public class PurchasingValidatorTests
{
    private static PurchaseRequestLineInput Ok => new(Guid.NewGuid(), 1, 1m);

    private static IEnumerable<string> Fields(FluentValidation.Results.ValidationResult r) => r.Errors.Select(e => e.PropertyName);

    [Fact]
    public void A_good_request_passes() =>
        new CreatePurchaseRequestCommandValidator().Validate(new CreatePurchaseRequestCommand([Ok, Ok], false)).IsValid.Should().BeTrue();

    [Fact]
    public void A_request_needs_at_least_one_line() =>
        Fields(new CreatePurchaseRequestCommandValidator().Validate(new CreatePurchaseRequestCommand([], false))).Should().Contain("Lines");

    [Fact]
    public void More_than_200_lines_is_refused() =>
        Fields(new CreatePurchaseRequestCommandValidator().Validate(new CreatePurchaseRequestCommand(Enumerable.Range(0, 201).Select(_ => Ok).ToList(), false)))
            .Should().Contain("Lines.Count");

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    public void A_line_quantity_must_be_positive(int qty, decimal cost)
    {
        var result = new CreatePurchaseRequestCommandValidator().Validate(new CreatePurchaseRequestCommand([new(Guid.NewGuid(), qty, cost)], false));

        Fields(result).Should().Equal("Lines[0].Quantity");
    }

    [Fact]
    public void A_negative_cost_is_a_400_on_that_line() =>
        Fields(new UpdatePurchaseRequestCommandValidator().Validate(new UpdatePurchaseRequestCommand(Guid.NewGuid(), [new(Guid.NewGuid(), 1, -0.01m)])))
            .Should().Equal("Lines[0].EstimatedUnitCost");

    [Fact]
    public void A_cost_with_five_decimals_is_a_400_not_a_422() =>
        Fields(new CreatePurchaseRequestCommandValidator().Validate(new CreatePurchaseRequestCommand([new(Guid.NewGuid(), 1, 1.00001m)], false)))
            .Should().Equal("Lines[0].EstimatedUnitCost");

    [Fact]
    public void A_line_without_a_product_is_a_400() =>
        Fields(new CreatePurchaseRequestCommandValidator().Validate(new CreatePurchaseRequestCommand([new(Guid.Empty, 1, 1m)], false)))
            .Should().Equal("Lines[0].ProductId");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_rejection_needs_a_reason(string reason) =>
        Fields(new RejectPurchaseRequestCommandValidator().Validate(new RejectPurchaseRequestCommand(Guid.NewGuid(), reason))).Should().Equal("Reason");

    [Fact]
    public void A_reason_is_limited_to_500_characters()
    {
        new RejectPurchaseRequestCommandValidator().Validate(new RejectPurchaseRequestCommand(Guid.NewGuid(), new string('r', 500))).IsValid.Should().BeTrue();
        new RejectPurchaseRequestCommandValidator().Validate(new RejectPurchaseRequestCommand(Guid.NewGuid(), new string('r', 501))).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Supplier_text_limits_match_the_schema()
    {
        var v = new CreateSupplierCommandValidator();
        v.Validate(new CreateSupplierCommand("", null, null)).IsValid.Should().BeFalse();
        v.Validate(new CreateSupplierCommand(new string('a', 201), null, null)).IsValid.Should().BeFalse();
        v.Validate(new CreateSupplierCommand("ok", new string('a', 257), null)).IsValid.Should().BeFalse();
        v.Validate(new CreateSupplierCommand("ok", null, new string('1', 51))).IsValid.Should().BeFalse();
        v.Validate(new CreateSupplierCommand("ok", "a@b.example", "123")).IsValid.Should().BeTrue();
    }

    [Fact]
    public void The_list_sort_is_a_whitelist()
    {
        new ListPurchaseRequestsQueryValidator().Validate(new ListPurchaseRequestsQuery(new PageQuery(Sort: "-number"), null, false)).IsValid.Should().BeTrue();
        new ListPurchaseRequestsQueryValidator().Validate(new ListPurchaseRequestsQuery(new PageQuery(Sort: "RequestedByUserId; drop table"), null, false)).IsValid.Should().BeFalse();
        new ListSuppliersQueryValidator().Validate(new ListSuppliersQuery(new PageQuery(Sort: "performanceScore"), null)).IsValid.Should().BeFalse();
    }
}

/// <summary>The rules that live in attributes: who may call, what is audited, and what must NOT be retried.</summary>
public class PurchasingContractTests
{
    private static string Permission<T>() => typeof(T).GetCustomAttributes(typeof(RequiresPermissionAttribute), false).Cast<RequiresPermissionAttribute>().Single().Permission;
    private static string? Audited<T>() => typeof(T).GetCustomAttributes(typeof(AuditableAttribute), false).Cast<AuditableAttribute>().SingleOrDefault()?.Action;

    [Fact]
    public void Only_the_approve_permission_decides_a_request()
    {
        Permission<ApprovePurchaseRequestCommand>().Should().Be(P.Purchasing.PrApprove);
        Permission<RejectPurchaseRequestCommand>().Should().Be(P.Purchasing.PrApprove);
    }

    [Fact]
    public void Creating_editing_submitting_and_deleting_need_the_create_permission()
    {
        Permission<CreatePurchaseRequestCommand>().Should().Be(P.Purchasing.PrCreate);
        Permission<UpdatePurchaseRequestCommand>().Should().Be(P.Purchasing.PrCreate);
        Permission<SubmitPurchaseRequestCommand>().Should().Be(P.Purchasing.PrCreate);
        Permission<DeletePurchaseRequestCommand>().Should().Be(P.Purchasing.PrCreate);
    }

    [Fact]
    public void Supplier_changes_need_manage_and_reading_needs_read()
    {
        Permission<CreateSupplierCommand>().Should().Be(P.Purchasing.SupplierManage);
        Permission<DeleteSupplierCommand>().Should().Be(P.Purchasing.SupplierManage);
        Permission<GetSupplierByIdQuery>().Should().Be(P.Purchasing.SupplierRead);
        Permission<ListPurchaseRequestsQuery>().Should().Be(P.Purchasing.PrRead);
    }

    [Fact]
    public void Every_state_change_is_audited_under_the_names_the_design_uses()
    {
        Audited<SubmitPurchaseRequestCommand>().Should().Be("PurchaseRequest.Submitted");
        Audited<ApprovePurchaseRequestCommand>().Should().Be("PurchaseRequest.Approved");
        Audited<RejectPurchaseRequestCommand>().Should().Be("PurchaseRequest.Rejected");
        Audited<CreatePurchaseRequestCommand>().Should().Be("PurchaseRequest.Created");
        Audited<CreateSupplierCommand>().Should().Be("Supplier.Created");
        Audited<DeleteSupplierCommand>().Should().Be("Supplier.Deleted");
    }

    [Fact]
    public void Approving_is_never_retried_because_the_409_is_the_right_answer_for_the_loser()
    {
        typeof(ApprovePurchaseRequestCommand).GetCustomAttributes(typeof(RetryOnConcurrencyAttribute), false).Should().BeEmpty();
        typeof(RejectPurchaseRequestCommand).GetCustomAttributes(typeof(RetryOnConcurrencyAttribute), false).Should().BeEmpty();
    }
}