using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.Vcruntime.Runners.Tests;

internal sealed class CatalogHandler : HttpMessageHandler
{
    private readonly byte[] _archive;

    private readonly System.Text.Encoding _encoding;

    public CatalogHandler(bool unicode)
    {
        _encoding = unicode ? System.Text.Encoding.Unicode : System.Text.Encoding.UTF8;
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (Stream entry = zip.CreateEntry("Contents/VC/Redist/MSVC/14/x64/Microsoft.VC143.CRT/vcruntime140.dll").Open())
            entry.Write("fixture"u8);
        _archive = stream.ToArray();
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpContent content = request.RequestUri!.AbsolutePath switch
        {
            "/channel" => new StringContent("""
                {"channelItems":[{"id":"Microsoft.VisualStudio.Manifests.VisualStudio","payloads":[{"url":"https://example.invalid/catalog"}]}]}
                """, _encoding),
            "/catalog" => new StringContent($$$"""
                {"packages":[
                  {"id":"Microsoft.VC.14.CRT.Redist.X86.base","version":"99.0"},
                  {"id":"Microsoft.VC.14.CRT.Redist.X64.base","version":"14.9"},
                  {"id":"Microsoft.VC.14.CRT.Redist.X64.b\u0061se","version":"14.10","payloads":[
                    {"url":"https://example.invalid/runtime","fileName":"runtime.vsix","sha256":"{{{Convert.ToHexString(SHA256.HashData(_archive))}}}"}
                  ]},
                  {"id":"Microsoft.VC.14.CRT.Redist.X64.base","version":"14.10"}
                ]}
                """, _encoding),
            "/runtime" => new ByteArrayContent(_archive),
            _ => throw new InvalidOperationException("Unexpected fixture URL.")
        };
        return Task.FromResult(new HttpResponseMessage { Content = content });
    }
}
