using Serilog;
using Serilog.Formatting.Compact;
using DfE.CheckPerformanceData.Web.Startup;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console(new CompactJsonFormatter())
    .CreateBootstrapLogger();

try
{
    Log.Information("Starting application");

    var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(args);

    builder.UseCpdSerilog();

    builder.AddCpdWebHostServices();

    var app = builder.Build();

    await app.RunCpdStartupTasksAsync();

    app.UseCpdRequestPipeline();

    app.Run();
}
catch (System.Exception e)
{
    Log.Fatal(e, "Application terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();   
}
