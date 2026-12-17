using System.Net;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace DfE.CheckPerformanceData.Infrastructure.RulesEngine;

/// <summary>
/// Real <see cref="IRulesBlobReader"/> backed by an Azure Blob container.
/// </summary>
public sealed class AzureRulesBlobReader : IRulesBlobReader
{
    private const int NotModifiedStatus = (int)HttpStatusCode.NotModified;

    private readonly BlobContainerClient _container;

    public AzureRulesBlobReader(BlobContainerClient container)
    {
        ArgumentNullException.ThrowIfNull(container);
        _container = container;
    }

    /// <inheritdoc cref="IRulesBlobReader.FetchAsync(string, string, CancellationToken)" />
    public async Task<RulesBlobFetch> FetchAsync(string blobName, string? ifNoneMatch, CancellationToken ct)
    {
        var client = _container.GetBlobClient(blobName);

        BlobDownloadResult result;
        try
        {
            var options = new BlobDownloadOptions();
            if (!string.IsNullOrEmpty(ifNoneMatch))
            {
                options.Conditions = new BlobRequestConditions { IfNoneMatch = new ETag(ifNoneMatch) };
            }
            var response = await client.DownloadContentAsync(options, ct).ConfigureAwait(false);

            // The SDK returns a 304 as a response whose Value throws an internal exception type.
            if (response.GetRawResponse().Status == NotModifiedStatus)
            {
                return RulesBlobFetch.NotModified(ifNoneMatch);
            }
            result = response.Value;
        }
        catch (RequestFailedException ex) when (ex.Status == NotModifiedStatus)
        {
            return RulesBlobFetch.NotModified(ifNoneMatch);
        }
        catch (RequestFailedException ex)
        {
            return RulesBlobFetch.Error($"Blob '{blobName}' fetch failed: {ex.Status} {ex.ErrorCode}.");
        }
        catch (Exception ex)
        {
            return RulesBlobFetch.Error($"Blob '{blobName}' fetch failed: {ex.GetType().Name} {ex.Message}.");
        }

        var content = result.Content?.ToString() ?? string.Empty;
        var etag = result.Details.ETag.ToString();
        return RulesBlobFetch.Success(content, etag);
    }
}
