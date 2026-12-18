using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Models;

// The version-history page's Edit link must point at the version SaveDraftAsync would actually
// update: the highest non-deleted version, and only when it has no dates. Scheduling a version
// leaves it (and every version below it) undated-but-superseded once its window lapses, so "highest
// undated" alone is not enough — the check has to be "highest overall, and that one happens to have
// no dates".
public sealed class EmailTemplateVersionsViewModelTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static EmailTemplateVersionDto Version(int versionId, DateTime? publishFromUtc) => new()
    {
        Id = Guid.NewGuid(), VersionId = versionId, IsLive = false, PublishFromUtc = publishFromUtc,
        Subject = "S", Body = "B", MinorVersion = 0, CreatedAtUtc = Now, CreatedBy = "admin"
    };

    private static AdminListPage<T> OnePage<T>(params T[] items) => new(items, items.Length, 1, 20);

    private static EmailTemplateVersionsViewModel Model(params EmailTemplateVersionDto[] versions) => new()
    {
        NowUtc = DateTime.UtcNow, Id = Guid.NewGuid(), Name = "T", Versions = OnePage(versions),
        HighestVersionId = versions.Length == 0 ? 0 : versions.Max(v => v.VersionId)
    };

    [Fact]
    public void AfterPublishingV2_V1IsNotTheDraft()
    {
        var v1 = Version(1, publishFromUtc: null);
        var v2 = Version(2, publishFromUtc: Now.AddMinutes(-1));
        var model = Model(v2, v1);

        Assert.False(model.IsDraft(v1));
        Assert.False(model.IsDraft(v2));
    }

    [Fact]
    public void TheHighestUndatedVersion_IsTheDraft()
    {
        var v1 = Version(1, publishFromUtc: Now.AddMinutes(-1));
        var v2 = Version(2, publishFromUtc: null);
        var model = Model(v2, v1);

        Assert.True(model.IsDraft(v2));
        Assert.False(model.IsDraft(v1));
    }

    [Fact]
    public void WithNoVersions_NothingIsTheDraft()
    {
        var model = Model();

        Assert.False(model.IsDraft(Version(1, publishFromUtc: null)));
    }

    // On a later page the highest version is not on the page. The draft is still the highest
    // version of the template, so no row on this page is the draft.
    [Fact]
    public void OnALaterPage_TheHighestRowOfThePageIsNotTheDraft()
    {
        var v1 = Version(1, publishFromUtc: null);
        var model = Model(v1) with { Versions = new AdminListPage<EmailTemplateVersionDto>([v1], 21, 2, 20), HighestVersionId = 21 };

        Assert.False(model.IsDraft(v1));
    }

    // The page has two paged tables. Each pager's links keep the other table's page.
    [Fact]
    public void PageLinks_KeepTheOtherTablesPage()
    {
        var id = Guid.NewGuid();
        var model = Model() with
        {
            Id = id,
            Versions = new AdminListPage<EmailTemplateVersionDto>([], 60, 3, 20),
            History = new AdminListPage<EmailTemplateHistoryEntry>([], 60, 2, 20)
        };

        Assert.Equal($"/admin/notifications/templates/{id}/versions?versionsPage=1&historyPage=2", model.VersionsPageUrl(1));
        Assert.Equal($"/admin/notifications/templates/{id}/versions?versionsPage=3&historyPage=3", model.HistoryPageUrl(3));
    }

    // No directory lookup turns a stored DfE Sign-in subject id back into a name, so the version
    // history shows a clear label rather than the raw, meaningless GUID.
    [Fact]
    public void DisplayUser_ForAStoredId_IsAClearLabelNotTheRawId()
    {
        Assert.Equal("An administrator", EmailTemplateVersionsViewModel.DisplayUser("f3b9c1c2-7f6a-4a3d-9c1a-2f9b6a1e4d21"));
    }

    [Fact]
    public void DisplayUser_ForNoId_IsADash()
    {
        Assert.Equal("—", EmailTemplateVersionsViewModel.DisplayUser(null));
        Assert.Equal("—", EmailTemplateVersionsViewModel.DisplayUser(""));
    }

    // The seeded v1 of a system template stores "system" as its creator/publisher, not a real DfE
    // Sign-in subject — showing "An administrator" for it would misattribute the seed to a person
    // who never touched it.
    [Fact]
    public void DisplayUser_ForTheSeedMarker_IsNotAttributedToAnAdministrator()
    {
        Assert.Equal("Automatically, when the service started", EmailTemplateVersionsViewModel.DisplayUser("system"));
    }
}
