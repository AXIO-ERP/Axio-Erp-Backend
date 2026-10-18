using System.Reflection;

using FluentAssertions;

using NetArchTest.Rules;

using Nexora.Domain.Common;

namespace Nexora.Architecture.Tests;

public class DependencyRuleTests
{
    private static readonly Assembly DomainAsm = typeof(Entity<>).Assembly;
    private static readonly Assembly ApplicationAsm = typeof(Nexora.Application.DependencyInjection).Assembly;
    private static readonly Assembly InfrastructureAsm = typeof(Nexora.Infrastructure.DependencyInjection).Assembly;

    [Fact]
    public void Domain_depends_on_nothing_else()
    {
        var result = Types.InAssembly(DomainAsm).ShouldNot().HaveDependencyOnAny(
            "Nexora.Application", "Nexora.Infrastructure", "Nexora.Api", "Nexora.Worker",
            "MediatR", "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "FluentValidation").GetResult();

        result.IsSuccessful.Should().BeTrue(Offenders(result));
    }

    [Fact]
    public void Application_depends_only_on_domain()
    {
        var result = Types.InAssembly(ApplicationAsm).ShouldNot().HaveDependencyOnAny(
            "Nexora.Infrastructure", "Nexora.Api", "Nexora.Worker",
            "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "RabbitMQ", "StackExchange.Redis", "MassTransit").GetResult();

        result.IsSuccessful.Should().BeTrue(Offenders(result));
    }

    [Fact]
    public void Infrastructure_does_not_depend_on_entry_points()
    {
        var result = Types.InAssembly(InfrastructureAsm).ShouldNot()
            .HaveDependencyOnAny("Nexora.Api", "Nexora.Worker").GetResult();

        result.IsSuccessful.Should().BeTrue(Offenders(result));
    }

    private static string Offenders(TestResult r) =>
        "Offending types: " + string.Join(", ", r.FailingTypeNames ?? []);
}