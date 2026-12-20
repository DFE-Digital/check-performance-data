using DfE.CheckPerformanceData.Application.Settings;
using DfE.CheckPerformanceData.Web.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace DfE.CheckPerformanceData.UnitTests.Web;

// A value that a setting's rule refuses comes back to the settings page as a GOV.UK error on
// that setting, not as "is not a known setting".
public sealed class AdminSettingsControllerValueTests
{
    private readonly ISettingService _settings = Substitute.For<ISettingService>();

    [Fact]
    public async Task Save_ARefusedValue_ShowsTheRulesMessage_ForThatSetting()
    {
        _settings.SaveAsync(SettingKeys.NotificationsDigestHour, "25")
            .ThrowsAsync(new SettingValueException(SettingKeys.NotificationsDigestHour, "Enter a whole number from 0 to 23 for the hour"));
        var sut = new AdminSettingsController(_settings)
        {
            TempData = new TempDataDictionary(new DefaultHttpContext(), Substitute.For<ITempDataProvider>())
        };

        await sut.Save(SettingKeys.NotificationsDigestHour, "25");

        Assert.Equal("Enter a whole number from 0 to 23 for the hour", sut.TempData["SettingsError"]);
        Assert.Equal(SettingKeys.NotificationsDigestHour, sut.TempData["SettingsErrorKey"]);
        Assert.False(sut.TempData.ContainsKey("SettingsResult"));
    }
}
