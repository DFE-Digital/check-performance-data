using Azure.Storage.Blobs;
using DfE.CheckPerformanceData.Infrastructure.Security;
using DfE.CheckPerformanceData.IntegrationTests.Fixtures;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DfE.CheckPerformanceData.IntegrationTests.Infrastructure.Security;

// AddCpdDataProtection defers creating the "data-protection-keys" blob container until the key
// ring is actually read from or written to (see LazyContainerXmlRepository) — these tests need
// a reachable endpoint to prove both halves of that: nothing is created at registration time,
// and the container genuinely exists once a protector is used.
[Collection(nameof(AzuriteCollection))]
public sealed class DataProtectionRegistrationStorageTests(AzuriteFixture fixture)
{
    [Fact]
    public void Registering_DoesNotCreateTheContainer()
    {
        var services = BuildServices();
        using var provider = services.BuildServiceProvider();

        // Resolving the provider (and, with it, every default-registered Data Protection
        // singleton) must not have touched storage — only actually protecting or unprotecting
        // something should.
        var blobs = new BlobServiceClient(fixture.ConnectionString);
        Assert.False(blobs.GetBlobContainerClient("data-protection-keys").Exists());
    }

    [Fact]
    public void FirstProtect_CreatesTheContainerAndPersistsToIt()
    {
        var services = BuildServices();
        using var provider = services.BuildServiceProvider();

        var protector = provider.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("DfE.CheckPerformanceData.Tests.LazyContainer");
        var protectedPayload = protector.Protect("hello");

        var blobs = new BlobServiceClient(fixture.ConnectionString);
        var container = blobs.GetBlobContainerClient("data-protection-keys");
        Assert.True(container.Exists());
        Assert.True(container.GetBlobClient("keys.xml").Exists());

        Assert.Equal("hello", protector.Unprotect(protectedPayload));
    }

    private ServiceCollection BuildServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:AzureStorage"] = fixture.ConnectionString
            })
            .Build();

        services.AddCpdDataProtection(configuration);

        return services;
    }
}
