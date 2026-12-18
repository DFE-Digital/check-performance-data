using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Web.Models.Notifications;

public sealed record SubscriberPersonViewModel
{
    public required Guid Id { get; init; }
    public required SubscriberPerson Person { get; init; }
    public bool CanErase { get; init; }
    public bool CanSeeLists { get; init; }
    public bool CanSeeSends { get; init; }
    /// <summary>The viewer can open the page editor, so followed page titles link to it.</summary>
    public bool CanSeePages { get; init; }

    /// <summary>The viewer holds the Pages (page followers) grant, so they can stop a page follow.</summary>
    public bool CanManageFollows { get; init; }

    public bool CanSeeEmailLog { get; init; }

    /// <summary>The link to another page of the mailing lists. It keeps the page of the followed pages.</summary>
    public string ListsPageUrl(int page) => PageUrl(page, Person.Pages.Page);

    /// <summary>The link to another page of the followed pages. It keeps the page of the mailing lists.</summary>
    public string PagesPageUrl(int page) => PageUrl(Person.Lists.Page, page);

    private string PageUrl(int listsPage, int pagesPage) =>
        $"/admin/notifications/subscribers/{Id}?listsPage={listsPage}&pagesPage={pagesPage}";
}
