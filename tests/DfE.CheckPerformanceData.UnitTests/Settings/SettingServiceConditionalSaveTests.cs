using DfE.CheckPerformanceData.Application.Settings;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Settings;

// A save that applies only when the stored values are still the ones the form loaded with. The
// check and the write run in one transaction under the settings write lock.
public sealed class SettingServiceConditionalSaveTests
{
    private const string Enabled = SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled;
    private const string Days = SettingKeys.NotificationsUnconfirmedSignupPurgeDays;

    private readonly ISettingRepository _repository = Substitute.For<ISettingRepository>();
    private readonly SettingService _sut;

    public SettingServiceConditionalSaveTests()
    {
        _sut = new SettingService(_repository);
        _repository.ExecuteInTransactionAsync(Arg.Any<Func<Task>>())
            .Returns(call => call.Arg<Func<Task>>()());
    }

    private static Dictionary<string, string?> Values(string enabled, string days) =>
        new() { [Enabled] = enabled, [Days] = days };

    [Fact]
    public async Task WhenTheStoredValuesAreUnchanged_WritesAllOfThem_UnderTheLock_AndReturnsTrue()
    {
        _repository.GetValueAsync(Enabled).Returns("true");
        _repository.GetValueAsync(Days).Returns("14");

        var saved = await _sut.SaveManyIfUnchangedAsync(Values("True", "14"), Values("false", "30"));

        Assert.True(saved);
        await _repository.Received(1).LockWritesAsync();
        await _repository.Received(1).UpsertAsync(Days, "30");
        await _repository.Received(1).UpsertAsync(Enabled, "false");
    }

    [Fact]
    public async Task WhenAStoredValueChanged_WritesNothing_AndReturnsFalse()
    {
        _repository.GetValueAsync(Enabled).Returns("true");
        _repository.GetValueAsync(Days).Returns("21");

        var saved = await _sut.SaveManyIfUnchangedAsync(Values("True", "14"), Values("false", "30"));

        Assert.False(saved);
        await _repository.DidNotReceiveWithAnyArgs().UpsertAsync(default!, default!);
        await _repository.DidNotReceiveWithAnyArgs().DeleteAsync(default!);
    }

    [Fact]
    public async Task ANeverStoredValue_IsComparedAsItsDefault()
    {
        _repository.GetValueAsync(Arg.Any<string>()).Returns((string?)null);
        var defaults = SettingDefinitions.All.ToDictionary(d => d.Key, d => d.DefaultValue);

        var saved = await _sut.SaveManyIfUnchangedAsync(
            Values(defaults[Enabled], defaults[Days]), Values("true", "30"));

        Assert.True(saved);
    }

    [Fact]
    public async Task AnUnknownKey_IsRejectedBeforeAnythingHappens()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _sut.SaveManyIfUnchangedAsync(
            new Dictionary<string, string?> { ["nope"] = "x" }, new Dictionary<string, string?> { ["nope"] = "y" }));

        await _repository.DidNotReceiveWithAnyArgs().ExecuteInTransactionAsync(default!);
    }
}
