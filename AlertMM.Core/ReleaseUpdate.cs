using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Xml.Linq;

namespace AlertMM.Core;

public sealed record ReleaseUpdate(Version Version, string Notes, string ZipSha256, string PackageSha256)
{
    private const string Releases = "https://github.com/Gunyash/AlertMM/releases/";
    public const string Feed = Releases + "latest/download/alertmm-update.json";
    public const string Signer = "1C85BBF815D81A86BE3FB95926AD1F5BBE98AAB32DD0B7B43290D5A315FFC410";
    public string Download => $"{Releases}download/v{Version}/AlertMM-{Version}-x64.zip";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(20) };

    public static ReleaseUpdate Verify(byte[] envelope)
    {
        using var doc = JsonDocument.Parse(envelope);
        var root = doc.RootElement;
        var der = root.GetProperty("Certificate").GetBytesFromBase64();
        if (Convert.ToHexString(SHA256.HashData(der)) != Signer) throw new CryptographicException();
        using var cert = X509CertificateLoader.LoadCertificate(der);
        using var key = cert.GetRSAPublicKey();
        var payload = root.GetProperty("Payload").GetBytesFromBase64();
        var signature = root.GetProperty("Signature").GetBytesFromBase64();
        if (key is null || !key.VerifyData(payload, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new CryptographicException();
        var update = JsonSerializer.Deserialize<ReleaseUpdate>(payload);
        if (update?.Version is not { Revision: >= 0 } || string.IsNullOrWhiteSpace(update.Notes)
            || update.ZipSha256?.Length != 64 || update.PackageSha256?.Length != 64)
            throw new InvalidDataException();
        return update;
    }

    public static async Task<ReleaseUpdate?> CheckAsync(Version current, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var buffer = new MemoryStream();
        await FetchAsync(Feed, buffer, 64 * 1024, timeout.Token);
        var latest = Verify(buffer.ToArray());
        return latest.Version > current ? latest : null;
    }

    private static async Task FetchAsync(string url, Stream output, int limit, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("AlertMM-Windows/1.0");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException();
        await using var input = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer, token)) > 0)
        {
            limit -= read;
            if (limit < 0) throw new InvalidDataException();
            await output.WriteAsync(buffer.AsMemory(0, read), token);
        }
    }

    public async Task DownloadAsync(string folder, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(20));
        await using var zip = new FileStream(Path.Combine(folder, "update.zip"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await FetchAsync(Download, zip, 256 * 1024 * 1024, timeout.Token);
        zip.Position = 0;
        VerifyAndExtract(zip, Path.Combine(folder, "AlertMM.msix"));
    }

    public void VerifyAndExtract(Stream input, string destination)
    {
        // Authenticate the complete archive before parsing it. Never execute scripts from a download.
        if (Convert.ToHexString(SHA256.HashData(input)) != ZipSha256) throw new CryptographicException();
        input.Position = 0;
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var entry = zip.GetEntry("AlertMM.msix");
        if (entry is null || entry.Length is <= 0 or > 256 * 1024 * 1024) throw new InvalidDataException();
        using var package = new FileStream(destination, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using (var source = entry.Open()) source.CopyTo(package);
        package.Position = 0;
        if (Convert.ToHexString(SHA256.HashData(package)) != PackageSha256) throw new CryptographicException();
        package.Position = 0;
        using var msix = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        using var manifest = msix.GetEntry("AppxManifest.xml")?.Open() ?? throw new InvalidDataException();
        var root = XElement.Load(manifest);
        var id = root.Element(root.Name.Namespace + "Identity");
        if (msix.GetEntry("AppxSignature.p7x") is null ||
            (string?)id?.Attribute("Name") != "AlertMM.MattermostMonitor" ||
            (string?)id.Attribute("Publisher") != "CN=AlertMM" ||
            (string?)id.Attribute("ProcessorArchitecture") != "x64" ||
            (string?)id.Attribute("Version") != Version.ToString())
            throw new InvalidDataException();
    }
}
