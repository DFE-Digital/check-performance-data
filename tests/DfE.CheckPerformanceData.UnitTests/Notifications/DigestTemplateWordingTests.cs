using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

/// <summary>
/// The daily summary goes out at a set hour, usually in the morning, so most of what it lists
/// changed the day before. Its words must not say "today".
/// </summary>
public class DigestTemplateWordingTests
{
    private static SystemEmailTemplate Daily() =>
        EmailTemplateCatalogue.SystemTemplates.Single(t => t.Key == EmailTemplateCatalogue.DigestDailyKey);

    [Fact]
    public void DailySummary_DoesNotSayToday()
    {
        var daily = Daily();

        Assert.DoesNotContain("today", daily.DefaultSubject, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("today", daily.DefaultBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DailySummary_SaysSinceYourLastSummary()
    {
        var daily = Daily();

        Assert.Contains("since your last summary", daily.DefaultSubject, StringComparison.Ordinal);
        Assert.Contains("since your last summary", daily.DefaultBody, StringComparison.Ordinal);
    }
}
