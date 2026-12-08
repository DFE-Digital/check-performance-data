using DfE.CheckPerformanceData.Web.Analytics;
using Serilog.Core;
using Serilog.Events;

namespace DfE.CheckPerformanceData.Web.Diagnostics;

// ASP.NET Core puts the request path on a log scope, so every log line written inside a request
// carries a RequestPath property. On a notification token path that value holds the token, which
// is a credential. This enricher masks the token segment on every event before a sink sees it.
public sealed class TokenPathLogEnricher : ILogEventEnricher
{
    public const string RequestPathProperty = "RequestPath";

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        if (logEvent.Properties.TryGetValue(RequestPathProperty, out var value)
            && value is ScalarValue { Value: string path }
            && QueryRedaction.RedactPath(path) is { } masked
            && !ReferenceEquals(masked, path))
        {
            logEvent.AddOrUpdateProperty(new LogEventProperty(RequestPathProperty, new ScalarValue(masked)));
        }
    }
}
