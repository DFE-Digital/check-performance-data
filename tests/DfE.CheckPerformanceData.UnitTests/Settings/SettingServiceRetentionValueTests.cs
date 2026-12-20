using DfE.CheckPerformanceData.Application.Settings;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Settings;

// The worker deletes nothing when a retention setting is below its least value. The settings page
// refuses such a value, so an admin cannot stop a purge without knowing it.
public sealed class SettingServiceRetentionValueTests
{
    private readonly ISettingRepository _repository = Substitute.For<ISettingRepository>();
    private readonly SettingService _sut;

    public SettingServiceRetentionValueTests()
    {
        _sut = new SettingService(_repository);
        _repository.ExecuteInTransactionAsync(Arg.Any<Func<Task>>())
            .Returns(call => call.Arg<Func<Task>>()());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("29")]
    [InlineData("forever")]
    [InlineData("40.5")]
    public async Task Save_SendRecipientRetentionBelowTheLeast_IsRefused_AndNothingIsWritten(string value)
    {
        var ex = await Assert.ThrowsAsync<SettingValueException>(
            () => _sut.SaveAsync(SettingKeys.NotificationsSendRecipientRetentionDays, value));

        Assert.Equal("Enter a whole number of days, 30 or more", ex.Message);
        await _repository.DidNotReceiveWithAnyArgs().UpsertAsync(default!, default!);
    }

    [Theory]
    [InlineData("30")]
    [InlineData("400")]
    public async Task Save_SendRecipientRetentionAtOrAboveTheLeast_IsSaved(string value)
    {
        await _sut.SaveAsync(SettingKeys.NotificationsSendRecipientRetentionDays, value);

        await _repository.Received(1).UpsertAsync(SettingKeys.NotificationsSendRecipientRetentionDays, value);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("ninety")]
    public async Task Save_EmailLogRetentionBelowOneDay_IsRefused_AndNothingIsWritten(string value)
    {
        var ex = await Assert.ThrowsAsync<SettingValueException>(
            () => _sut.SaveAsync(SettingKeys.NotificationsEmailLogRetentionDays, value));

        Assert.Equal("Enter a whole number of days, 1 or more", ex.Message);
        await _repository.DidNotReceiveWithAnyArgs().UpsertAsync(default!, default!);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("90")]
    public async Task Save_EmailLogRetentionOfOneDayOrMore_IsSaved(string value)
    {
        await _sut.SaveAsync(SettingKeys.NotificationsEmailLogRetentionDays, value);

        await _repository.Received(1).UpsertAsync(SettingKeys.NotificationsEmailLogRetentionDays, value);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("365")]
    [InlineData("399")]
    [InlineData("two years")]
    public async Task Save_HistoryRetentionBelowTheLeast_IsRefused_AndNothingIsWritten(string value)
    {
        var ex = await Assert.ThrowsAsync<SettingValueException>(
            () => _sut.SaveAsync(SettingKeys.NotificationsHistoryRetentionDays, value));

        Assert.Equal("Enter a whole number of days, 400 or more", ex.Message);
        await _repository.DidNotReceiveWithAnyArgs().UpsertAsync(default!, default!);
    }

    [Theory]
    [InlineData("400")]
    [InlineData("730")]
    public async Task Save_HistoryRetentionAtOrAboveTheLeast_IsSaved(string value)
    {
        await _sut.SaveAsync(SettingKeys.NotificationsHistoryRetentionDays, value);

        await _repository.Received(1).UpsertAsync(SettingKeys.NotificationsHistoryRetentionDays, value);
    }

    [Theory]
    [InlineData(SettingKeys.NotificationsSendRecipientRetentionDays)]
    [InlineData(SettingKeys.NotificationsEmailLogRetentionDays)]
    [InlineData(SettingKeys.NotificationsHistoryRetentionDays)]
    public async Task Save_ABlankRetention_StillRestoresTheDefault(string key)
    {
        await _sut.SaveAsync(key, " ");

        await _repository.Received(1).DeleteAsync(key);
    }

    // A huge number makes AddDays or AddMonths throw on every purge or send, so there is a ceiling.
    [Theory]
    [InlineData("NotificationsSendRecipientRetentionDays", "3651", "Enter a whole number of days, no more than 3650")]
    [InlineData("NotificationsHistoryRetentionDays", "99999", "Enter a whole number of days, no more than 3650")]
    [InlineData("NotificationsEmailLogRetentionDays", "2147483647", "Enter a whole number of days, no more than 3650")]
    [InlineData("NotificationsLinkLifetimeMonths", "121", "Enter a whole number of months from 1 to 120")]
    [InlineData("NotificationsLinkLifetimeMonths", "9999", "Enter a whole number of months from 1 to 120")]
    [InlineData("NotificationsLinkLifetimeMonths", "0", "Enter a whole number of months from 1 to 120")]
    [InlineData("NotificationsLinkLifetimeMonths", "a year", "Enter a whole number of months from 1 to 120")]
    public async Task Save_AValueAboveItsCeiling_OrBelowTheLinkLifetimeLeast_IsRefused(
        string name, string value, string message)
    {
        var key = KeyNamed(name);

        var ex = await Assert.ThrowsAsync<SettingValueException>(() => _sut.SaveAsync(key, value));

        Assert.Equal(message, ex.Message);
        await _repository.DidNotReceiveWithAnyArgs().UpsertAsync(default!, default!);
    }

    [Theory]
    [InlineData("NotificationsSendRecipientRetentionDays", "3650")]
    [InlineData("NotificationsHistoryRetentionDays", "3650")]
    [InlineData("NotificationsEmailLogRetentionDays", "3650")]
    [InlineData("NotificationsLinkLifetimeMonths", "1")]
    [InlineData("NotificationsLinkLifetimeMonths", "120")]
    public async Task Save_AValueAtItsCeiling_IsSaved(string name, string value)
    {
        var key = KeyNamed(name);

        await _sut.SaveAsync(key, value);

        await _repository.Received(1).UpsertAsync(key, value);
    }

    private static string KeyNamed(string name) =>
        (string)typeof(SettingKeys).GetField(name)!.GetValue(null)!;
}
