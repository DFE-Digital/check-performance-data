using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.Web.Models.NotifySettings;

public sealed class NotifyApiKeyFormModel
{
    public required int Version { get; init; }
    public string? ApiKey { get; init; }
    public string? ApiKeyError { get; init; }
    public bool HasExistingKey { get; init; }
}
