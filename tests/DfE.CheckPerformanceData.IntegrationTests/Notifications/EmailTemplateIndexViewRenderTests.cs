using System.Security.Claims;
using DfE.CheckPerformanceData.Application.Admin;
using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Application.Notify;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace DfE.CheckPerformanceData.IntegrationTests.Notifications;

/// <summary>The template list page: the Active / All / Archived filter, the archived rows and the counts.</summary>
public sealed class EmailTemplateIndexViewRenderTests
{
    private const string ViewPath = "/Views/EmailTemplatesAdmin/Index.cshtml";

    private static EmailTemplateSummary Template(
        string name, Guid? id = null, DateTime? archivedAt = null, string? archivedBy = null) => new()
    {
        Id = id ?? Guid.NewGuid(), Key = name.ToLowerInvariant().Replace(' ', '-'), Name = name,
        Trigger = EmailTemplateTriggers.PagePublished, LatestVersion = 1,
        ArchivedAtUtc = archivedAt, ArchivedBy = archivedBy
    };

    private static Task<string> RenderAsync(TemplateListFilter filter, params EmailTemplateSummary[] templates) =>
        RazorPartialRenderer.RenderAsync(ViewPath,
            new EmailTemplateIndexViewModel { Templates = new AdminListPage<EmailTemplateSummary>(templates, templates.Length, 1, 20), Filter = filter },
            configureServices: Services);

    private static void Services(IServiceCollection services)
    {
        // The page shows the Notify service line through a view component.
        var runtime = Substitute.For<INotifyRuntime>();
        runtime.GetStateAsync(Arg.Any<CancellationToken>()).Returns(new NotifyRuntimeState(
            Mode: NotifyMode.Live, KeySource: ValueSource.Configuration, KeyName: null, KeyLast4: null,
            TemplateId: null, TemplateIdSource: ValueSource.None,
            ReplyToId: null, ReplyToIdSource: ValueSource.None,
            SendingEnabled: true, ServiceLabel: "Test service", ConfiguredValueWarnings: [],
            DirectSends: DirectSendBehaviour.Send, Outbox: OutboxBehaviour.Send));
        services.AddSingleton(runtime);
        var access = Substitute.For<IAdminAccessPolicy>();
        access.CanAccessAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<string>()).Returns(true);
        services.AddSingleton(access);
    }

    [Fact]
    public async Task WithMoreThanOnePage_ThePagerKeepsTheFilter_AndTheCountIsTheTotal()
    {
        var html = await RazorPartialRenderer.RenderAsync(ViewPath,
            new EmailTemplateIndexViewModel
            {
                Templates = new AdminListPage<EmailTemplateSummary>([Template("Digest")], Total: 41, Page: 1, PageSize: 20),
                Filter = TemplateListFilter.Archived
            },
            configureServices: Services);

        Assert.Contains("Showing 41 archived templates", html);
        Assert.Contains("href=\"/admin/notifications/templates?show=archived&amp;page=2\" rel=\"next\"", html);
    }

    [Fact]
    public async Task TheFilterIsAGetFormWithThreeRadios_AndTheChosenOneChecked()
    {
        var html = await RenderAsync(TemplateListFilter.Archived, Template("Digest"));

        Assert.Contains("method=\"get\" action=\"/admin/notifications/templates\"", html);
        Assert.Contains("name=\"show\"", html);
        Assert.Contains("value=\"active\"", html);
        Assert.Contains("value=\"all\"", html);
        Assert.Matches("value=\"archived\"[^>]*checked", html);
        Assert.DoesNotMatch("value=\"active\"[^>]*checked", html);
        Assert.Contains("Apply", html);
    }

    [Fact]
    public async Task ActiveRows_AreLinks_WithNoArchivedTag_AndAnActiveCount()
    {
        var one = Template("Digest");
        var two = Template("Reminder");

        var html = await RenderAsync(TemplateListFilter.Active, one, two);

        Assert.Contains($"href=\"/admin/notifications/templates/{one.Id}\"", html);
        Assert.Contains("Showing 2 active templates", html);
        Assert.DoesNotContain("govuk-tag--grey", html);
    }

    [Fact]
    public async Task TheCountSaysTemplate_NotTemplates_ForOne()
    {
        var html = await RenderAsync(TemplateListFilter.Active, Template("Digest"));

        Assert.Contains("Showing 1 active template", html);
        Assert.DoesNotContain("1 active templates", html);
    }

    [Fact]
    public async Task ArchivedRows_AreLinks_ShowAGreyTag_AndWhenAndByWhom()
    {
        var archived = Template("Put away", archivedAt: new DateTime(2026, 11, 30, 9, 15, 0, DateTimeKind.Utc),
            archivedBy: "admin-3");

        var html = await RenderAsync(TemplateListFilter.Archived, archived);

        Assert.Contains($"href=\"/admin/notifications/templates/{archived.Id}\"", html);
        Assert.Contains("Put away", html);
        Assert.Contains("<strong class=\"govuk-tag govuk-tag--grey\">Archived</strong>", html);
        Assert.Contains("Archived 30 Nov 2026 UTC by ", html);
        Assert.Contains("Showing 1 archived template", html);
    }

    [Fact]
    public async Task All_LinksBothActiveAndArchivedRows()
    {
        var active = Template("Digest");
        var archived = Template("Put away", archivedAt: DateTime.UtcNow, archivedBy: "admin-3");

        var html = await RenderAsync(TemplateListFilter.All, active, archived);

        Assert.Contains($"href=\"/admin/notifications/templates/{active.Id}\"", html);
        Assert.Contains($"href=\"/admin/notifications/templates/{archived.Id}\"", html);
        Assert.Contains("Showing 2 templates", html);
    }

    [Theory]
    [InlineData(TemplateListFilter.Active, "There are no active templates.")]
    [InlineData(TemplateListFilter.Archived, "There are no archived templates.")]
    [InlineData(TemplateListFilter.All, "There are no email templates yet.")]
    public async Task AnEmptyList_SaysSoPerFilter_AndShowsNoTable(TemplateListFilter filter, string text)
    {
        var html = await RenderAsync(filter);

        Assert.Contains(text, html);
        Assert.DoesNotContain("<table", html);
    }
}
