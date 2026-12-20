namespace DfE.CheckPerformanceData.Application.Notifications;

public static class SubscribeModes
{
    public const string Page = "page";
    public const string List = "list";

    /// <summary>
    /// Props come from free-form JSON that an import or a hand-edited bundle can put anything in, so
    /// an unrecognised mode resolves to Page rather than throwing on a visitor's page render.
    /// </summary>
    public static SubscribeMode Parse(string? value) =>
        string.Equals(value?.Trim(), List, StringComparison.OrdinalIgnoreCase)
            ? SubscribeMode.List
            : SubscribeMode.Page;
}
