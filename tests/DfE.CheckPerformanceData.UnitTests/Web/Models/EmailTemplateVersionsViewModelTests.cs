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

    [Fact]
    public void AfterPublishingV2_V1IsNotTheDraft()
    {
        var v1 = Version(1, publishFromUtc: null);
        var v2 = Version(2, publishFromUtc: Now.AddMinutes(-1));
        var model = new EmailTemplateVersionsViewModel { Id = Guid.NewGuid(), Name = "T", Versions = [v2, v1] };

        Assert.False(model.IsDraft(v1));
        Assert.False(model.IsDraft(v2));
    }

    [Fact]
    public void TheHighestUndatedVersion_IsTheDraft()
    {
        var v1 = Version(1, publishFromUtc: Now.AddMinutes(-1));
        var v2 = Version(2, publishFromUtc: null);
        var model = new EmailTemplateVersionsViewModel { Id = Guid.NewGuid(), Name = "T", Versions = [v2, v1] };

        Assert.True(model.IsDraft(v2));
        Assert.False(model.IsDraft(v1));
    }

    [Fact]
    public void WithNoVersions_NothingIsTheDraft()
    {
        var model = new EmailTemplateVersionsViewModel { Id = Guid.NewGuid(), Name = "T", Versions = [] };

        Assert.False(model.IsDraft(Version(1, publishFromUtc: null)));
    }
}
