using System.Text;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using DfE.CheckPerformanceData.Infrastructure.Ingress;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;

namespace DfE.CheckPerformanceData.IntegrationTests.Ingress;

[Collection(nameof(AzuriteCollection))]
public sealed class IngressWorkspaceTests(AzuriteFixture fixture)
{
    private readonly BlobServiceClient _service = new(fixture.ConnectionString);

    [Fact]
    public void Each_workspace_gets_its_own_private_container()
    {
        using IngressWorkspace first = new(_service);
        using IngressWorkspace second = new(_service);

        BlobContainerClient container = _service.GetBlobContainerClient(first.ContainerName);
        Assert.NotEqual(first.ContainerName, second.ContainerName);
        Assert.StartsWith(IngressWorkspace.ContainerPrefix, first.ContainerName, StringComparison.Ordinal);
        Assert.Equal(PublicAccessType.None, container.GetAccessPolicy().Value.BlobPublicAccess);
    }

    [Fact]
    public void A_written_blob_reads_back_and_its_name_is_random()
    {
        using IngressWorkspace workspace = new(_service);

        string name;
        using (IngressWorkspace.TempBlobWriter writer = workspace.CreateWriter())
        {
            name = writer.Name;
            writer.Write(Encoding.UTF8.GetBytes("hello"));
        }

        using StreamReader reader = new(workspace.OpenRead(name));
        Assert.Equal("hello", reader.ReadToEnd());
        Assert.Matches("^[0-9a-f]{32}\\.tmp$", name);
    }

    [Fact]
    public async Task A_blob_bigger_than_one_append_block_reads_back_whole()
    {
        using IngressWorkspace workspace = new(_service);
        byte[] data = new byte[(2 * 1024 * 1024) + 123];
        new Random(1).NextBytes(data);

        string name;
        await using (IngressWorkspace.TempBlobWriter writer = workspace.CreateWriter())
        {
            name = writer.Name;
            await writer.WriteAsync(data);
        }

        using MemoryStream read = new();
        using (Stream source = workspace.OpenRead(name))
        {
            await source.CopyToAsync(read);
        }

        Assert.Equal(data, read.ToArray());
    }

    [Fact]
    public void Delete_removes_one_blob()
    {
        using IngressWorkspace workspace = new(_service);
        string name;
        using (IngressWorkspace.TempBlobWriter writer = workspace.CreateWriter())
        {
            name = writer.Name;
            writer.WriteByte(1);
        }

        workspace.Delete(name);

        Assert.False(_service.GetBlobContainerClient(workspace.ContainerName).GetBlobClient(name).Exists().Value);
    }

    [Fact]
    public void Dispose_deletes_the_container_and_blocks_new_blobs()
    {
        IngressWorkspace workspace = new(_service);
        using (IngressWorkspace.TempBlobWriter writer = workspace.CreateWriter())
        {
            writer.WriteByte(1);
        }

        workspace.Dispose();
        workspace.Dispose();

        Assert.False(_service.GetBlobContainerClient(workspace.ContainerName).Exists().Value);
        Assert.Throws<ObjectDisposedException>(() => workspace.CreateWriter());
    }

    [Fact]
    public void Delete_stale_removes_old_containers_and_keeps_recent_ones()
    {
        using IngressWorkspace recent = new(_service);
        using IngressWorkspace old = new(_service);

        int deleted = IngressWorkspace.DeleteStale(_service, TimeSpan.FromDays(1), DateTimeOffset.UtcNow.AddDays(3));

        Assert.True(deleted >= 2);
        Assert.False(_service.GetBlobContainerClient(old.ContainerName).Exists().Value);

        // A cut-off in the past keeps a container that was just made.
        using IngressWorkspace fresh = new(_service);
        Assert.Equal(0, IngressWorkspace.DeleteStale(_service, TimeSpan.FromDays(1)));
        Assert.True(_service.GetBlobContainerClient(fresh.ContainerName).Exists().Value);
    }
}
