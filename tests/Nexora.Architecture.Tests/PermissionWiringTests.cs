using System.Reflection;

using FluentAssertions;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

using Nexora.Api.Auth;
using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Domain.Identity;

namespace Nexora.Architecture.Tests;

/// <summary>
/// Guards the permission wiring (design 13.3 + 31): a typo in a permission code must fail a test, not silently lock
/// everybody out (or worse, silently let everybody in).
/// </summary>
public class PermissionWiringTests
{
    private static readonly Assembly ApiAsm = typeof(HasPermissionAttribute).Assembly;
    private static readonly Assembly ApplicationAsm = typeof(Nexora.Application.DependencyInjection).Assembly;

    private static IEnumerable<Type> Controllers =>
        ApiAsm.GetTypes().Where(t => t is { IsAbstract: false, IsClass: true } && typeof(ControllerBase).IsAssignableFrom(t));

    private static IEnumerable<MethodInfo> Actions(Type controller) =>
        controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                  .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any());

    [Fact]
    public void Every_HasPermission_code_exists_in_the_catalog()
    {
        var used = Controllers
            .SelectMany(c => c.GetCustomAttributes<HasPermissionAttribute>().Concat(Actions(c).SelectMany(a => a.GetCustomAttributes<HasPermissionAttribute>())))
            .Select(a => a.Permission)
            .Distinct()
            .ToList();

        used.Should().NotBeEmpty();
        used.Should().BeSubsetOf(Permissions.All, "an unknown code would create a policy nobody can ever satisfy");
    }

    [Fact]
    public void Every_RequiresPermission_code_exists_in_the_catalog()
    {
        var used = ApplicationAsm.GetTypes()
            .Select(t => t.GetCustomAttribute<RequiresPermissionAttribute>())
            .Where(a => a is not null)
            .Select(a => a!.Permission)
            .Distinct()
            .ToList();

        used.Should().NotBeEmpty();
        used.Should().BeSubsetOf(Permissions.All);
    }

    [Fact]
    public void Every_controller_action_states_its_authorization_intent()
    {
        // The FallbackPolicy already blocks anonymous callers by default, but we want intent written down:
        // [AllowAnonymous], [Authorize] (any signed-in user) or [HasPermission("...")]. No silent defaults.
        var silent = Controllers
            .SelectMany(c => Actions(c).Select(a => (Controller: c, Action: a)))
            .Where(x => !HasIntent(x.Controller, x.Action))
            .Select(x => $"{x.Controller.Name}.{x.Action.Name}")
            .ToList();

        silent.Should().BeEmpty("every endpoint must say who may call it");
    }

    [Fact]
    public void Every_state_changing_use_case_that_needs_a_permission_is_audited_or_exempt_with_a_reason()
    {
        // design 24: administrative changes leave an audit trail. A command guarded by a permission that is neither
        // [Auditable] nor [NotAudited("why")] is a gap. (Week 3: the exemption is the written escape hatch.)
        var gaps = ApplicationAsm.GetTypes()
            .Where(t => t.GetCustomAttribute<RequiresPermissionAttribute>() is not null)
            .Where(IsCommand)
            .Where(t => t.GetCustomAttribute<AuditableAttribute>() is null && t.GetCustomAttribute<NotAuditedAttribute>() is null)
            .Select(t => t.Name)
            .ToList();

        gaps.Should().BeEmpty("say [Auditable(\"...\")] or, with a written reason, [NotAudited(\"...\")]");
    }

    [Fact]
    public void Every_audit_exemption_gives_a_real_reason()
    {
        var thin = ApplicationAsm.GetTypes()
            .Select(t => (Type: t, Attribute: t.GetCustomAttribute<NotAuditedAttribute>()))
            .Where(x => x.Attribute is not null && (string.IsNullOrWhiteSpace(x.Attribute.Reason) || x.Attribute.Reason.Trim().Length < 40))
            .Select(x => x.Type.Name)
            .ToList();

        thin.Should().BeEmpty("an exemption is a decision: write down why (at least a full sentence)");
    }

    [Fact]
    public void The_list_of_audit_exemptions_is_a_conscious_decision()
    {
        // Adding a name here is the review step. If this test fails, someone exempted a use case from the audit trail:
        // either the exemption is justified (add it, and explain in the pull request) or [Auditable] was forgotten.
        var exempt = ApplicationAsm.GetTypes()
            .Where(t => t.GetCustomAttribute<NotAuditedAttribute>() is not null)
            .Select(t => t.Name)
            .OrderBy(n => n)
            .ToList();

        exempt.Should().Equal("CreateCategoryCommand", "DeleteCategoryCommand", "UpdateCategoryCommand");
    }

    [Fact]
    public void No_use_case_is_both_Auditable_and_NotAudited()
    {
        var both = ApplicationAsm.GetTypes()
            .Where(t => t.GetCustomAttribute<AuditableAttribute>() is not null && t.GetCustomAttribute<NotAuditedAttribute>() is not null)
            .Select(t => t.Name)
            .ToList();

        both.Should().BeEmpty();
    }

    private static bool HasIntent(Type controller, MethodInfo action) =>
        action.GetCustomAttributes<AllowAnonymousAttribute>().Any()
        || action.GetCustomAttributes<AuthorizeAttribute>().Any()          // HasPermissionAttribute derives from AuthorizeAttribute
        || controller.GetCustomAttributes<AuthorizeAttribute>().Any();

    private static bool IsCommand(Type t) =>
        t.GetInterfaces().Any(i => i == typeof(ICommand) || (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICommand<>)));
}