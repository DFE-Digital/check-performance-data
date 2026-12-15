using DfE.CheckPerformanceData.Application.WindowManagement;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.WindowManagement;

public class DeletedWindowServiceTests
{
    private static readonly Guid WindowId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private readonly IDeletedWindowRepository _repository = Substitute.For<IDeletedWindowRepository>();

    private DeletedWindowService Build() => new(_repository);

    [Fact]
    public async Task List_returns_the_repository_rows()
    {
        var row = new DeletedWindowDto(WindowId, "KS4 June 2026", DateTime.UtcNow, "admin@example.com");
        _repository.ListAsync(Arg.Any<CancellationToken>()).Returns([row]);

        Assert.Equal(row, Assert.Single(await Build().ListAsync(CancellationToken.None)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IsDeleted_returns_the_repository_answer(bool deleted)
    {
        _repository.IsDeletedAsync(WindowId, Arg.Any<CancellationToken>()).Returns(deleted);

        Assert.Equal(deleted, await Build().IsDeletedAsync(WindowId, CancellationToken.None));
    }

    [Fact]
    public async Task Restore_returns_the_restored_title_or_null()
    {
        var unknown = Guid.NewGuid();
        _repository.RestoreAsync(WindowId, Arg.Any<CancellationToken>()).Returns("KS4 June 2026");
        _repository.RestoreAsync(unknown, Arg.Any<CancellationToken>()).Returns((string?)null);

        Assert.Equal("KS4 June 2026", await Build().RestoreAsync(WindowId, CancellationToken.None));
        Assert.Null(await Build().RestoreAsync(unknown, CancellationToken.None));
    }
}
