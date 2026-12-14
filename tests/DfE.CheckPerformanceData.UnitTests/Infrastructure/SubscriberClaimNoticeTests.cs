using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Infrastructure.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Infrastructure;

public sealed class SubscriberClaimNoticeTests
{
    private static (HttpContext Context, ITempDataDictionary TempData) ContextWithTempData()
    {
        var tempData = Substitute.For<ITempDataDictionary>();
        var factory = Substitute.For<ITempDataDictionaryFactory>();
        factory.GetTempData(Arg.Any<HttpContext>()).Returns(tempData);
        var services = new ServiceCollection().AddSingleton(factory).BuildServiceProvider();
        return (new DefaultHttpContext { RequestServices = services }, tempData);
    }

    [Fact]
    public void Remember_ForAClaim_StoresTheAddressForTheNextPageAndSaves()
    {
        var (context, tempData) = ContextWithTempData();

        SubscriberClaimNotice.Remember(context, ReconcileOutcome.Claimed, "Head@School.test");

        tempData.Received(1)[SubscriberClaimNotice.TempDataKey] = "Head@School.test";
        tempData.Received(1).Save();
    }

    [Theory]
    [InlineData(ReconcileOutcome.NothingToDo)]
    [InlineData(ReconcileOutcome.Refreshed)]
    [InlineData(ReconcileOutcome.Merged)]
    [InlineData(ReconcileOutcome.AmbiguousLeftAlone)]
    public void Remember_ForAnyOtherOutcome_StoresNothing(ReconcileOutcome outcome)
    {
        var (context, tempData) = ContextWithTempData();

        SubscriberClaimNotice.Remember(context, outcome, "head@school.test");

        tempData.DidNotReceive().Save();
    }

    [Fact]
    public void Remember_WithNoAddress_StoresNothing()
    {
        var (context, tempData) = ContextWithTempData();

        SubscriberClaimNotice.Remember(context, ReconcileOutcome.Claimed, " ");

        tempData.DidNotReceive().Save();
    }
}
