using Azure.Storage.Blobs;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Infrastructure.Security;

public static class DataProtectionRegistration
{
    // Shared across both hosts (see AddCpdDataProtection below) so the same purpose string
    // always derives the same keys, whichever process created them.
    public const string ApplicationName = "check-performance-data";

    // ASP.NET Core Data Protection key ring. Production runs multiple web replicas and both
    // hosts (web and worker), so the key ring MUST be shared across every one of them: the
    // OIDC 'state' and correlation cookie are protected when the user is redirected TO DfE
    // Sign-in and unprotected on the /auth/callback return, and anything either host protects
    // with a keyed purpose (such as a stored secret) must be readable by both. With the
    // default in-memory keys, or a per-host application name, each process disagrees with
    // every other one, so a callback that load-balances to a different pod fails with "Unable
    // to unprotect the message.State." and a value protected by one host can never be read by
    // the other. Persisting keys to the shared blob storage account (and pinning the
    // application name so every instance derives the same purpose strings) makes every
    // replica of both hosts agree. When no storage connection string is configured the
    // default in-memory provider is used (single-instance local dev), which is fine.
    public static IServiceCollection AddCpdDataProtection(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDataProtection()
            .SetApplicationName(ApplicationName);

        var dataProtectionConn = configuration.GetConnectionString("AzureStorage");
        if (!string.IsNullOrEmpty(dataProtectionConn))
        {
            var keyRingContainer = new BlobServiceClient(dataProtectionConn)
                .GetBlobContainerClient("data-protection-keys");
            var keysBlob = keyRingContainer.GetBlobClient("keys.xml");

            // Not keyRingContainer.CreateIfNotExists() here, followed by a plain
            // PersistKeysToAzureBlobStorage(keysBlob) — that runs the container-create
            // synchronously, the moment this method runs, which makes every graph-validating
            // composition test (and host startup itself) depend on Azure Storage being
            // reachable for a resource nothing has asked to read or write yet. Instead the
            // container is created lazily, on first actual use of the key ring (see
            // LazyContainerXmlRepository).
            services.Configure<KeyManagementOptions>(options =>
                options.XmlRepository = new LazyContainerXmlRepository(
                    keyRingContainer, BuildAzureBlobXmlRepository(keysBlob)));
        }

        return services;
    }

    // AzureBlobXmlRepository is internal to the Azure Data Protection package, so the only
    // supported way to obtain one is through the package's own PersistKeysToAzureBlobStorage
    // extension. Run against a throwaway collection, this builds the repository object with no
    // I/O of its own (BlobClient construction and the repository's constructor are both
    // in-memory) — it is never used to resolve IDataProtectionProvider, only to read back the
    // IXmlRepository the extension configured.
    private static IXmlRepository BuildAzureBlobXmlRepository(BlobClient keysBlob)
    {
        var probe = new ServiceCollection();
        probe.AddDataProtection().PersistKeysToAzureBlobStorage(keysBlob);
        using var provider = probe.BuildServiceProvider();

        return provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlRepository!;
    }
}
