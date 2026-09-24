using DfE.CheckPerformanceData.Application.Notifications;
using DfE.CheckPerformanceData.Web.Models.EmailTemplates;

namespace DfE.CheckPerformanceData.Application.UnitTests.Web.Models;

// The version-history page's Edit link must point at the version SaveDraftAsync would actually
// update: the highest version, and only when it is unpublished. Publishing a version leaves it
// (and every version below it) unpublished-but-superseded, so "highest unpublished" alone is not
// enough — the check has to be "highest overall, and that one happens to be unpublished".
public sealed class EmailTemplateVersionsViewModelTests
{
    private static EmailTemplateVersionDto Version(int versionId, bool isPublished) => new()
    {
        Id = Guid.NewGuid(), VersionId = versionId, IsPublished = isPublished,
        Subject = "S", Body = "B", MinorVersion = 0, CreatedAtUtc = DateTime.UtcNow, CreatedBy = "admin"
    };

    [Fact]
    public void AfterPublishingV2_V1IsNotTheDraft()
    {
        var v1 = Version(1, isPublished: false);
        var v2 = Version(2, isPublished: true);
        var model = new EmailTemplateVersionsViewModel { Id = Guid.NewGuid(), Name = "T", Versions = [v2, v1] };

        Assert.False(model.IsDraft(v1));
        Assert.False(model.IsDraft(v2));
    }

    [Fact]
    public void TheHighestUnpublishedVersion_IsTheDraft()
    {
        var v1 = Version(1, isPublished: true);
        var v2 = Version(2, isPublished: false);
        var model = new EmailTemplateVersionsViewModel { Id = Guid.NewGuid(), Name = "T", Versions = [v2, v1] };

        Assert.True(model.IsDraft(v2));
        Assert.False(model.IsDraft(v1));
    }

    [Fact]
    public void WithNoVersions_NothingIsTheDraft()
    {
        var model = new EmailTemplateVersionsViewModel { Id = Guid.NewGuid(), Name = "T", Versions = [] };

        Assert.False(model.IsDraft(Version(1, isPublished: false)));
    }
}
