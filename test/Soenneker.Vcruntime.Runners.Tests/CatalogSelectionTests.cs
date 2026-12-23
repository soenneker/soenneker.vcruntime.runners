using Soenneker.Utils.File;
using Soenneker.Utils.MemoryStream;
using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Soenneker.Vcruntime.Runners.Utils;

namespace Soenneker.Vcruntime.Runners.Tests;

public sealed class CatalogSelectionTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SelectsNewestRuntimeAndKeepsFirstEqualVersion(bool unicode)
    {
        using var config = new ConfigurationManager();
        config["Runner:ChannelUrl"] = "https://example.invalid/channel";
        using var client = new HttpClient(new CatalogHandler(unicode));
        var fileUtil = new FileUtil(NullLogger<FileUtil>.Instance, new MemoryStreamUtil());
        var runner = new FileOperationsUtil(client, config, NullLogger<FileOperationsUtil>.Instance, fileUtil);
        DirectoryInfo output = Directory.CreateTempSubdirectory("crt-selection-");
        try
        {
            await runner.Process(output.FullName);
            string runtime = Path.Combine(output.FullName, "win-x64", "vcruntime");
            await Assert.That(File.ReadAllText(Path.Combine(runtime, "SOURCE.txt"))).Contains("Version: 14.10");
            await Assert.That(File.ReadAllText(Path.Combine(runtime, "vcruntime140.dll"))).IsEqualTo("fixture");
        }
        finally
        {
            output.Delete(true);
        }
    }
}
