using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;
using AlertMM.Core;

namespace AlertMM;

internal sealed record BrowserToastPayload(string Title, string Body, string Attribution);

internal static class BrowserToastStore
{
    private const string SqliteLibrary = "winsqlite3.dll";
    private const int ReadOnly = 0x00000001;
    private const int Ok = 0;
    private const int Row = 100;
    private const int Done = 101;
    private const int MaxPayloadBytes = 64 * 1024;
    private const uint NoPackageRedirection = 0x00010000;
    private static readonly Guid LocalAppDataFolder = new("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
    private static readonly TimeSpan ArrivalTolerance = TimeSpan.FromSeconds(5);

    private const string Query = """
        SELECT n.Payload, h.PrimaryId
        FROM Notification AS n
        JOIN NotificationHandler AS h ON h.RecordId = n.HandlerId
        WHERE n.Id = ?1 AND h.PrimaryId = ?2 COLLATE NOCASE AND n.Type = 'toast'
          AND n.ArrivalTime BETWEEN ?3 AND ?4
        LIMIT 2
        """;
    private static readonly string EdgeParentQuery = Query.Replace("h.PrimaryId = ?2 COLLATE NOCASE",
        "(h.PrimaryId = ?2 COLLATE NOCASE OR h.ParentId = ?2 COLLATE NOCASE)", StringComparison.Ordinal);

    // Windows' listener can omit <text placement="attribution"> even when the shell
    // displays it. Query only the exact live toast already delivered by that listener.
    public static BrowserToastPayload? Read(uint id, string appId, DateTimeOffset createdAt, string? title,
        WebNotificationBrowser? browser = null)
    {
        if (appId.Length == 0) return null;
        int result = SHGetKnownFolderPath(LocalAppDataFolder, NoPackageRedirection, IntPtr.Zero, out var folder);
        try
        {
            if (result < 0 || Marshal.PtrToStringUni(folder) is not { Length: > 0 } localAppData) return null;
            string path = Path.Combine(localAppData, "Microsoft", "Windows", "Notifications", "wpndatabase.db");
            return Read(path, id, appId, createdAt, title, browser);
        }
        finally
        {
            Marshal.FreeCoTaskMem(folder);
        }
    }

    internal static BrowserToastPayload? Read(string path, uint id, string appId, DateTimeOffset createdAt, string? title,
        WebNotificationBrowser? browser = null)
    {
        if (!File.Exists(path)) return null;
        int result = sqlite3_open_v2(path, out var database, ReadOnly, IntPtr.Zero);
        try
        {
            Check(result);
            bool isEdge = browser == WebNotificationBrowser.Edge || MonitorConfig.GetBrowser(appId, string.Empty) == WebNotificationBrowser.Edge;
            // WinRT can report Edge itself while the store records its site-specific child handler.
            bool edgeParent = isEdge && appId.Equals(MonitorConfig.EdgeWebNotificationPrefix + "App", StringComparison.OrdinalIgnoreCase);
            nint statement = 0;
            if (!edgeParent || sqlite3_prepare_v2(database, EdgeParentQuery, -1, out statement, IntPtr.Zero) != Ok)
                Check(sqlite3_prepare_v2(database, Query, -1, out statement, IntPtr.Zero));
            try
            {
                long timestamp = createdAt.ToFileTime();
                Check(sqlite3_bind_int64(statement, 1, id));
                Check(sqlite3_bind_text(statement, 2, appId, -1, new IntPtr(-1)));
                Check(sqlite3_bind_int64(statement, 3, timestamp - ArrivalTolerance.Ticks));
                Check(sqlite3_bind_int64(statement, 4, timestamp + ArrivalTolerance.Ticks));

                result = sqlite3_step(statement);
                if (result == Done) return null;
                if (result != Row) throw ReadFailure(result);
                IntPtr pointer = sqlite3_column_blob(statement, 0);
                int size = sqlite3_column_bytes(statement, 0);
                if (pointer == IntPtr.Zero || size is <= 0 or > MaxPayloadBytes) return null;

                byte[] xml = new byte[size];
                Marshal.Copy(pointer, xml, 0, size);
                string storedAppId = Marshal.PtrToStringUTF8(sqlite3_column_text(statement, 1)) ?? string.Empty;
                string? siteHost = isEdge ? MonitorConfig.GetEdgeSiteHost(storedAppId) : null;
                if (!storedAppId.Equals(appId, StringComparison.OrdinalIgnoreCase) && siteHost is null) return null;
                result = sqlite3_step(statement);
                if (result == Row) return null;
                if (result != Done) throw ReadFailure(result);
                return Parse(xml, title, isEdge, siteHost,
                    isEdge && MonitorConfig.GetBrowser(storedAppId, string.Empty) == WebNotificationBrowser.Edge &&
                    !storedAppId.Contains("._crx_", StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                sqlite3_finalize(statement);
            }
        }
        finally
        {
            if (database != IntPtr.Zero) sqlite3_close(database);
        }
    }

    private static BrowserToastPayload? Parse(byte[] xml, string? projectedTitle, bool isEdge, string? siteHost, bool isEdgeBrowserApp)
    {
        using var stream = new MemoryStream(xml, writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxPayloadBytes
        });
        var root = XDocument.Load(reader).Root;
        if (root?.Name != "toast") return null;

        string? edgeOrigin = siteHost ?? (isEdge ? ReadChromiumLaunchHost((string?)root.Attribute("launch")) : null);
        var headers = isEdgeBrowserApp ? root.Elements("header").Take(2).ToArray() : [];
        string? edgeHeader = headers is [var header] && !string.IsNullOrWhiteSpace((string?)header.Attribute("id"))
            ? (string?)header.Attribute("title") : null;

        foreach (var binding in root.Elements("visual").Elements("binding"))
        {
            var text = binding.Elements("text").ToArray();
            var origin = text.Where(element => (string?)element.Attribute("placement") == "attribution").ToArray();
            var content = text.Where(element => element.Attribute("placement") is null).ToArray();
            if (origin.Length > 1 || content.Length != 2) continue;

            string title = content[0].Value;
            if (!string.IsNullOrEmpty(projectedTitle) && title.Trim() != projectedTitle.Trim()) continue;
            string? attribution = origin.SingleOrDefault()?.Value.Trim();
            // A real origin in the launch metadata takes precedence over display labels.
            if (edgeOrigin is not null) attribution = edgeOrigin;
            else if (edgeHeader is not null && (string.IsNullOrWhiteSpace(attribution) ||
                attribution is "via Microsoft Edge" or "через Microsoft Edge")) attribution = edgeHeader;
            if (!string.IsNullOrWhiteSpace(attribution)) return new BrowserToastPayload(title, content[1].Value, attribution);
        }

        return null;
    }

    private static string? ReadChromiumLaunchHost(string? launch)
    {
        // Chromium serializes the origin before the notification ID, which may itself contain pipes.
        var fields = launch?.Split('|', 7);
        if (fields is not ["0", "0" or "1", _, _, "0" or "1", var origin, { Length: > 0 }] ||
            !Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return null;

        return uri.IdnHost;
    }

    private static void Check(int result)
    {
        if (result != Ok) throw ReadFailure(result);
    }

    private static IOException ReadFailure(int result) =>
        new($"Windows notification store is unavailable (SQLite {result}).");

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid folderId, uint flags, IntPtr token, out IntPtr path);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
        out IntPtr database, int flags, IntPtr vfs);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr database, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
        int length, out IntPtr statement, IntPtr tail);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_int64(IntPtr statement, int position, long value);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_text(IntPtr statement, int position,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int length, IntPtr destructor);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr statement);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_blob(IntPtr statement, int column);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(IntPtr statement, int column);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr statement);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr database);
}
