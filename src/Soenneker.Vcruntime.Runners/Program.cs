using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Hosting;
using Serilog;
using Soenneker.Enums.DeployEnvironment;
using Soenneker.Extensions.LoggerConfiguration;
using Soenneker.Extensions.ValueTask;
using Soenneker.Runners.Hosting;

namespace Soenneker.Vcruntime.Runners;

public sealed class Program
{
    private static string? _environment;

    public static async Task Main(string[] args)
    {
        _environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");

        if (string.IsNullOrWhiteSpace(_environment))
            throw new Exception("ASPNETCORE_ENVIRONMENT is not set");

        await RunnerHost.Run(token => CreateHostBuilder(args).RunConsoleAsync(token));
    }

    /// <summary>
    /// Used for WebApplicationFactory, cannot delete, cannot change access, cannot change number of parameters.
    /// </summary>
    public static IHostBuilder CreateHostBuilder(string[] args)
    {
        DeployEnvironment envEnum = DeployEnvironment.FromName(_environment ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production");

        LoggerConfigurationExtension.BuildBootstrapLoggerAndSetGloballySync(envEnum);

        IHostBuilder? host = Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((hostingContext, builder) =>
            {
                // Keep environment overrides last without loading the process environment twice.
                var sources = builder.Sources;
                for (int i = sources.Count - 1; i >= 0; i--)
                {
                    if (sources[i] is not EnvironmentVariablesConfigurationSource { Prefix: null or "" } environment)
                        continue;

                    if (i != sources.Count - 1)
                    {
                        sources.RemoveAt(i);
                        sources.Add(environment);
                    }

                    break;
                }

                builder.SetBasePath(hostingContext.HostingEnvironment.ContentRootPath);
            })
            .UseSerilog()
            .ConfigureServices((_, services) => { Startup.ConfigureServices(services); });

        return host;
    }
}

