using AlertMM;

internal static class ProxyChecks
{
    public static int Run()
    {
        var temp = Directory.CreateTempSubdirectory("AlertMM.Proxy-");
        try
        {
            int count = 0;
            var folder = temp.CreateSubdirectory("TgWsProxy");
            string path = Path.Combine(folder.FullName, "config.json");
            void Check(string? json, string? expected = null)
            {
                if (json is not null) File.WriteAllText(path, json);
                count++;
                if (TgWsProxy.ReadLink(temp.FullName) != expected)
                    throw new InvalidOperationException($"Unexpected tg-ws-proxy import result in case {count}");
            }

            var secret = new string('a', 32);
            string valid = $$"""{"host":"127.0.0.1","port":1443,"secret":"{{secret}}"}""";
            string link = $"tg://proxy?server=127.0.0.1&port=1443&secret=dd{secret}";
            Check(null);
            Check(valid, link);
            Check(valid.Replace("127.0.0.1", "0.0.0.0"), link);
            Check(valid.Replace("127.0.0.1", "example.org"));
            Check(valid.Replace("127.0.0.1", "192.0.2.1"));
            Check(valid.Replace("1443", "0"));
            Check(valid.Replace("1443", "65536"));
            Check(valid.Replace(secret, new string('z', 32)));
            Check(valid.Replace("1443", "443,\"port\":1443"));
            Check(valid[..^1]);
            Check(valid + new string(' ', 65536));
            return count;
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
