using AlertMM.Core;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

internal static class UpdateChecks
{
    public static int Run()
    {
        var version = new Version(2, 10, 0, 0);
        var update = new ReleaseUpdate(version, "Changes", new string('0', 64), new string('0', 64));
        if (version <= new Version(2, 9, 9, 9) ||
            update.Download != "https://github.com/Gunyash/AlertMM/releases/download/v2.10.0.0/AlertMM-2.10.0.0-x64.zip")
            throw new InvalidOperationException("Unexpected release URL");
        Reject(() => ReleaseUpdate.Verify("""{"Certificate":"AA=="}"""u8.ToArray()));
        Reject(() => update.VerifyAndExtract(new MemoryStream([1]), "unused"));
        return 3;
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (CryptographicException) { return; }
        throw new InvalidOperationException("Unauthenticated update accepted");
    }

    public static async Task VerifyReleaseAsync(string feed, string zip, bool online)
    {
        byte[] bytes = File.ReadAllBytes(feed);
        var release = ReleaseUpdate.Verify(bytes);
        if (Path.GetFileName(zip) != $"AlertMM-{release.Version}-x64.zip")
            throw new InvalidDataException("Wrong release version");
        var data = JsonNode.Parse(bytes)!;
        var payload = Convert.FromBase64String(data["Payload"]!.GetValue<string>());
        payload[0] ^= 1;
        data["Payload"] = Convert.ToBase64String(payload);
        Reject(() => ReleaseUpdate.Verify(System.Text.Encoding.UTF8.GetBytes(data.ToJsonString())));
        var dir = Directory.CreateTempSubdirectory("AlertMM.Verify-");
        try
        {
            var path = Path.Combine(dir.FullName, "AlertMM.msix");
            using var file = File.OpenRead(zip);
            release.VerifyAndExtract(file, path);
            File.Delete(path);
            if (online)
            {
                var found = await ReleaseUpdate.CheckAsync(new Version(0, 0, 0, 0), CancellationToken.None);
                if (found != release || await ReleaseUpdate.CheckAsync(release.Version, CancellationToken.None) != null)
                    throw new InvalidOperationException("GitHub does not return the expected version");
                await release.DownloadAsync(dir.FullName, CancellationToken.None);
            }
            Console.WriteLine($"Verified AlertMM {release.Version}, online={online}");
        }
        finally { dir.Delete(recursive: true); }
    }
}
