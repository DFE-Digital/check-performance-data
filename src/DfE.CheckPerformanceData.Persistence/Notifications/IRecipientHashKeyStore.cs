using System.Security.Cryptography;
using DfE.CheckPerformance.Persistence.Entities;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DfE.CheckPerformanceData.Persistence.Notifications;

/// <summary>A source of the recipient-hash key, kept separate from RecipientHashKeyStore's
/// concrete implementation only so a consumer like HmacRecipientHasher can be unit-tested against
/// a substitute rather than a real database.</summary>
public interface IRecipientHashKeyStore
{
    Task<byte[]> GetAsync(CancellationToken cancellationToken);
}
