using DfE.CheckPerformanceData.Application.Settings;

namespace DfE.CheckPerformanceData.UnitTests.Settings;

public sealed class SettingDefinitionsTests
{
    [Theory]
    [InlineData("Dlq:FullPayloadEnabled", "false")]
    [InlineData("Dlq:AlertThreshold", "10")]
    [InlineData("Dlq:AlertRecipients", "")]
    [InlineData("Dlq:AlertIntervalHours", "24")]
    [InlineData("Dlq:RetentionDays", "90")]
    public void All_ContainsDlqKey_WithExpectedDefault(string key, string expectedDefault)
    {
        var definition = SettingDefinitions.Find(key);

        Assert.NotNull(definition);
        Assert.Equal(expectedDefault, definition!.DefaultValue);
    }

    // The session idle timeout is applied to SessionOptions when the request pipeline is
    // built, and the framework reads that value once. Nothing can re-read it per request,
    // so it cannot be honoured from the settings store — offering it as an editable
    // setting produced a control that saved, redisplayed and changed nothing. It stays a
    // configuration-only value; this pins that it is not advertised as editable.
    [Fact]
    public void All_DoesNotOfferTheSessionIdleTimeout_BecauseItIsFixedAtStartup()
    {
        Assert.Null(SettingDefinitions.Find(SettingKeys.SearchAnalyticsSessionIdleMinutes));
    }

    // The fake/real Notify choice is made once at composition time from IConfiguration, not
    // re-read per request, so an admin control for it saves, redisplays and changes nothing —
    // same reasoning as the session idle timeout above.
    [Fact]
    public void All_DoesNotOfferNotifyUseFake_BecauseItIsFixedAtStartup()
    {
        Assert.Null(SettingDefinitions.Find(SettingKeys.NotifyUseFake));
    }

    // The other two session settings ARE read per request, so they must stay editable.
    [Theory]
    [InlineData("SearchAnalytics:SessionAbsoluteHours")]
    [InlineData("SearchAnalytics:ShowSessionComment")]
    public void All_OffersThePerRequestSessionSettings(string key)
    {
        Assert.NotNull(SettingDefinitions.Find(key));
    }

    [Theory]
    [InlineData("Notifications:DigestHour", "8")]
    [InlineData("Notifications:DigestWeekday", "1")]
    public void All_ContainsTheDigestScheduleKeys_AsIntsWithDefaults(string key, string expectedDefault)
    {
        var definition = SettingDefinitions.Find(key);

        Assert.NotNull(definition);
        Assert.Equal(expectedDefault, definition!.DefaultValue);
        Assert.Equal(SettingKind.Int, definition.Kind);
    }

