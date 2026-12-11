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
        var result = UnconfirmedSignupPurgeRules.ValidateDays(input);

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
        var result = UnconfirmedSignupPurgeRules.ValidateDays(input);

        Assert.False(result.IsValid);
        Assert.Null(result.Days);
        Assert.Equal(error, result.Error);
    }

    // The minimum is the confirm link's life, read from the same constant that sets the link's life.
    [Fact]
    public void MinDays_IsTheLifeOfTheConfirmLink()
    {
        Assert.Equal(NotificationAbuseSettings.ConfirmationLifetimeDays, UnconfirmedSignupPurgeRules.MinDays);
        Assert.Equal(
            TimeSpan.FromDays(UnconfirmedSignupPurgeRules.MinDays),
            new NotificationAbuseSettings().ConfirmationLifetime);
    }

    [Theory]
    [InlineData(0, 7)]
    [InlineData(1, 7)]
    [InlineData(6, 7)]
    [InlineData(7, 7)]
    [InlineData(30, 30)]
    public void ClampDays_RaisesAValueBelowTheMinimum(int saved, int expected)
    {
        Assert.Equal(expected, UnconfirmedSignupPurgeRules.ClampDays(saved));
    }
}
