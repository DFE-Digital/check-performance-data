using DfE.CheckPerformanceData.Infrastructure.Security;
using Microsoft.AspNetCore.Builder;

namespace DfE.CheckPerformanceData.Web.Startup;

public static class DataProtectionExtensions
{
    // The registration itself lives in Infrastructure so the worker host can share it —
    // see DataProtectionRegistration for why the ring has to be shared at all.
    public static WebApplicationBuilder AddCpdDataProtection(this WebApplicationBuilder builder)
    {
        builder.Services.AddCpdDataProtection(builder.Configuration);

        return builder;
    }
}