    [Fact]
    public void All_KeysAreUnique()
    {
        var keys = SettingDefinitions.All.Select(d => d.Key).ToList();

        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void Find_UnknownKey_ReturnsNull()
    {
        Assert.Null(SettingDefinitions.Find("Dlq:NotARealKey"));
    }

    [Fact]
    public void FullPayloadEnabled_IsBoolKind()
    {
        var definition = SettingDefinitions.Find(SettingKeys.DlqFullPayloadEnabled);

        Assert.NotNull(definition);
        Assert.Equal(SettingKind.Bool, definition!.Kind);
    }

    [Theory]
    [InlineData("Dlq:AlertThreshold", SettingKind.Int)]
    [InlineData("Dlq:AlertIntervalHours", SettingKind.Int)]
    [InlineData("Dlq:RetentionDays", SettingKind.Int)]
    [InlineData("CMS:PageLength", SettingKind.Int)]
    [InlineData("Dlq:AlertRecipients", SettingKind.String)]
    public void NonBoolSettings_HaveExpectedKind(string key, SettingKind expected)
    {
        var definition = SettingDefinitions.Find(key);

        Assert.NotNull(definition);
        Assert.Equal(expected, definition!.Kind);
    }

    [Fact]
    public void SearchDebugOn_IsRegistered_AsBool_OffByDefault()
    {
        var definition = SettingDefinitions.Find(SettingKeys.SearchDebugOn);

        Assert.NotNull(definition);
        Assert.Equal("CMS:SearchDebugOn", definition!.Key);
        Assert.Equal(SettingKind.Bool, definition.Kind);
        Assert.Equal("false", definition.DefaultValue);
    }

    [Fact]
    public void NotificationsMaxRecipientsPerSend_IsRegistered_AsInt_DefaultsTo5000()
    {
        var definition = SettingDefinitions.Find(SettingKeys.NotificationsMaxRecipientsPerSend);

        Assert.NotNull(definition);
        Assert.Equal("Notifications:MaxRecipientsPerSend", definition!.Key);
        Assert.Equal(SettingKind.Int, definition.Kind);
        Assert.Equal("5000", definition.DefaultValue);
    }

    [Fact]
    public void SendsPerMinute_IsDeclared_WithADefaultOf600()
    {
        var definition = SettingDefinitions.Find(SettingKeys.NotificationsSendsPerMinute);

        Assert.NotNull(definition);
        Assert.Equal("Notifications:SendsPerMinute", definition!.Key);
        Assert.Equal(SettingKind.Int, definition.Kind);
        Assert.Equal("600", definition.DefaultValue);
    }

    [Fact]
    public void EmailLogRetentionDays_IsDeclared_AsInt_WithADefaultOf90()
    {
        var definition = SettingDefinitions.Find(SettingKeys.NotificationsEmailLogRetentionDays);

        Assert.NotNull(definition);
        Assert.Equal("Notifications:EmailLogRetentionDays", definition!.Key);
        Assert.Equal(SettingKind.Int, definition.Kind);
        Assert.Equal("90", definition.DefaultValue);
        Assert.False(definition.ManagedElsewhere);
    }

    [Fact]
    public void SendRecipientRetentionDays_IsDeclared_AsInt_WithADefaultOf400()
    {
        var definition = SettingDefinitions.Find(SettingKeys.NotificationsSendRecipientRetentionDays);

        Assert.NotNull(definition);
        Assert.Equal("Notifications:SendRecipientRetentionDays", definition!.Key);
        Assert.Equal(SettingKind.Int, definition.Kind);
        Assert.Equal("400", definition.DefaultValue);
        Assert.False(definition.ManagedElsewhere);
    }

    [Fact]
    public void HistoryRetentionDays_IsDeclared_AsInt_WithADefaultOf730()
    {
        var definition = SettingDefinitions.Find(SettingKeys.NotificationsHistoryRetentionDays);

        Assert.NotNull(definition);
        Assert.Equal("Notifications:HistoryRetentionDays", definition!.Key);
        Assert.Equal(SettingKind.Int, definition.Kind);
        Assert.Equal("730", definition.DefaultValue);
        Assert.False(definition.ManagedElsewhere);
    }

    [Theory]
    [InlineData("AppLogs:RetentionDays", "14")]
    [InlineData("AppLogs:RetentionIntervalMinutes", "60")]
    public void AppLogRetentionSettings_AreIntSettings_WithTheExpectedDefault(string key, string expectedDefault)
    {
        var definition = SettingDefinitions.Find(key);

        Assert.NotNull(definition);
        Assert.Equal(SettingKind.Int, definition!.Kind);
        Assert.Equal(expectedDefault, definition.DefaultValue);
    }

    [Fact]
    public void AppLogRetentionDays_DescriptionNamesTheHardLimit()
    {
        var definition = SettingDefinitions.Find(SettingKeys.AppLogsRetentionDays);

        Assert.NotNull(definition);
        Assert.Contains("90", definition!.Description);
    }

    [Theory]
    [InlineData(SettingKeys.NotificationsEmailLogRetentionDays)]
    [InlineData(SettingKeys.NotificationsSendRecipientRetentionDays)]
    [InlineData(SettingKeys.NotificationsUnconfirmedSignupPurgeDays)]
    public void RetentionSettingsTheNoticeStates_PointToTheNotice(string key)
    {
        Assert.Contains("privacy notice", SettingDefinitions.Find(key)!.Description);
    }
}
