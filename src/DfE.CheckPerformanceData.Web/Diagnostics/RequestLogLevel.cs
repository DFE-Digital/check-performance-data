using Microsoft.AspNetCore.Http;
using Serilog.Events;

namespace DfE.CheckPerformanceData.Web.Diagnostics;

public static class RequestLogLevel
{
    private const int ClientErrorStatus = 400;
    private const int ServerErrorStatus = 500;

    public static LogEventLevel For(HttpContext httpContext, Exception? exception, RequestLogOptions options)
    {
        var status = httpContext.Response.StatusCode;
        if (exception is not null || status >= ServerErrorStatus) return LogEventLevel.Error;
        if (!IsQuiet(httpContext.Request.Path, options)) return LogEventLevel.Information;

        return status >= ClientErrorStatus ? LogEventLevel.Information : options.QuietLevel;
    }

    private static bool IsQuiet(PathString path, RequestLogOptions options)
    {
        foreach (var prefix in options.QuietPathPrefixes)
        {
            if (path.StartsWithSegments(new PathString(prefix), StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }
}
