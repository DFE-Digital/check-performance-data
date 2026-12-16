using System.Globalization;
using Refit;

namespace DfE.CheckPerformanceData.Infrastructure.ZendeskClient;

/// <summary>
/// Writes each dictionary entry as one <c>key=value</c> query pair. Refit cannot flatten a
/// <c>Dictionary&lt;string, object&gt;</c> at compile time, so <see cref="IZendeskApi"/> uses this
/// converter. The converter omits an entry that has a null value.
/// </summary>
public sealed class DictionaryQueryConverter : IQueryConverter<Dictionary<string, object>?>
{
    public void Flatten(
        Dictionary<string, object>? value,
        string keyPrefix,
        ref GeneratedQueryStringBuilder builder,
        RefitSettings settings)
    {
        if (value is null)
        {
            return;
        }

        foreach (var (key, item) in value)
        {
            builder.Add(keyPrefix + key, Convert.ToString(item, CultureInfo.InvariantCulture), false);
        }
    }
}
