using FluentAssertions;

using FluentValidation.TestHelper;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Inventory.Commands;
using Nexora.Domain.Inventory;

using NSubstitute;

namespace Nexora.Application.UnitTests.Inventory;

public class CreateWarehouseCommandHandlerTests
{
    private readonly IWarehouseRepository _repo = Substitute.For<IWarehouseRepository>();
    private readonly IInventoryUnitOfWork _uow = Substitute.For<IInventoryUnitOfWork>();
    private CreateWarehouseCommandHandler Sut => new(_repo, _uow);

    [Fact]
    public async Task Duplicate_code_throws_conflict_and_does_not_save()
    {
        _repo.CodeExistsAsync(Arg.Any<WarehouseCode>(), Arg.Any<CancellationToken>()).Returns(true);

        var act = () => Sut.Handle(new CreateWarehouseCommand("wh-01", "Main", null), CancellationToken.None);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Code.Should().Be("WAREHOUSE_CODE_EXISTS");
        _repo.DidNotReceive().Add(Arg.Any<Warehouse>());
        await _uow.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Valid_command_adds_once_and_commits_once()
    {
        _repo.CodeExistsAsync(Arg.Any<WarehouseCode>(), Arg.Any<CancellationToken>()).Returns(false);

        var dto = await Sut.Handle(new CreateWarehouseCommand("wh-01", "Main", "Block 4"), CancellationToken.None);

        dto.Code.Should().Be("WH-01");
        _repo.Received(1).Add(Arg.Is<Warehouse>(w => w.Name == "Main"));
        await _uow.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }
}

public class CreateWarehouseCommandValidatorTests
{
    private readonly CreateWarehouseCommandValidator _validator = new();

    [Fact]
    public void Empty_fields_fail_validation()
    {
        var result = _validator.TestValidate(new CreateWarehouseCommand("", "", null));
        result.ShouldHaveValidationErrorFor(x => x.Code);
        result.ShouldHaveValidationErrorFor(x => x.Name);
    }

    [Fact]
    public void Valid_command_passes() =>
        _validator.TestValidate(new CreateWarehouseCommand("WH-01", "Main", null)).ShouldNotHaveAnyValidationErrors();
}