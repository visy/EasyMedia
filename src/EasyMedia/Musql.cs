using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EasyMedia;

/// <summary>
/// Client for a musql database served by musqld, spoken to over the Hrana (Turso/libSQL) HTTP
/// pipeline protocol. Holds the search index and the media probe cache.
/// </summary>
public sealed class Musql : IDisposable
{
    readonly HttpClient _http;
    readonly Uri _pipeline;
    Process? _server;

    Musql(string baseUrl, string? token, Process? server)
    {
        _server = server;
        _pipeline = new Uri(baseUrl.TrimEnd('/') + "/v2/pipeline");
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        if (!string.IsNullOrEmpty(token))
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    /// <summary>Connects to a server that is already running.</summary>
    public static Musql Connect(string baseUrl, string? token = null) => new(baseUrl, token, null);

    /// <summary>
    /// Starts musqld on a free loopback port with a one-off token and waits until it answers.
    /// Null when the program is missing or does not come up; callers then work without a database.
    /// </summary>
    public static Musql? Start(string musqldExe, string dbFile)
    {
        if (!File.Exists(musqldExe)) return null;
        try
        {
            // A copy left behind by a crash would still hold the database file.
            foreach (var old in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(musqldExe)))
            {
                try
                {
                    if (string.Equals(old.MainModule?.FileName, musqldExe, StringComparison.OrdinalIgnoreCase))
                    {
                        old.Kill();
                        old.WaitForExit(3000);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Not ours to touch.
                }
                finally
                {
                    old.Dispose();
                }
            }

            int port;
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
            }
            string token = Guid.NewGuid().ToString("N");

            var psi = new ProcessStartInfo(musqldExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(dbFile) ?? "",
            };
            foreach (var a in new[] { "-db", dbFile, "-listen", $"127.0.0.1:{port}", "-auth-token", token })
                psi.ArgumentList.Add(a);

            var server = Process.Start(psi);
            if (server is null) return null;

            var db = new Musql($"http://127.0.0.1:{port}", token, server);
            for (int i = 0; i < 50; i++)
            {
                if (server.HasExited) break;
                try
                {
                    db.Run(Array.Empty<Statement>());
                    return db;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or MusqlException)
                {
                    Thread.Sleep(100);
                }
            }
            Log.Write("musqld did not start answering");
            db.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or SocketException or InvalidOperationException)
        {
            Log.Write(ex);
            return null;
        }
    }

    public sealed record Statement(string Sql, params object?[] Args);

    /// <summary>Rows of one statement; each cell is a string, long, double or null.</summary>
    public List<object?[]> Query(string sql, params object?[] args) => Run(new[] { new Statement(sql, args) })[0];

    public void Execute(string sql, params object?[] args) => Run(new[] { new Statement(sql, args) });

    /// <summary>Runs the statements in one round trip inside a transaction.</summary>
    public void Transaction(IEnumerable<Statement> statements) =>
        Run(new[] { new Statement("BEGIN") }.Concat(statements).Append(new Statement("COMMIT")).ToList());

    /// <summary>One pipeline request: every statement in order on one connection, then close.</summary>
    public List<List<object?[]>> Run(IReadOnlyList<Statement> statements)
    {
        var requests = new JsonArray();
        foreach (var s in statements)
        {
            var args = new JsonArray();
            foreach (var a in s.Args) args.Add(Encode(a));
            requests.Add(new JsonObject
            {
                ["type"] = "execute",
                ["stmt"] = new JsonObject { ["sql"] = s.Sql, ["args"] = args, ["want_rows"] = true },
            });
        }
        requests.Add(new JsonObject { ["type"] = "close" });
        var body = new JsonObject { ["baton"] = null, ["requests"] = requests };

        using var msg = new HttpRequestMessage(HttpMethod.Post, _pipeline)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using var response = _http.Send(msg);
        using var reader = new StreamReader(response.Content.ReadAsStream(), Encoding.UTF8);
        string text = reader.ReadToEnd();
        if (!response.IsSuccessStatusCode)
            throw new MusqlException($"HTTP {(int)response.StatusCode}: {text}");

        using var doc = JsonDocument.Parse(text);
        var results = doc.RootElement.GetProperty("results");
        var all = new List<List<object?[]>>();
        int n = 0;
        foreach (var r in results.EnumerateArray())
        {
            if (r.GetProperty("type").GetString() == "error")
                throw new MusqlException(r.GetProperty("error").GetProperty("message").GetString() ?? "error");
            if (n++ >= statements.Count) break; // the trailing "close"

            var rows = new List<object?[]>();
            if (r.GetProperty("response").TryGetProperty("result", out var result)
                && result.TryGetProperty("rows", out var jsonRows))
            {
                foreach (var row in jsonRows.EnumerateArray())
                    rows.Add(row.EnumerateArray().Select(Decode).ToArray());
            }
            all.Add(rows);
        }
        return all;
    }

