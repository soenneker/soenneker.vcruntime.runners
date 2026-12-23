using Soenneker.Utils.Directory.Abstract;
using Soenneker.Utils.File.Abstract;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Soenneker.Managers.Runners.Abstract;
using Soenneker.Vcruntime.Runners.Utils.Abstract;

namespace Soenneker.Vcruntime.Runners;

public sealed class ConsoleHostedService(IFileOperationsUtil files, IRunnersManager runners, IConfiguration configuration,
    IHostApplicationLifetime lifetime, ILogger<ConsoleHostedService> logger,
    IFileUtil fileUtil, IDirectoryUtil directoryUtil) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string stage = await directoryUtil.CreateTempDirectory(stoppingToken);
        try
        {
            await files.Process(stage, stoppingToken);
            string? output = configuration["Runner:OutputDirectory"];
            if (!string.IsNullOrWhiteSpace(output))
            {
                string outputDirectory = Path.GetFullPath(output);
                foreach (string file in await directoryUtil.GetFilesByExtension(stage, "", true, stoppingToken))
                {
                    stoppingToken.ThrowIfCancellationRequested();
                    string destination = Path.Combine(outputDirectory, Path.GetRelativePath(stage, file));
                    await directoryUtil.Create(Path.GetDirectoryName(destination)!, cancellationToken: stoppingToken);
                    await fileUtil.Copy(file, destination, cancellationToken: stoppingToken);
                }
                logger.LogInformation("Saved the Windows x64 runtime to {OutputDirectory}", outputDirectory);
            }
            else
            {
                string relativePath = Path.Combine("win-x64", "vcruntime");
                await runners.PushIfChangesNeededForDirectory(relativePath, Path.Combine(stage, relativePath), "Soenneker.Vcruntime.Library",
                    "https://github.com/soenneker/soenneker.vcruntime.library", cancellationToken: stoppingToken);
            }
            Environment.ExitCode = 0;
        }
        catch (Exception exception)
        {
            Environment.ExitCode = 1;
            logger.LogError(exception, "Could not update the Visual C++ runtime");
        }
        finally
        {
            try { await directoryUtil.Delete(stage); }
            finally { lifetime.StopApplication(); }
        }
    }
}

