namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A mailing list the development data creates, as it is put back on every seed.</summary>
public sealed record DevelopmentTestingMailingList(
    string Key, string Name, string Description, bool IsActive, NameCollection NameCollection);

/// <summary>
/// The mailing lists the Email sign-up test page, under /development-testing, joins. A list-mode
/// sign-up button names its list by key and renders nothing when no such list exists, so the
/// lists have to come with the development data rather than be made by hand before the page can
/// be tried. There is one of each kind: an open list, an open list that asks for a name, and a
/// closed list, whose button renders nothing.
/// </summary>
public static class DevelopmentTestingMailingLists
{
    public static readonly IReadOnlyList<DevelopmentTestingMailingList> All =
    [
        new("development-testing",
            "Development testing list",
            "A list for trying the Email sign-up button. Created with the development data.",
            IsActive: true, NameCollection.None),
        new("development-testing-with-names",
            "Development testing list that asks for a name",
            "A list for trying sign-up with a first and last name. Created with the development data.",
            IsActive: true, NameCollection.Required),
        new("development-testing-closed",
            "Development testing closed list",
            "A closed list. Its sign-up button renders nothing. Created with the development data.",
            IsActive: false, NameCollection.None),
    ];
}
