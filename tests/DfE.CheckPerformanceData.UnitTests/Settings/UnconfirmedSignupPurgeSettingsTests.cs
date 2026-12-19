using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;

namespace DfE.CheckPerformanceData.Application.UnitTests.Settings;

// Admins can turn the automatic deletion of unconfirmed sign-ups on or off, and choose how many
// days to wait. These tests pin the declared defaults and the validation of the number of days.
public class UnconfirmedSignupPurgeSettingsTests
{
    [Fact]
    public void Enabled_IsDeclaredAsBool_DefaultOn_AndEditedOnTheEmailSettingsPage()
    {
        var definition = SettingDefinitions.Find(SettingKeys.NotificationsUnconfirmedSignupPurgeEnabled);

        Assert.NotNull(definition);
        Assert.Equal("Notifications:UnconfirmedSignupPurgeEnabled", definition!.Key);
        Assert.Equal(SettingKind.Bool, definition.Kind);
        Assert.Equal("true", definition.DefaultValue);
        Assert.True(definition.ManagedElsewhere);
    }

    [Fact]
    public void Days_IsDeclaredAsInt_DefaultSeven_AndEditedOnTheEmailSettingsPage()
    {
        var definition = SettingDefinitions.Find(SettingKeys.NotificationsUnconfirmedSignupPurgeDays);

        Assert.NotNull(definition);
        Assert.Equal("Notifications:UnconfirmedSignupPurgeDays", definition!.Key);
        Assert.Equal(SettingKind.Int, definition.Kind);
        Assert.Equal("7", definition.DefaultValue);
        Assert.True(definition.ManagedElsewhere);
    }

    [Theory]
    [InlineData("7", 7)]
    [InlineData(" 30 ", 30)]
    [InlineData("365", 365)]
    public void ValidateDays_AcceptsWholeNumbersFromTheLinkLifeTo365(string input, int expected)
    {
        var result = UnconfirmedSignupPurgeRules.ValidateDays(input, Lifetime);

        Assert.True(result.IsValid);
        Assert.Equal(expected, result.Days);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData(null, "Enter the number of days to wait")]
    [InlineData("", "Enter the number of days to wait")]
    [InlineData("   ", "Enter the number of days to wait")]
    [InlineData("seven", "The number of days must be a whole number")]
    [InlineData("1.5", "The number of days must be a whole number")]
    [InlineData("0", "The number of days must be between 7 and 365")]
    [InlineData("-3", "The number of days must be between 7 and 365")]
    [InlineData("366", "The number of days must be between 7 and 365")]
    [InlineData("99999999999", "The number of days must be between 7 and 365")]
    [InlineData("1", "The number of days must be between 7 and 365")]
    [InlineData("6", "The number of days must be between 7 and 365")]
    public void ValidateDays_RefusesAnythingElse_WithAnErrorMessage(string? input, string error)
    {
        var result = UnconfirmedSignupPurgeRules.ValidateDays(input, Lifetime);

        Assert.False(result.IsValid);
        Assert.Null(result.Days);
        Assert.Equal(error, result.Error);
    }

    // The minimum is the confirm link's life as configured, in whole days rounded up.
    [Fact]
    public void MinDays_ForTheDefaultLink_IsItsLife()
    {
        Assert.Equal(NotificationAbuseSettings.ConfirmationLifetimeDays, UnconfirmedSignupPurgeRules.MinDays(Lifetime));
    }

    [Theory]
    [InlineData(14 * 24, 14)]
    [InlineData(7 * 24 + 1, 8)]
    [InlineData(3 * 24, 3)]
    [InlineData(1, 1)]
    [InlineData(0, 1)]
    public void MinDays_FollowsTheConfiguredLinkLife_RoundedUp(int hours, int expected)
    {
        Assert.Equal(expected, UnconfirmedSignupPurgeRules.MinDays(TimeSpan.FromHours(hours)));
    }

    [Fact]
    public void ValidateDays_WithALongerLinkLife_RefusesFewerDaysThanIt()
    {
        var result = UnconfirmedSignupPurgeRules.ValidateDays("7", TimeSpan.FromDays(14));

        Assert.False(result.IsValid);
        Assert.Equal("The number of days must be between 14 and 365", result.Error);
        Assert.True(UnconfirmedSignupPurgeRules.ValidateDays("14", TimeSpan.FromDays(14)).IsValid);
    }

    [Theory]
    [InlineData(0, 7)]
    [InlineData(1, 7)]
    [InlineData(6, 7)]
    [InlineData(7, 7)]
    [InlineData(30, 30)]
    public void ClampDays_RaisesAValueBelowTheMinimum(int saved, int expected)
    {
        Assert.Equal(expected, UnconfirmedSignupPurgeRules.ClampDays(saved, Lifetime));
    }

    [Fact]
    public void ClampDays_WithALongerLinkLife_RaisesToIt()
    {
        Assert.Equal(14, UnconfirmedSignupPurgeRules.ClampDays(7, TimeSpan.FromDays(14)));
    }

    private static TimeSpan Lifetime => new NotificationAbuseSettings().ConfirmationLifetime;
}
