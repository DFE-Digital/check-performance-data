using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Settings;
using NSubstitute;

namespace DfE.CheckPerformanceData.UnitTests.Notifications;

public sealed class DigestSendTimeTextProviderTests
{
    [Fact]
    public async Task GetAsync_ReadsTheDigestScheduleSettings()
    {
        var settings = Substitute.For<ISettingService>();
        settings.GetIntAsync(SettingKeys.NotificationsDigestHour).Returns(17);
        settings.GetIntAsync(SettingKeys.NotificationsDigestWeekday).Returns(5);

        var text = await new DigestSendTimeTextProvider(settings).GetAsync();

        Assert.Equal("at 5pm", text.Daily);
        Assert.Equal("on Fridays at 5pm", text.Weekly);
    }

    [Fact]
    public async Task GetAsync_WithValuesOutOfRange_UsesTheScheduleDefaults()
    {
        var settings = Substitute.For<ISettingService>();
        settings.GetIntAsync(SettingKeys.NotificationsDigestHour).Returns(99);
        settings.GetIntAsync(SettingKeys.NotificationsDigestWeekday).Returns(0);

        var text = await new DigestSendTimeTextProvider(settings).GetAsync();

        Assert.Equal("at 8am", text.Daily);
        Assert.Equal("on Mondays at 8am", text.Weekly);
    }

    [Theory]
    [InlineData("Immediate", true)]
    [InlineData("Daily", true)]
    [InlineData("Weekly", true)]
    [InlineData("daily", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void DigestCadence_IsKnown_MatchesExactNamesOnly(string? value, bool expected) =>
        Assert.Equal(expected, DigestCadence.IsKnown(value));
}
