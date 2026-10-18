using FluentAssertions;

using Nexora.Domain.Common;

namespace Nexora.Domain.UnitTests;

public class SequentialGuidTests
{
    [Fact]
    public void New_returns_unique_non_empty_values()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => SequentialGuid.New()).ToList();
        ids.Should().OnlyHaveUniqueItems().And.NotContain(Guid.Empty);
    }
}