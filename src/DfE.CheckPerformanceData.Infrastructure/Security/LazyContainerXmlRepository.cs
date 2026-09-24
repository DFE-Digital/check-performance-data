using System.Xml.Linq;
using Azure.Storage.Blobs;
using Microsoft.AspNetCore.DataProtection.Repositories;

namespace DfE.CheckPerformanceData.Infrastructure.Security;

// Wraps the real blob-backed repository so the "data-protection-keys" container is created on
// first actual use of the key ring rather than the moment a host registers Data Protection.
// AddCpdDataProtection runs during service registration, before the host — or, in a
// composition test, the whole DI graph — is even built, so an eager container-create there
// would make every graph-validating test (and host startup itself) depend on Azure Storage
// being reachable for a resource nothing has asked to read or write yet.
internal sealed class LazyContainerXmlRepository(BlobContainerClient container, IXmlRepository inner)
    : IXmlRepository
{
    private int _containerEnsured;

    public IReadOnlyCollection<XElement> GetAllElements()
    {
        EnsureContainerExists();
        return inner.GetAllElements();
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        EnsureContainerExists();
        inner.StoreElement(element, friendlyName);
    }

    // Once created, a container is never removed by this application, so a single successful
    // call is enough for the lifetime of the process; Interlocked.Exchange keeps two racing
    // callers from both dispatching the request.
    private void EnsureContainerExists()
    {
        if (Interlocked.Exchange(ref _containerEnsured, 1) == 0)
        {
            container.CreateIfNotExists();
        }
    }
}
