using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

/// <summary>The pure scheduling rules a template version's dates must satisfy, shared by the
/// service and the controller so a crafted POST is held to the same standard as the form.</summary>
public sealed class EmailTemplateWindowRulesTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    [Fact]
    public void AStartInTheFuture_WithNoEnd_IsValid()
    {
        var errors = EmailTemplateWindowRules.Validate(
            Now.AddDays(1), null, Now, versionIsLive: false, existingFromUtc: null, startIsNow: false);

        Assert.Empty(errors);
    }

    [Fact]
    public void StartingNow_IsValidEvenThoughNowIsNotInTheFuture()
    {
        var errors = EmailTemplateWindowRules.Validate(
            Now, null, Now, versionIsLive: false, existingFromUtc: null, startIsNow: true);

        Assert.Empty(errors);
    }

    [Fact]
    public void AStartAtADateThatHasPassed_IsRefused_PointingAtTheNowOption()
    {
        var errors = EmailTemplateWindowRules.Validate(
            Now.AddMinutes(-5), null, Now, versionIsLive: false, existingFromUtc: null, startIsNow: false);

        var error = Assert.Single(errors);
        Assert.Equal("StartAt", error.Field);
        Assert.Contains("must be in the future", error.Message);
    }

    [Fact]
    public void AnEndBeforeOrAtTheStart_IsRefused()
    {
        var from = Now.AddDays(1);
        var errors = EmailTemplateWindowRules.Validate(
            from, from, Now, versionIsLive: false, existingFromUtc: null, startIsNow: false);

        var error = Assert.Single(errors);
        Assert.Equal("EndAt", error.Field);
        Assert.Equal("The end must be after the start", error.Message);
    }

    [Fact]
    public void AnEndThatHasPassed_IsRefused()
    {
        // The version is live (from is unchanged, in the past); the proposed end has also passed.
        var from = Now.AddDays(-1);
        var errors = EmailTemplateWindowRules.Validate(
            from, Now.AddMinutes(-1), Now, versionIsLive: true, existingFromUtc: from, startIsNow: false);

        var error = Assert.Single(errors);
        Assert.Equal("EndAt", error.Field);
        Assert.Equal("The end must be in the future", error.Message);
    }

    [Fact]
    public void ChangingWhenTheLiveVersionStarted_IsRefused()
    {
        var existingFrom = Now.AddDays(-3);
        var errors = EmailTemplateWindowRules.Validate(
            Now.AddDays(-1), null, Now, versionIsLive: true, existingFromUtc: existingFrom, startIsNow: false);

        var error = Assert.Single(errors);
        Assert.Equal("StartAt", error.Field);
        Assert.Equal("You cannot change when the version in use now started", error.Message);
    }

    [Fact]
    public void EndingTheLiveVersionLater_IsValid()
    {
        var existingFrom = Now.AddDays(-3);
        var errors = EmailTemplateWindowRules.Validate(
            existingFrom, Now.AddDays(1), Now, versionIsLive: true, existingFromUtc: existingFrom, startIsNow: false);

        Assert.Empty(errors);
    }
}
