using FluentAssertions;
using Nexora.Domain.Common;
using Nexora.Domain.Purchasing;

namespace Nexora.Domain.UnitTests.Purchasing;

public class SupplierTests
{
    private static readonly DateTime Now = new(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_new_supplier_is_active_and_its_text_is_tidied()
    {
        var supplier = Supplier.Create("  Delta Parts Ltd  ", "  Orders@Delta.Example ", " +20 100 000 0000 ", Now, Guid.NewGuid());

        supplier.Name.Should().Be("Delta Parts Ltd");
        supplier.Email.Should().Be("orders@delta.example");
        supplier.Phone.Should().Be("+20 100 000 0000");
        supplier.IsActive.Should().BeTrue();
        supplier.IsDeleted.Should().BeFalse();
        supplier.PerformanceScore.Should().BeNull("only the Week 10 AI job writes it");
        supplier.Id.Should().NotBeEmpty();
    }

    [Fact]
    public void E_mail_and_phone_are_optional()
    {
        var supplier = Supplier.Create("Delta", null, "  ", Now, null);

        supplier.Email.Should().BeNull();
        supplier.Phone.Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_supplier_needs_a_name(string? name)
    {
        var act = () => Supplier.Create(name!, null, null, Now, null);

        act.Should().Throw<DomainException>().Which.Code.Should().Be("SUPPLIER_NAME_REQUIRED");
    }

    [Fact]
    public void A_name_is_limited_to_200_characters()
    {
        Supplier.Create(new string('a', 200), null, null, Now, null).Name.Should().HaveLength(200);

        var act = () => Supplier.Create(new string('a', 201), null, null, Now, null);

        act.Should().Throw<DomainException>().Which.Code.Should().Be("SUPPLIER_NAME_TOO_LONG");
    }

    [Theory]
    [InlineData("no-at-sign")]
    [InlineData("@nothing-before.example")]
    [InlineData("nothing-after@")]
    [InlineData("two@@signs.example")]
    [InlineData("has space@x.example")]
    public void A_malformed_e_mail_is_rejected(string email)
    {
        var act = () => Supplier.Create("Delta", email, null, Now, null);

        act.Should().Throw<DomainException>().Which.Code.Should().Be("SUPPLIER_EMAIL_INVALID");
    }

    [Fact]
    public void A_phone_number_is_limited_to_50_characters()
    {
        var act = () => Supplier.Create("Delta", null, new string('1', 51), Now, null);

        act.Should().Throw<DomainException>().Which.Code.Should().Be("SUPPLIER_PHONE_TOO_LONG");
    }

    [Fact]
    public void Update_replaces_the_contact_details_and_validates_them_again()
    {
        var supplier = Supplier.Create("Delta", "a@x.example", null, Now, null);

        supplier.Update("Delta Parts", null, "123");
        supplier.Name.Should().Be("Delta Parts");
        supplier.Email.Should().BeNull();
        supplier.Phone.Should().Be("123");

        var act = () => supplier.Update("", null, null);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("SUPPLIER_NAME_REQUIRED");
    }

    [Fact]
    public void A_supplier_can_be_deactivated_and_activated_again()
    {
        var supplier = Supplier.Create("Delta", null, null, Now, null);

        supplier.Deactivate();
        supplier.IsActive.Should().BeFalse();

        supplier.Activate();
        supplier.IsActive.Should().BeTrue();
    }

    [Fact]
    public void Deleting_hides_the_supplier_and_it_can_no_longer_change()
    {
        var supplier = Supplier.Create("Delta", null, null, Now, null);

        supplier.Delete();
        supplier.Delete();                                           // twice is fine: same end state

        supplier.IsDeleted.Should().BeTrue();
        supplier.IsActive.Should().BeFalse();
        new Action(() => supplier.Update("New", null, null)).Should().Throw<DomainException>().Which.Code.Should().Be("SUPPLIER_DELETED");
        new Action(supplier.Activate).Should().Throw<DomainException>().Which.Code.Should().Be("SUPPLIER_DELETED");
    }
}
