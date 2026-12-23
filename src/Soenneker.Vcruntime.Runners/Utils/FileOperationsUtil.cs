using Soenneker.Utils.File.Abstract;
using System;
using System.Buffers;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Soenneker.Vcruntime.Runners.Utils.Abstract;

namespace Soenneker.Vcruntime.Runners.Utils;

public sealed class FileOperationsUtil(HttpClient client, IConfiguration configuration, ILogger<FileOperationsUtil> logger,
    IFileUtil fileUtil) : IFileOperationsUtil
{
    public async ValueTask Process(string outputDirectory, CancellationToken cancellationToken = default)
    {
        string channelUrl = configuration["Runner:ChannelUrl"] ?? "https://aka.ms/vs/17/release/channel";
        string catalogUrl;
        using (JsonDocument channel = JsonDocument.Parse(await client.GetStringAsync(channelUrl, cancellationToken)))
        {
            catalogUrl = channel.RootElement.GetProperty("channelItems"u8).EnumerateArray()
                .Single(item => item.GetProperty("id"u8).ValueEquals("Microsoft.VisualStudio.Manifests.VisualStudio"u8))
                .GetProperty("payloads"u8)[0].GetProperty("url"u8).GetString()!;
        }

        JsonElement package = await ReadPackage(catalogUrl, cancellationToken);
        if (package.ValueKind == JsonValueKind.Undefined)
            throw new InvalidDataException("The Microsoft catalog contains no Windows x64 CRT redistributable.");

        string version = package.GetProperty("version").GetString()!;
        JsonElement payload = package.GetProperty("payloads").EnumerateArray()
            .Single(item => item.GetProperty("fileName").GetString()!.EndsWith(".vsix", StringComparison.OrdinalIgnoreCase));
        byte[] bytes = await Download(payload, cancellationToken);
        string destination = Path.Combine(outputDirectory, "win-x64", "vcruntime");
        await fileUtil.CreateDirectory(destination, cancellationToken: cancellationToken);
        using var stream = new MemoryStream(bytes, writable: false);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        ZipArchiveEntry[] entries = archive.Entries.Where(entry => Regex.IsMatch(entry.FullName,
            @"^Contents/VC/Redist/MSVC/[^/]+/x64/Microsoft\.VC[0-9]+\.CRT/[^/]+\.dll$", RegexOptions.IgnoreCase)).ToArray();
        if (!entries.Any(entry => entry.Name.Equals("vcruntime140.dll", StringComparison.OrdinalIgnoreCase)) ||
            entries.Select(entry => entry.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Length)
            throw new InvalidDataException("The redistributable must contain vcruntime140.dll and unique retail CRT filenames.");

        foreach (ZipArchiveEntry entry in entries)
        {
            if (entry.Length == 0)
                throw new InvalidDataException($"The runtime DLL {entry.Name} is empty.");
            await using Stream source = entry.Open();
            await using FileStream target = fileUtil.OpenWrite(Path.Combine(destination, entry.Name));
            await source.CopyToAsync(target, cancellationToken);
        }

        await fileUtil.Write(Path.Combine(destination, "NOTICE.vcruntime.txt"),
            "Microsoft Visual C++ Runtime\nCopyright (c) Microsoft Corporation. All rights reserved.\n" +
            "Microsoft DLLs are distributed under Microsoft's terms, not the wrapper's MIT license.\n" +
            "License: https://visualstudio.microsoft.com/license-terms/vs2022-ga-diagnosticbuildtools/\n" +
            "Redistributable list: https://learn.microsoft.com/visualstudio/releases/2022/redistribution\n", cancellationToken: cancellationToken);
        await fileUtil.Write(Path.Combine(destination, "SOURCE.txt"),
            $"Version: {version}\nChannel: {channelUrl}\nPackage: {package.GetProperty("id").GetString()}\n" +
            $"Source: {payload.GetProperty("url").GetString()}\nSHA256: {payload.GetProperty("sha256").GetString()}\n", cancellationToken: cancellationToken);
        logger.LogInformation("Prepared {Count} Windows x64 CRT libraries, version {Version}, in {Destination}", entries.Length, version, destination);
    }

    private async Task<JsonElement> ReadPackage(string url, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();

        HttpContent content = response.Content;
        string? charset = content.Headers.ContentType?.CharSet;
        if ((string.IsNullOrEmpty(charset) || charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)) &&
            content.Headers.ContentLength is > 0 and <= int.MaxValue and var length)
        {
            // GetAsync has buffered the body. Keep only the selected package alive during the archive download.
            Stream stream = await content.ReadAsStreamAsync(cancellationToken);
            if (stream.CanSeek && stream.Length == length && stream.Position == 0)
            {
                byte[] rented = ArrayPool<byte>.Shared.Rent((int)length);
                try
                {
                    Memory<byte> bytes = rented.AsMemory(0, (int)length);
                    await stream.ReadExactlyAsync(bytes, cancellationToken);
                    if (Utf8.IsValid(bytes.Span))
                    {
                        int start = bytes.Span.StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
                        using JsonDocument document = JsonDocument.Parse(bytes[start..]);
                        return SelectPackage(document.RootElement);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
        }

        using JsonDocument fallback = JsonDocument.Parse(await content.ReadAsStringAsync(cancellationToken));
        return SelectPackage(fallback.RootElement);
    }

    private static JsonElement SelectPackage(JsonElement catalog)
    {
        JsonElement latest = default;
        Version? latestVersion = null;
        var pattern = new Regex(@"^Microsoft\.VC\.[0-9.]+\.CRT\.Redist\.X64\.base$", RegexOptions.IgnoreCase);
        Span<char> buffer = stackalloc char[256];

        foreach (JsonElement item in catalog.GetProperty("packages"u8).EnumerateArray())
        {
            JsonElement id = item.GetProperty("id"u8);
            ReadOnlySpan<byte> raw = JsonMarshal.GetRawUtf8Value(id);
            // The shortest possible match includes one version digit and both JSON quotes.
            if (id.ValueKind == JsonValueKind.String && raw.Length < "Microsoft.VC.0.CRT.Redist.X64.base"u8.Length + 2)
                continue;

            if (id.ValueKind == JsonValueKind.String && raw.Length <= buffer.Length)
            {
                var reader = new Utf8JsonReader(raw);
                reader.Read();
                int length = reader.CopyString(buffer);
                if (!pattern.IsMatch(buffer[..length]))
                    continue;
            }
            else if (!pattern.IsMatch(id.GetString()!))
                continue;

            Version version = Version.Parse(item.GetProperty("version"u8).GetString()!);
            if (latestVersion is null || version > latestVersion)
            {
                latestVersion = version;
                latest = item;
            }
        }

        return latest.ValueKind == JsonValueKind.Undefined ? default : latest.Clone();
    }

    private async Task<byte[]> Download(JsonElement payload, CancellationToken cancellationToken)
    {
        string url = payload.GetProperty("url").GetString()!;
        string expected = payload.GetProperty("sha256").GetString()!;
        byte[] bytes = await client.GetByteArrayAsync(url, cancellationToken);
        if (!Convert.ToHexStringLower(SHA256.HashData(bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Microsoft payload checksum mismatch: {payload.GetProperty("fileName").GetString()}");
        return bytes;
    }
}
