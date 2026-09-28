namespace DfE.CheckPerformanceData.Web.Models.NotifyTestEmail;

public sealed class NotifyTestEmailRow
{
    public required string MaskedAddress { get; init; }
    public required string Result { get; init; }
}

public sealed class NotifyTestEmailViewModel
{
    public required int MaxRecipients { get; init; }

    public string? To { get; init; }
    public string? Subject { get; init; }
    public string? Body { get; init; }

    public string? ToError { get; init; }
    public string? SubjectError { get; init; }
    public string? BodyError { get; init; }

    public string? BannerHeading { get; init; }
    public string? BannerBody { get; init; }
    public bool BannerIsSuccess { get; init; }

    public IReadOnlyList<NotifyTestEmailRow> Results { get; init; } = [];

    public bool HasErrors => ToError is not null || SubjectError is not null || BodyError is not null;
}
