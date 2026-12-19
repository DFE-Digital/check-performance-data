using System.Security.Cryptography;
using DfE.CheckPerformanceData.Application.Notify;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DfE.CheckPerformanceData.Infrastructure.Notify;

/// <summary>
/// Whether this environment's configuration chooses the fake Notify client (<c>Notify:UseFake</c>),
/// resolved once at registration time and handed to NotifyRuntime as a plain value rather than
/// IConfiguration itself — IConfiguration is not guaranteed to be registered as a service (a
/// composition test that builds a bare ServiceCollection, rather than going through
/// WebApplication.CreateBuilder, has no reason to add it), whereas every other value this module
/// reads from configuration already flows in the same way, through IOptions&lt;T&gt; bound once at
/// registration.
/// </summary>
public sealed record NotifyUseFakeSetting(bool Value);
