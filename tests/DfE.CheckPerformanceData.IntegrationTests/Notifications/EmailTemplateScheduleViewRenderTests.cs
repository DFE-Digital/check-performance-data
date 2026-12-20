using System.Text.RegularExpressions;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Renders the schedule page through the real Razor view engine, to pin the markup a screen reader
/// and the error summary depend on: hints tied to their radios, and every field that is in error
/// carrying the error class, its message and a described-by link.
/// </summary>
public sealed class EmailTemplateScheduleViewRenderTests
{
    private const string ViewPath = "/Views/EmailTemplatesAdmin/Schedule.cshtml";

    private static EmailTemplateScheduleViewModel Model(
        bool isLive = false,
        EmailTemplateScheduleForm? form = null,
        params TemplateValidationError[] errors) => new()
        {
            Id = Guid.NewGuid(),
            Name = "Page published",
            VersionId = 2,
            StatusLabel = isLive ? "In use" : "Draft",
            IsLive = isLive,
            CanCancel = false,
            Form = form ?? new EmailTemplateScheduleForm(),
            Errors = errors
        };

    private static string InputTag(string html, string id)
    {
        var match = Regex.Match(html, $"<input[^>]*\\sid=\"{Regex.Escape(id)}\"[^>]*>", RegexOptions.Singleline);
        Assert.True(match.Success, $"No input with id '{id}' was rendered.");
        return match.Value;
    }

    [Fact]
    public async Task TheForm_PostsTheMinorVersionTheNewestWordsHad()
    {
        var html = await RazorPartialRenderer.RenderAsync(
            ViewPath, Model() with { Form = new EmailTemplateScheduleForm { MinorVersion = 6 } });

        Assert.Contains("<input type=\"hidden\" name=\"MinorVersion\" value=\"6\" />", html);
    }

    [Theory]
    [InlineData("StartOption", "StartOption-item-hint", "It replaces the version in use now")]
    [InlineData("StartOption-2", "StartOption-2-item-hint", "Use UTC.")]
    public async Task EachStartRadio_IsDescribedByItsOwnHint(string radioId, string hintId, string hintText)
    {
        var html = await RazorPartialRenderer.RenderAsync(ViewPath, Model());

        Assert.Contains($"aria-describedby=\"{hintId}\"", InputTag(html, radioId));
        Assert.Matches(
            new Regex($"<div[^>]*id=\"{hintId}\"[^>]*>\\s*{Regex.Escape(hintText)}", RegexOptions.Singleline),
            html);
    }

    // An admin page, so the dates are shown in UTC and say so.
    [Fact]
    public async Task TheCurrentDates_AreShownInUtc()
    {
        var model = Model(isLive: true) with
        {
            CurrentFromUtc = new DateTime(2026, 7, 1, 9, 0, 0, DateTimeKind.Utc),
            CurrentToUtc = new DateTime(2026, 7, 8, 17, 30, 0, DateTimeKind.Utc)
        };

        var html = await RazorPartialRenderer.RenderAsync(ViewPath, model);

        Assert.Contains("In use from 1 Jul 2026 09:00 UTC, until 8 Jul 2026 17:30 UTC", html);
        Assert.DoesNotContain("UK time", html);
    }

    [Fact]
    public async Task AStartDateError_ShowsItsMessage_AndMarksTheFieldAsInError()
    {
        var model = Model(false, new EmailTemplateScheduleForm { StartOption = "at", StartAt = "rubbish" },
            new TemplateValidationError("StartAt", "Enter a real date and time"));

        var html = await RazorPartialRenderer.RenderAsync(ViewPath, model);

        Assert.Contains("id=\"StartAt-error\"", html);
        Assert.Contains("Enter a real date and time", html);
        var input = InputTag(html, "StartAt");
        Assert.Contains("govuk-input--error", input);
        Assert.Contains("aria-describedby=\"StartAt-hint StartAt-error\"", input);
        Assert.Contains("href=\"#StartAt\"", html);
    }

    [Fact]
    public async Task AnEndDateError_ShowsItsMessage_AndMarksTheFieldAsInError()
    {
        var model = Model(true, new EmailTemplateScheduleForm { EndAt = "rubbish" },
            new TemplateValidationError("EndAt", "Enter a real end date and time"));

        var html = await RazorPartialRenderer.RenderAsync(ViewPath, model);

        Assert.Contains("id=\"EndAt-error\"", html);
        var input = InputTag(html, "EndAt");
        Assert.Contains("govuk-input--error", input);
        Assert.Contains("aria-describedby=\"EndAt-hint EndAt-error\"", input);
    }

    [Fact]
    public async Task AMissingStartChoice_ShowsOnlyTheStartOptionError()
    {
        var model = Model(false, new EmailTemplateScheduleForm(),
            new TemplateValidationError("StartOption", "Select when to start sending this version"));

        var html = await RazorPartialRenderer.RenderAsync(ViewPath, model);

        Assert.Contains("id=\"StartOption-error\"", html);
        Assert.Contains("href=\"#StartOption\"", html);
        Assert.DoesNotContain("id=\"StartAt-error\"", html);
        Assert.DoesNotContain("id=\"EndAt-error\"", html);
        Assert.DoesNotContain("govuk-input--error", html);
    }

    [Fact]
    public async Task WithoutErrors_NoFieldIsMarkedAsInError()
    {
        var html = await RazorPartialRenderer.RenderAsync(ViewPath, Model());

        Assert.DoesNotContain("govuk-input--error", html);
        Assert.DoesNotContain("govuk-error-summary", html);
    }
}
