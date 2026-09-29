namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>A mailing list as the subscribe widget and the preferences page need it.</summary>
public sealed record MailingListDto
{
    public required Guid Id { get; init; }
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }

    /// <summary>
    /// False once a list is closed. A closed list keeps its members and stays exportable but takes
    /// no new joins, and a widget pointing at one renders nothing rather than offering a control
    /// that would be refused.
    /// </summary>
    public required bool IsActive { get; init; }

    /// <summary>Whether joining this list asks for a first and last name, and how strictly.</summary>
    public NameCollection NameCollection { get; init; } = NameCollection.None;
}
