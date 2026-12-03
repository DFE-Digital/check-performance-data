using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>
/// Renders the version history through the real Razor view engine to pin that every action sits in
/// one column and that a version which cannot be deleted says why.
/// </summary>
public sealed class EmailTemplateVersionsViewRenderTests
{
    private const string ViewPath = "/Views/EmailTemplatesAdmin/Versions.cshtml";

    private static EmailTemplateVersionDto Version(
        int id,
        bool isLive = false,
        DateTime? from = null,
        bool canDelete = false,
        TemplateVersionDeleteBlock? block = null,
        int sends = 0) => new()
        {
            Id = Guid.NewGuid(),
            VersionId = id,
            IsLive = isLive,
            PublishFromUtc = from,
            Subject = "S",
            Body = "B",
            MinorVersion = 0,
            CreatedAtUtc = new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc),
            CanDelete = canDelete,
            DeleteBlockedBy = block,
            SendCount = sends
        };

    private static Task<string> RenderAsync(bool canManage, params EmailTemplateVersionDto[] versions) =>
        RazorPartialRenderer.RenderAsync(ViewPath, new EmailTemplateVersionsViewModel
        {
            Id = Guid.NewGuid(),
            Name = "Page published",
            Versions = versions,
            CanManageDates = canManage
        });

    [Fact]
    public async Task Actions_AreOneColumn_NotSeparateColumns()
    {
        var html = await RenderAsync(true, Version(1, isLive: true, from: new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc)));

        Assert.Contains(">Actions</th>", html);
        Assert.Contains("govuk-list", html);
        Assert.Equal(7, System.Text.RegularExpressions.Regex.Matches(html, "<th ").Count);
        Assert.DoesNotContain("<span class=\"govuk-visually-hidden\">Preview</span></th>", html);
        Assert.Contains("In use from", html);
        Assert.DoesNotContain("Saved by</th>", html);
        Assert.Contains("Last saved", html);
    }

    [Fact]
    public async Task LiveVersion_SaysItCannotBeDeleted()
    {
        var html = await RenderAsync(true,
            Version(1, isLive: true, from: new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc), block: TemplateVersionDeleteBlock.IsLive));

        Assert.Contains("In use, cannot be deleted", html);
        Assert.DoesNotContain("/delete\"", html);
    }

    [Fact]
    public async Task ScheduledVersion_SaysItCannotBeDeleted()
    {
        var html = await RenderAsync(true,
            Version(2, from: DateTime.UtcNow.AddDays(5), block: TemplateVersionDeleteBlock.IsScheduled));

        Assert.Contains("Scheduled, cannot be deleted", html);
        Assert.DoesNotContain("/delete\"", html);
    }

    [Fact]
    public async Task UsedVersion_SaysHowManyEmails()
    {
        var html = await RenderAsync(true,
            Version(1, from: new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc), block: TemplateVersionDeleteBlock.UsedBySends, sends: 3));

        Assert.Contains("Used for 3 emails, cannot be deleted", html);
    }

    [Fact]
    public async Task UsedVersion_SingleEmail_IsNotPlural()
    {
        var html = await RenderAsync(true,
            Version(1, from: new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc), block: TemplateVersionDeleteBlock.UsedBySends, sends: 1));

        Assert.Contains("Used for 1 email, cannot be deleted", html);
    }

    [Fact]
    public async Task DeletableVersion_OffersDeleteAndNoReason()
    {
        var html = await RenderAsync(true,
            Version(1, from: new DateTime(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc), canDelete: true));

        Assert.Contains("/versions/1/delete\"", html);
        Assert.DoesNotContain("cannot be deleted", html);
        Assert.Contains("Delete<span class=\"govuk-visually-hidden\"> version 1</span>", html);
    }

    [Fact]
    public async Task WithoutManageRights_NoScheduleDeleteOrReason()
    {
        var html = await RenderAsync(false, Version(1, isLive: true, from: DateTime.UtcNow.AddDays(-1), block: TemplateVersionDeleteBlock.IsLive));

        Assert.Contains("Preview<span class=\"govuk-visually-hidden\"> version 1</span>", html);
        Assert.DoesNotContain("cannot be deleted", html);
        Assert.DoesNotContain("/schedule", html);
    }
}
