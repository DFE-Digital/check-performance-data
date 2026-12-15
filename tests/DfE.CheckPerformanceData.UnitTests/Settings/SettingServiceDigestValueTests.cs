using DfE.CheckPerformanceData.Application.Settings;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Settings;

// The digest hour and weekday have a fixed range. A value outside it is refused when it is saved,
// so the schedule never falls back to its default without anyone knowing.
public sealed class SettingServiceDigestValueTests
{
    private readonly ISettingRepository _repository = Substitute.For<ISettingRepository>();
    private readonly SettingService _sut;

    public SettingServiceDigestValueTests()
    {
        _sut = new SettingService(_repository);
        _repository.ExecuteInTransactionAsync(Arg.Any<Func<Task>>())
            .Returns(call => call.Arg<Func<Task>>()());
    }

    [Theory]
    [InlineData("24")]
    [InlineData("-1")]
    [InlineData("banana")]
    [InlineData("8.5")]
    public async Task Save_DigestHourOutsideTheRange_IsRefused_AndNothingIsWritten(string value)
    {
        var ex = await Assert.ThrowsAsync<SettingValueException>(
            () => _sut.SaveAsync(SettingKeys.NotificationsDigestHour, value));

        Assert.Equal("Enter a whole number from 0 to 23 for the hour", ex.Message);
        await _repository.DidNotReceiveWithAnyArgs().UpsertAsync(default!, default!);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("23")]
    [InlineData(" 8 ")]
    public async Task Save_DigestHourInTheRange_IsSaved(string value)
    {
        await _sut.SaveAsync(SettingKeys.NotificationsDigestHour, value);

        await _repository.Received(1).UpsertAsync(SettingKeys.NotificationsDigestHour, value.Trim());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("8")]
    [InlineData("Monday")]
    public async Task Save_DigestWeekdayOutsideTheRange_IsRefused(string value)
    {
        var ex = await Assert.ThrowsAsync<SettingValueException>(
            () => _sut.SaveAsync(SettingKeys.NotificationsDigestWeekday, value));

        Assert.Equal("Enter a whole number from 1 (Monday) to 7 (Sunday) for the day", ex.Message);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("7")]
    public async Task Save_DigestWeekdayInTheRange_IsSaved(string value)
    {
        await _sut.SaveAsync(SettingKeys.NotificationsDigestWeekday, value);

        await _repository.Received(1).UpsertAsync(SettingKeys.NotificationsDigestWeekday, value);
    }

    [Theory]
    [InlineData(SettingKeys.NotificationsDigestHour)]
    [InlineData(SettingKeys.NotificationsDigestWeekday)]
    public async Task Save_ABlankValue_StillRestoresTheDefault(string key)
    {
        await _sut.SaveAsync(key, " ");

        await _repository.Received(1).DeleteAsync(key);
    }

    [Fact]
    public async Task SaveMany_WithOneBadDigestValue_WritesNothing()
    {
        await Assert.ThrowsAsync<SettingValueException>(() => _sut.SaveManyAsync(new Dictionary<string, string?>
        {
            [SettingKeys.NotificationsDigestWeekday] = "3",
            [SettingKeys.NotificationsDigestHour] = "25"
        }));

        await _repository.DidNotReceiveWithAnyArgs().UpsertAsync(default!, default!);
    }

    [Fact]
    public void ABadValue_IsNotMistakenForAnUnknownKey()
    {
        // The settings page turns InvalidOperationException into "is not a known setting".
        Assert.False(typeof(InvalidOperationException).IsAssignableFrom(typeof(SettingValueException)));
    }
}
