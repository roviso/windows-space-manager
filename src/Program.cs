using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace SpaceManager;

static class App
{
    public static readonly string Version = typeof(App).Assembly.GetName().Version.ToString(3);
    public static readonly string Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
    public static readonly bool IsAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    public static readonly string StateDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinSpaceManager");
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static int Port = int.TryParse(Environment.GetEnvironmentVariable("SM_PORT"), out var p) ? p : 8796;
    static readonly object LogGate = new();

    public static void Log(string action, object details)
    {
        try
        {
            Directory.CreateDirectory(StateDir);
            var line = JsonSerializer.Serialize(new { ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), action, details }, Json);
            lock (LogGate) File.AppendAllText(Path.Combine(StateDir, "audit.jsonl"), line + "\n");
        }
        catch { }
    }
}

static class Program
{
    [DllImport("kernel32.dll")] static extern uint GetConsoleProcessList(uint[] list, uint count);
    [DllImport("kernel32.dll")] static extern bool FreeConsole();

    public static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && args[0] is "scan" or "audit" or "dupes") return Cli(args);

        bool noOpen = args.Contains("--no-open") || Environment.GetEnvironmentVariable("SM_NO_OPEN") == "1";
        bool wait = args.Contains("--wait");
        int pi = Array.IndexOf(args, "--port");
        if (pi >= 0 && pi + 1 < args.Length) App.Port = int.Parse(args[pi + 1]);

        // Double-clicked from Explorer: we own a fresh console window; hide it. Launched from a terminal: keep logging there.
        if (GetConsoleProcessList(new uint[2], 2) == 1) FreeConsole();

        // Relaunch-as-admin: the old instance is still releasing the port for a moment.
        for (int i = 0; wait && i < 80 && !PortFree(App.Port); i++) await Task.Delay(250);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(o => o.Listen(IPAddress.Loopback, App.Port));
        var app = builder.Build();
        Api.Map(app);

        string url = $"http://127.0.0.1:{App.Port}/";
        try { await app.StartAsync(); }
        catch (Exception e) when (e is Microsoft.AspNetCore.Connections.AddressInUseException or IOException)
        {
            Console.WriteLine($"Port {App.Port} busy: Space Manager is probably already running. Opening it.");
            if (!noOpen) OpenUi(url);
            return 0;
        }
        Console.WriteLine($"Windows Space Manager {App.Version} on {url}  (admin: {App.IsAdmin}, engine: {(App.IsAdmin ? "MFT turbo" : "parallel walk")})");
        App.Log("server_start", new { App.Port, App.IsAdmin });

        Audit.LoadCached();
        string sys = Path.GetPathRoot(Safety.Win);
        if (Scanner.CanUseMft(sys)) Job.Run("scan", "Index " + sys + " (MFT)", j => Scanner.Scan(sys, j).Meta());
        Job.Run("audit", "Audit known space hogs", j =>
        {
            while (Job.Busy("scan")) Thread.Sleep(100); // with an index the audit is instant
            return Audit.Run(j);
        });

        if (!noOpen) OpenUi(url);
        await app.WaitForShutdownAsync();
        return 0;
    }

    static bool PortFree(int port)
    {
        try { var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port); l.Start(); l.Stop(); return true; }
        catch { return false; }
    }

    /// <summary>Edge --app gives a chromeless native-feeling window; fall back to the default browser.</summary>
    public static void OpenUi(string url)
    {
        if (Environment.GetEnvironmentVariable("SM_BROWSER") != "default")
        {
            foreach (var pf in new[] { Safety.Pf86, Safety.Pf })
            {
                var edge = Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe");
                if (File.Exists(edge))
                {
                    try { Process.Start(edge, $"--app={url} --window-size=1480,960"); return; } catch { }
                }
            }
        }
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    static int Cli(string[] args)
    {
        var json = new JsonSerializerOptions(App.Json) { WriteIndented = true };
        var job = new Job { Kind = args[0] };
        if (args[0] == "audit")
        {
            Audit.Run(job);
            Console.WriteLine(JsonSerializer.Serialize(Audit.Last, json));
            return 0;
        }
        var path = Safety.Normalize(args.Length > 1 ? args[1] : Safety.Home);
        int top = args.SkipWhile(a => a != "--top").Skip(1).Select(int.Parse).FirstOrDefault(20);
        var idx = Scanner.Scan(path, job);
        if (args[0] == "dupes") { Console.WriteLine(JsonSerializer.Serialize(Dupes.Find(path, job), json)); return 0; }
        int id = idx.Find(path);
        dynamic ins = idx.Insights(id);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            index = idx.Meta(), path, size = idx.TAlloc[id], files = idx.TFiles[id],
            children = idx.Kids(id).OrderByDescending(c => idx.TAlloc[c]).Take(top).Select(c => new { name = idx.Name[c], size = idx.TAlloc[c], files = idx.TFiles[c], dir = idx.IsDir(c) }),
            topFiles = ((IEnumerable<object>)ins.topFiles).Take(top),
            types = ((IEnumerable<object>)ins.types).Take(15),
            devBloat = ((IEnumerable<object>)ins.devBloat).Take(top),
            ages = ins.ages,
        }, json));
        return 0;
    }
}

