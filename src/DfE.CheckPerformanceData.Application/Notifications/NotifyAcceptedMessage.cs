namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// An email that GOV.UK Notify accepted, as Notify reports it now. <paramref name="Body"/> is the
/// text Notify holds for the email, when it gives it. It can hold live links: never log it.
/// </summary>
public sealed record NotifyAcceptedMessage(string Id, string Status, string? Body = null)
{
    // The body can hold live links, so the generated ToString leaves it out.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id).Append(", Status = ").Append(Status).Append(", Body = (withheld)");
        return true;
    }
}
