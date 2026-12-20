using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.UnitTests.Notifications;

// The admin lists page by the CMS:PageLength setting. A missing or non-positive value falls back to
// one shared default; a positive one is used as it is.
public sealed class AdminListPagingFallbackTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Size_FallsBackToTheSharedDefault_WhenTheSettingIsNotPositive(int setting) =>
        Assert.Equal(AdminListPaging.DefaultPageSize, AdminListPaging.Size(setting));

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(500)]
    public void Size_UsesTheSettingAsItIs_WhenPositive(int setting) =>
        Assert.Equal(setting, AdminListPaging.Size(setting));

    // No notification list controller keeps its own copy of the fallback.
    [Fact]
    public void NoNotificationListController_DeclaresItsOwnDefaultPageSize()
    {
        var controllers = new[]
        {
            typeof(DfE.CheckPerformanceData.Web.Controllers.EmailLogController),
            typeof(DfE.CheckPerformanceData.Web.Controllers.NotificationSendsController),
            typeof(DfE.CheckPerformanceData.Web.Controllers.SubscriberAdminController),
            typeof(DfE.CheckPerformanceData.Web.Controllers.MailingListAdminController),
            typeof(DfE.CheckPerformanceData.Web.Controllers.PageFollowerAdminController)
        };

        foreach (var controller in controllers)
        {
            var own = controller.GetFields(
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                .Where(f => f.Name == "DefaultPageSize");
            Assert.Empty(own);
        }
    }
}