static class Api
{
    static async Task<JsonElement> Body(HttpContext c)
    {
        try { return await JsonSerializer.DeserializeAsync<JsonElement>(c.Request.Body); } catch { return default; }
    }
    static string S(this JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static bool B(this JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
    static string[] Arr(this JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array
        ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToArray() : Array.Empty<string>();
    static IResult Ok(object o) => Results.Json(o, App.Json);
    static IResult Bad(string msg, int code = 400) => Results.Json(new { error = msg }, App.Json, statusCode: code);

    public static void Map(WebApplication app)
    {
        // Localhost only (DNS-rebinding guard) + per-launch token on every POST (CSRF guard).
        app.Use(async (ctx, next) =>
        {
            var host = ctx.Request.Host.Host;
            if (host != "127.0.0.1" && host != "localhost") { ctx.Response.StatusCode = 403; return; }
            if (HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.Headers["X-SM-Token"] != App.Token)
            {
                ctx.Response.StatusCode = 403;
                await ctx.Response.WriteAsJsonAsync(new { error = "bad token" });
                return;
            }
            try { await next(); }
            catch (Exception e) when (!ctx.Response.HasStarted)
            {
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(new { error = e is Win32Exception or UnauthorizedAccessException ? "Access denied: " + e.Message : e.Message });
            }
        });

        var asm = Assembly.GetExecutingAssembly();
        app.Use((ctx, next) => { ctx.Response.Headers.CacheControl = "no-store"; return next(); });
        IResult Static(string name)
        {
            var s = asm.GetManifestResourceStream("www/" + name);
            if (s == null) return Results.NotFound();
            var type = Path.GetExtension(name) switch { ".js" => "text/javascript", ".css" => "text/css", ".svg" => "image/svg+xml", _ => "text/html" };
            return Results.Stream(s, type + "; charset=utf-8");
        }
        app.MapGet("/", () => Static("index.html"));
        app.MapGet("/{file}", (string file) => Static(file));

        app.MapGet("/api/config", () => Ok(new
        {
            token = App.Token, version = App.Version, admin = App.IsAdmin, home = Safety.Home, user = Environment.UserName,
            machine = Environment.MachineName, cores = Environment.ProcessorCount,
            quick = new[]
            {
                new { label = "Home", path = Safety.Home }, new { label = "Downloads", path = Safety.Downloads },
                new { label = "AppData", path = Safety.Home + @"\AppData" }, new { label = "Temp", path = Safety.Temp },
                new { label = "Program Files", path = Safety.Pf },
            },
        }));

        app.MapGet("/api/drives", () => Ok(DriveInfo.GetDrives().Where(d => d.IsReady).Select(d =>
        {
            var idx = Scanner.All().FirstOrDefault(i => i.Root.Equals(d.Name, StringComparison.OrdinalIgnoreCase));
            return new
            {
                name = d.Name, label = d.VolumeLabel, fs = d.DriveFormat, type = d.DriveType.ToString(), total = d.TotalSize, free = d.AvailableFreeSpace,
                mft = Scanner.CanUseMft(d.Name), index = idx?.Meta(),
            };
        })));

        app.MapGet("/api/list", (string path) =>
        {
            path = Safety.Normalize(path);
            var idx = Scanner.Covering(path);
            if (idx != null)
            {
                int id = idx.Find(path);
                var kids = idx.Kids(id).OrderByDescending(c => idx.TAlloc[c]).ToList();
                return Ok(new
                {
                    path, indexed = true, index = idx.Meta(), size = idx.TAlloc[id], logical = idx.TSize[id], files = idx.TFiles[id], isDir = idx.IsDir(id),
                    count = kids.Count,
                    entries = kids.Take(3000).Select(c => new
                    {
                        name = idx.Name[c], path = idx.PathOf(c), dir = idx.IsDir(c), size = idx.TAlloc[c], logical = idx.TSize[c], files = idx.TFiles[c],
                        mtime = idx.MTime[c], cloud = (idx.Flags[c] & VolIndex.CLOUD) != 0, risk = Safety.Assess(idx.PathOf(c)).level,
                    }),
                });
            }
            if (!Directory.Exists(path)) return Bad("Folder not found: " + path, 404);
            var opt = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
            var items = new DirectoryInfo(path).EnumerateFileSystemInfos("*", opt).Take(3000).Select(i => new
            {
                name = i.Name, path = i.FullName, dir = i is DirectoryInfo, size = i is FileInfo f ? f.Length : (long?)null, logical = i is FileInfo f2 ? f2.Length : (long?)null,
                files = i is FileInfo ? 1 : (int?)null, mtime = new DateTimeOffset(i.LastWriteTimeUtc).ToUnixTimeSeconds(), cloud = false, risk = Safety.Assess(i.FullName).level,
            }).OrderByDescending(x => x.size ?? -1).ToList();
            return Ok(new { path, indexed = false, index = (object)null, size = (long?)null, logical = (long?)null, files = (int?)null, isDir = true, count = items.Count, entries = items });
        });

        // Two levels deep for the nested treemap: top 40 children, each with its top 60.
        app.MapGet("/api/tree", (string path) =>
        {
            path = Safety.Normalize(path);
            var idx = Scanner.Covering(path);
            if (idx == null) return Ok(new { indexed = false });
            object Node(int v, int depth)
            {
                var kids = depth > 0 && idx.IsDir(v) ? idx.Kids(v).Where(c => idx.TAlloc[c] > 0).OrderByDescending(c => idx.TAlloc[c]).ToList() : null;
                int take = depth == 2 ? 40 : 60;
                return new
                {
                    name = idx.Name[v], path = idx.PathOf(v), dir = idx.IsDir(v), size = idx.TAlloc[v], files = idx.TFiles[v],
                    kids = kids?.Take(take).Select(c => Node(c, depth - 1)), rest = kids?.Skip(take).Sum(c => idx.TAlloc[c]) ?? 0,
                };
            }
            return Ok(Node(idx.Find(path), 2));
        });

        app.MapGet("/api/insights", (string path) =>
        {
            path = Safety.Normalize(path);
            var idx = Scanner.Covering(path);
            if (idx == null) return Ok(new { indexed = false });
            return Ok(idx.Insights(idx.Find(path)));
        });

        app.MapPost("/api/scan", async (HttpContext c) =>
        {
            var path = Safety.Normalize((await Body(c)).S("path"));
            if (!Directory.Exists(path)) return Bad("Not a folder: " + path);
            if (Job.Busy("scan")) return Bad("A scan is already running");
            var mft = Scanner.CanUseMft(path);
            var job = Job.Run("scan", mft ? "Index " + Path.GetPathRoot(path) + " (MFT)" : "Scan " + path, j => Scanner.Scan(path, j).Meta());
            return Ok(new { job = job.Id, engine = mft ? "mft" : "walk" });
        });

        app.MapGet("/api/dupes", (string path) => Ok(Dupes.Results.TryGetValue(Safety.Normalize(path), out var r) ? r : new { none = true }));
        app.MapPost("/api/dupes", async (HttpContext c) =>
        {
            var path = Safety.Normalize((await Body(c)).S("path"));
            if (Scanner.Covering(path) == null) return Bad("Scan this folder first");
            return Ok(new { job = Job.Run("dupes", "Find duplicates in " + path, j => Dupes.Find(path, j)).Id });
        });

        app.MapGet("/api/audit", () =>
        {
            var a = Audit.Last;
            if (a == null) return Ok(new { none = true });
            foreach (var c in a.Culprits) c.Action = Cleaners.Describe(c.Id);
            return Ok(a);
        });

        // Clean one culprit ({id}) or several ({ids}, the "clean all safe" button). Only ids from the server's catalogue are accepted.
        app.MapPost("/api/clean", async (HttpContext c) =>
        {
            var b = await Body(c);
            var ids = b.Arr("ids");
            if (ids.Length == 0 && b.S("id") is { } one) ids = [one];
            if (ids.Length == 0) return Bad("Nothing to clean");
            var defs = new List<CleanDef>();
            foreach (var id in ids)
            {
                if (!Cleaners.Defs.TryGetValue(id, out var d)) return Bad("Unknown cleanup: " + id);
                defs.Add(d);
            }
            if (ids.Length == 1 && defs[0].Open != null) return Ok(Cleaners.OpenTarget(ids[0]));
            if (defs.Any(d => d.Open != null || d.Recycle)) return Bad("Open the Recycle Bin view or the linked settings for that item");
            if (defs.Any(d => d.Admin) && !App.IsAdmin) return Bad("Needs administrator: use Relaunch as admin first");
            var word = defs.Select(d => d.Confirm).FirstOrDefault(w => w != null);
            if (word != null && (ids.Length > 1 || b.S("confirm") != word)) return Bad($"Type {word} to confirm");
            if (Job.Busy("clean")) return Bad("A cleanup is already running");
            var names = ids.Select(i => Audit.Defs.First(x => x.Id == i).Name).ToArray();
            var title = ids.Length == 1 ? "Clean " + names[0] : $"Clean {ids.Length} safe items";
            return Ok(new { job = Job.Run("clean", title, j => Cleaners.Run(ids, j)).Id });
        });
        app.MapPost("/api/audit/run", () => Job.Busy("audit") ? Bad("Audit already running") : Ok(new { job = Job.Run("audit", "Audit known space hogs", Audit.Run).Id }));

        app.MapGet("/api/recycle", () => Ok(RecycleBin.List()));
        app.MapPost("/api/recycle/restore", async (HttpContext c) => { var r = RecycleBin.Restore((await Body(c)).S("id")); RecycleBin.SyncAudit(); return Ok(new { restored = r }); });
        app.MapPost("/api/recycle/purge", async (HttpContext c) =>
        {
            var b = await Body(c);
            if (b.S("confirm") != "DELETE") return Bad("Type DELETE to confirm");
            RecycleBin.Purge(b.S("id"));
            RecycleBin.SyncAudit();
            return Ok(new { ok = true });
        });
        app.MapPost("/api/recycle/empty", async (HttpContext c) =>
        {
            if ((await Body(c)).S("confirm") != "EMPTY") return Bad("Type EMPTY to confirm");
            RecycleBin.Empty();
            RecycleBin.SyncAudit();
            return Ok(new { ok = true });
        });

        app.MapPost("/api/precheck", async (HttpContext c) =>
        {
            var b = await Body(c);
            var paths = b.Arr("paths").Select(Safety.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var items = paths.Select(p =>
            {
                var (level, reason) = Safety.Assess(p);
                var idx = Scanner.Covering(p);
                long? size = idx != null ? idx.TAlloc[idx.Find(p)] : File.Exists(p) ? new FileInfo(p).Length : null;
                return new { path = p, level, reason, size, exists = File.Exists(p) || Directory.Exists(p) };
            }).ToList();
            return Ok(new { items, confirm = Safety.ConfirmText(paths, b.B("permanent")), blocked = items.Count(i => i.level == "blocked") });
        });

        app.MapPost("/api/delete", async (HttpContext c) =>
        {
            var b = await Body(c);
            bool permanent = b.B("permanent");
            var paths = b.Arr("paths").Select(Safety.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length == 0) return Bad("Nothing selected");
            var need = Safety.ConfirmText(paths, permanent);
            if (need != null && b.S("confirm") != need) return Bad($"Type {need} to confirm");
            var job = Job.Run("delete", (permanent ? "Permanently delete " : "Recycle ") + paths.Length + " item(s)", j =>
            {
                j.Total = paths.Length;
                var failed = new List<object>();
                foreach (var p in paths)
                {
                    j.Cts.Token.ThrowIfCancellationRequested();
                    var (level, reason) = Safety.Assess(p);
                    if (level == "blocked") { failed.Add(new { path = p, error = reason }); j.Done++; continue; }
                    var idx = Scanner.Covering(p);
                    long size = idx != null ? idx.TAlloc[idx.Find(p)] : 0;
                    string err = null;
                    try
                    {
                        if (!permanent) { var (ok, e) = Native.Recycle(p); if (!ok) err = e; }
                        else if (Directory.Exists(p)) Directory.Delete(p, true);
                        else File.Delete(p);
                    }
                    catch (Exception e) { err = e.Message; }
                    if (err == null && (File.Exists(p) || Directory.Exists(p))) err = "Some files were in use and were skipped";
                    if (err == null) Scanner.ForgetPath(p); else failed.Add(new { path = p, error = err });
                    if (err == null) j.Bytes += size;
                    j.Done++;
                    App.Log(permanent ? "delete_permanent" : "recycle", new { path = p, size, level, error = err });
                }
                if (!permanent) RecycleBin.SyncAudit();
                if (failed.Count > 0 && failed.Count == paths.Length) throw new IOException(((dynamic)failed[0]).error);
                return new { failed };
            });
            return Ok(new { job = job.Id });
        });

        app.MapPost("/api/reveal", async (HttpContext c) =>
        {
            var p = Safety.Normalize((await Body(c)).S("path"));
            Process.Start("explorer.exe", File.Exists(p) ? $"/select,\"{p}\"" : $"\"{p}\"");
            return Ok(new { ok = true });
        });
        app.MapPost("/api/open-settings", async (HttpContext c) =>
        {
            var page = (await Body(c)).S("page");
            if (page is not ("storagesense" or "appsfeatures" or "recyclebin")) return Bad("Unknown page");
            Process.Start(new ProcessStartInfo(page == "recyclebin" ? "shell:RecycleBinFolder" : "ms-settings:" + page) { UseShellExecute = true });
            return Ok(new { ok = true });
        });
        app.MapPost("/api/uninstall", async (HttpContext c) => Ok(new { started = Audit.Uninstall((await Body(c)).S("key")) }));

        app.MapPost("/api/elevate", (IHostApplicationLifetime life) =>
        {
            if (App.IsAdmin) return Bad("Already running as administrator");
            try
            {
                Process.Start(new ProcessStartInfo(Environment.ProcessPath, $"--port {App.Port} --wait --no-open") { UseShellExecute = true, Verb = "runas" });
            }
            catch (Win32Exception) { return Bad("Administrator permission was declined"); }
            App.Log("elevate", new { });
            _ = Task.Delay(400).ContinueWith(_ => life.StopApplication());
            return Ok(new { ok = true });
        });

        app.MapGet("/api/jobs", () => Ok(Job.List().Select(j => j.ToDict())));
        app.MapGet("/api/job", (int id) => Job.Get(id) is { } j ? Ok(new { job = j.ToDict(), result = j.Status == "done" ? j.Result : null }) : Bad("No such job", 404));
        app.MapPost("/api/job/cancel", async (HttpContext c) =>
        {
            var b = await Body(c);
            var j = b.ValueKind == JsonValueKind.Object && b.TryGetProperty("id", out var v) && v.TryGetInt32(out var id) ? Job.Get(id) : null;
            j?.Cts.Cancel();
            return Ok(new { ok = j != null });
        });
    }
}
