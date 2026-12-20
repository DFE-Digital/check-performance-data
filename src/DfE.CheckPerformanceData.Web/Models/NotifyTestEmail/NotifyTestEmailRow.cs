namespace DfE.CheckPerformanceData.Web.Models.NotifyTestEmail;

public sealed class NotifyTestEmailRow
{
    public required string MaskedAddress { get; init; }
    public required string Result { get; init; }
}
