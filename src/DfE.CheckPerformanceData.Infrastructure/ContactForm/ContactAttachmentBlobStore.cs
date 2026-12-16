using Azure.Storage.Blobs;
using DfE.CheckPerformanceData.Application.ContactForm;

namespace DfE.CheckPerformanceData.Infrastructure.ContactForm;

/// <summary>
/// Keeps the files of each Contact us message in the <c>contact-attachments</c> container, at
/// <c>{submissionId}/{guid}</c>. The worker reads them to send a queued message. The admin
/// Contact us messages page downloads them. The blob name has no part of the user's file name,
/// because a file name can contain personal data.
/// </summary>
public sealed class ContactAttachmentBlobStore(BlobServiceClient blobServiceClient) : IContactAttachmentStore
{
    public const string ContainerName = "contact-attachments";

    public async Task<string> SaveAsync(Guid submissionId, byte[] content, CancellationToken cancellationToken)
    {
        var container = blobServiceClient.GetBlobContainerClient(ContainerName);
        await container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);

        var blobName = $"{submissionId}/{Guid.NewGuid()}";
        await container.GetBlobClient(blobName).UploadAsync(new BinaryData(content), overwrite: true, cancellationToken);
        return blobName;
    }

    public async Task<byte[]?> GetAsync(string blobName, CancellationToken cancellationToken)
    {
        var blob = blobServiceClient.GetBlobContainerClient(ContainerName).GetBlobClient(blobName);
        if (!await blob.ExistsAsync(cancellationToken))
            return null;

        var response = await blob.DownloadContentAsync(cancellationToken);
        return response.Value.Content.ToArray();
    }
}