    static JsonObject Encode(object? value) => value switch
    {
        null => new JsonObject { ["type"] = "null" },
        string s => new JsonObject { ["type"] = "text", ["value"] = s },
        // Hrana carries integers as strings so 64-bit values survive JSON.
        long l => new JsonObject { ["type"] = "integer", ["value"] = l.ToString(CultureInfo.InvariantCulture) },
        int i => new JsonObject { ["type"] = "integer", ["value"] = i.ToString(CultureInfo.InvariantCulture) },
        double d => new JsonObject { ["type"] = "float", ["value"] = d },
        _ => throw new ArgumentException("unsupported SQL argument type " + value.GetType()),
    };

    static object? Decode(JsonElement cell) => cell.GetProperty("type").GetString() switch
    {
        "text" => cell.GetProperty("value").GetString(),
        "integer" => cell.GetProperty("value").ValueKind == JsonValueKind.String
            ? long.Parse(cell.GetProperty("value").GetString()!, CultureInfo.InvariantCulture)
            : cell.GetProperty("value").GetInt64(),
        "float" => cell.GetProperty("value").GetDouble(),
        _ => null,
    };

    public void Dispose()
    {
        _http.Dispose();
        var server = Interlocked.Exchange(ref _server, null);
        if (server is null) return;
        try
        {
            if (!server.HasExited) server.Kill();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
        server.Dispose();
    }
}

public sealed class MusqlException : Exception
{
    public MusqlException(string message) : base(message) { }
}

/// <summary>Tables in the musql database and the reads and writes the app makes against them.</summary>
public sealed class MusqlStore
{
    readonly Musql _db;

    public MusqlStore(Musql db)
    {
        _db = db;
        _db.Run(new[]
        {
            new Musql.Statement("DROP TABLE IF EXISTS items"), // layout before content fingerprints
            new Musql.Statement("CREATE TABLE IF NOT EXISTS files (path TEXT PRIMARY KEY, kind INTEGER, size INTEGER, mtime INTEGER, hay TEXT, hash TEXT)"),
            new Musql.Statement("CREATE TABLE IF NOT EXISTS media (key TEXT PRIMARY KEY, seconds REAL, subs TEXT, video TEXT)"),
        });
    }

    /// <summary>Null when the database cannot be used; the app then keeps everything in memory and JSON.</summary>
    public static MusqlStore? TryOpen(Musql? db)
    {
        if (db is null) return null;
        try
        {
            return new MusqlStore(db);
        }
        catch (Exception ex) when (ex is MusqlException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            Log.Write(ex);
            return null;
        }
    }

    const string Columns = "path, kind, size, mtime, hash";

    static IndexItem ToItem(object?[] row) =>
        LibraryIndex.Item((string)row[0]!, (EntryKind)(long)row[1]!, (long)row[2]!, (long)row[3]!, row[4] as string);

    public List<IndexItem> LoadItems() =>
        _db.Query($"SELECT {Columns} FROM files").Select(ToItem).ToList();

    /// <summary>Brings the stored index up to date with a scan: new and changed rows in, vanished paths out.</summary>
    public void ApplyItems(IReadOnlyList<IndexItem> changed, IReadOnlyList<string> removed)
    {
        foreach (var chunk in removed.Chunk(400))
            _db.Transaction(chunk.Select(p => new Musql.Statement("DELETE FROM files WHERE path = ?", p)));
        foreach (var chunk in changed.Chunk(400))
            _db.Transaction(chunk.Select(i => new Musql.Statement(
                "INSERT OR REPLACE INTO files (path, kind, size, mtime, hay, hash) VALUES (?, ?, ?, ?, ?, ?)",
                i.Path, (long)i.Kind, i.Size, i.MTicks, i.Hay, i.Hash)));
    }

    /// <summary>Items whose normalised name contains every word; ranking is done by the caller.</summary>
    public List<IndexItem> Search(IReadOnlyList<string> words, int limit)
    {
        if (words.Count == 0) return new();
        string where = string.Join(" AND ", words.Select(_ => "hay LIKE ? ESCAPE '\\'"));
        var args = words.Select(w => (object?)("%" + w.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%")).ToArray();
        return _db.Query($"SELECT {Columns} FROM files WHERE {where} LIMIT {limit}", args).Select(ToItem).ToList();
    }

    public Dictionary<string, MediaInfo> LoadMedia()
    {
        var map = new Dictionary<string, MediaInfo>();
        foreach (var r in _db.Query("SELECT key, seconds, subs, video FROM media"))
        {
            string subs = r[2] as string ?? "";
            double seconds = r[1] switch { double d => d, long l => l, _ => 0 };
            map[(string)r[0]!] = new MediaInfo(seconds,
                subs.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList(), r[3] as string);
        }
        return map;
    }

    public void SaveMedia(IEnumerable<KeyValuePair<string, MediaInfo>> entries)
    {
        foreach (var chunk in entries.Chunk(400))
            _db.Transaction(chunk.Select(e => new Musql.Statement(
                "INSERT OR REPLACE INTO media (key, seconds, subs, video) VALUES (?, ?, ?, ?)",
                e.Key, e.Value.Seconds, string.Join(",", e.Value.Subs), e.Value.Video)));
    }
}
