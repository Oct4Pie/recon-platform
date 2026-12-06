using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.ApplicationInsights;
using Recon.Core;

var host = new HostBuilder()
    .ConfigureFunctionsWorkerDefaults()
    .ConfigureLogging(logging => logging.AddFilter<ApplicationInsightsLoggerProvider>("Recon", LogLevel.Information))
    .ConfigureServices((context, services) =>
    {
        if (!string.IsNullOrEmpty(context.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
        {
            services.AddApplicationInsightsTelemetryWorkerService();
            services.ConfigureFunctionsApplicationInsights();
            services.Configure<ApplicationInsightsLoggerOptions>(options => options.TrackExceptionsAsExceptionTelemetry = false);
        }
        services.AddSingleton(_ => CloudClients.Bus(
            context.Configuration["Bus:Connection"], context.Configuration["Bus:Namespace"]));
    })
    .Build();

await host.RunAsync();
