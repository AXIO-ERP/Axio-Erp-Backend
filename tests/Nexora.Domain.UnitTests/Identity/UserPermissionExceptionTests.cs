using FluentAssertions;

using Nexora.Domain.Common;
using Nexora.Domain.Identity;

namespace Nexora.Domain.UnitTests.Identity;

public class UserPermissionExceptionTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static UserPermissionException Create(PermissionEffect effect = PermissionEffect.Grant, string reason = "Temporary access",
        DateTime? expiresAtUtc = null) =>
        UserPermissionException.Create(Guid.NewGuid(), 1, effect, reason, expiresAtUtc, Guid.NewGuid(), Now);

    [Theory]
    [InlineData("Grant", PermissionEffect.Grant)]
    [InlineData("deny", PermissionEffect.Deny)]
    [InlineData("  GRANT  ", PermissionEffect.Grant)]
    public void Effect_names_are_parsed_case_insensitively(string text, PermissionEffect expected)
    {
        PermissionEffects.TryParse(text, out var effect).Should().BeTrue();
        effect.Should().Be(expected);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("Allow")]
    [InlineData("")]
    [InlineData(null)]
    public void Numeric_and_unknown_effect_values_are_rejected(string? text) =>
        PermissionEffects.TryParse(text, out _).Should().BeFalse();

    [Fact]
    public void A_reason_is_required()
    {
        var act = () => Create(reason: "   ");

        (act.Should().Throw<DomainException>()).Which.Code.Should().Be("PERMISSION_EXCEPTION_REASON_REQUIRED");
    }

    [Fact]
    public void A_reason_cannot_exceed_the_database_column()
    {
        var act = () => Create(reason: new string('x', UserPermissionException.ReasonMaxLength + 1));

        (act.Should().Throw<DomainException>()).Which.Code.Should().Be("PERMISSION_EXCEPTION_REASON_TOO_LONG");
    }

    [Fact]
    public void An_expiry_in_the_past_is_rejected()
    {
        var act = () => Create(expiresAtUtc: Now.AddSeconds(-1));

        (act.Should().Throw<DomainException>()).Which.Code.Should().Be("PERMISSION_EXCEPTION_EXPIRY_INVALID");
    }

    [Fact]
    public void A_new_exception_records_the_actor_and_creation_time_and_is_active()
    {
        var actor = Guid.NewGuid();
        var entity = UserPermissionException.Create(Guid.NewGuid(), 7, PermissionEffect.Deny, "  Audit finding  ", null, actor, Now);

        entity.CreatedByUserId.Should().Be(actor);
        entity.CreatedAtUtc.Should().Be(Now);
        entity.Reason.Should().Be("Audit finding");
        entity.ModifiedAtUtc.Should().BeNull();
        entity.IsActive(Now).Should().BeTrue();
    }

    [Fact]
    public void Updating_effect_reason_and_expiry_records_the_modifier()
    {
        var entity = Create();
        var modifier = Guid.NewGuid();
        var expires = Now.AddDays(1);

        entity.Update(PermissionEffect.Deny, "Changed", expires, modifier, Now.AddMinutes(5));

        entity.Effect.Should().Be(PermissionEffect.Deny);
        entity.Reason.Should().Be("Changed");
        entity.ExpiresAtUtc.Should().Be(expires);
        entity.ModifiedAtUtc.Should().Be(Now.AddMinutes(5));
        entity.ModifiedByUserId.Should().Be(modifier);
    }

    [Fact]
    public void An_undefined_effect_value_is_rejected_on_create_and_update()
    {
        var create = () => Create(effect: (PermissionEffect)9);
        var update = () => Create().Update((PermissionEffect)9, "Changed", null, Guid.NewGuid(), Now);

        (create.Should().Throw<DomainException>()).Which.Code.Should().Be("PERMISSION_EXCEPTION_EFFECT_INVALID");
        (update.Should().Throw<DomainException>()).Which.Code.Should().Be("PERMISSION_EXCEPTION_EFFECT_INVALID");
    }

    [Fact]
    public void An_expired_exception_is_no_longer_active()
    {
        var entity = Create(expiresAtUtc: Now.AddMinutes(1));

        entity.IsActive(Now).Should().BeTrue();
        entity.IsActive(Now.AddMinutes(2)).Should().BeFalse();
    }
}