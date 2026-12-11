using System.Diagnostics;
using System.Text;
using static SpaceManager.Safety;

namespace SpaceManager;

/// <summary>One cleanup step: run Cmd when Tool is on PATH (Tool null = built into Windows), otherwise empty the Empty folder.</summary>
record Step(string Cmd, string Tool, string Empty, string Pattern = null);

/// <summary>
/// What the Clean button does for a culprit. Exactly one of: Steps (clean), Open (settings page / app), Recycle (empty bin).
/// Confirm = a word the user must type (anything beyond regenerable caches).
/// </summary>
record CleanDef(string Label, Step[] Steps, bool Admin = false, string Confirm = null, string Note = null, string Open = null, bool Recycle = false);

record StepView(string Type, string Text, string Why);

/// <summary>
/// Server-side catalogue of cleanups. The browser only ever sends a culprit id; commands and folders
/// come from this table, so the dashboard cannot be used to run arbitrary commands or delete arbitrary paths.
/// </summary>
static class Cleaners
{
    static Step E(string path, string pattern = null) => new(null, null, path, pattern);
    static Step R(string cmd, string tool = null, string fallback = null) => new(cmd, tool, fallback);
    static readonly string OneDrive = Environment.GetEnvironmentVariable("OneDrive") is { Length: > 0 } od ? od : Home + @"\OneDrive";
    const string CloseFirst = "Close the app first: files it has open are skipped.";

    public static readonly Dictionary<string, CleanDef> Defs = new()
    {
        ["user_temp"] = new("Empty Temp", [E(Temp)], Note: "Deletes everything inside your Temp folder. Files in use are skipped."),
        ["win_temp"] = new("Empty", [E(Win + @"\Temp")], Admin: true, Note: "Deletes everything inside C:\\Windows\\Temp. Files in use are skipped."),
        ["recycle"] = new("Empty bin", [], Recycle: true),
        ["crash_dumps"] = new("Delete dumps", [E(Local + @"\CrashDumps"), E(Win + @"\Minidump"), E(Win + @"\MEMORY.DMP"), E(Win + @"\LiveKernelReports"),
            E(ProgramData + @"\Microsoft\Windows\WER\ReportArchive"), E(ProgramData + @"\Microsoft\Windows\WER\ReportQueue")],
            Note: "Locations under C:\\Windows and ProgramData need admin; without it they are skipped."),
        ["wu_cache"] = new("Clear", [E(Win + @"\SoftwareDistribution\Download")], Admin: true, Note: "Update packages that are already installed. Files Windows Update is using are skipped."),
        ["delivery_opt"] = new("Clear", [R("powershell -NoProfile -Command Delete-DeliveryOptimizationCache -Force")], Admin: true),
        ["windows_old"] = new("Open settings", [], Open: "ms-settings:storagesense", Note: "Choose Temporary files > Previous Windows installation(s)."),
        ["winsxs"] = new("Run DISM", [R("Dism.exe /Online /Cleanup-Image /StartComponentCleanup")], Admin: true, Confirm: "CLEAN",
            Note: "Takes 5-20 minutes. Removes superseded components; updates installed before this can no longer be uninstalled."),
        ["hiberfil"] = new("Turn off hibernation", [R("powercfg /hibernate off")], Admin: true, Confirm: "CLEAN",
            Note: "Deletes hiberfil.sys and disables Hibernate and Fast Startup. Undo any time with: powercfg /hibernate on"),
        ["pagefile"] = new("Open settings", [], Open: "SystemPropertiesPerformance.exe", Note: "Advanced > Virtual memory > Change."),
        ["thumbcache"] = new("Clear", [E(Local + @"\Microsoft\Windows\Explorer", "thumbcache_*.db"), E(Local + @"\Microsoft\Windows\Explorer", "iconcache_*.db")],
            Note: "Explorer keeps some of these open; those are skipped and rebuilt later."),
        ["inetcache"] = new("Empty", [E(Local + @"\Microsoft\Windows\INetCache")]),
        ["shader_cache"] = new("Empty", [E(Local + @"\D3DSCache"), E(Local + @"\NVIDIA\DXCache"), E(Local + @"\NVIDIA\GLCache"), E(Local + @"\AMD\DxCache")], Note: "Games recompile shaders on first launch."),
        ["chrome_cache"] = new("Empty", [E(Local + @"\Google\Chrome\User Data\Default\Cache"), E(Local + @"\Google\Chrome\User Data\Default\Code Cache")], Note: "Close Chrome first: files it has open are skipped."),
        ["edge_cache"] = new("Empty", [E(Local + @"\Microsoft\Edge\User Data\Default\Cache"), E(Local + @"\Microsoft\Edge\User Data\Default\Code Cache")], Note: "This dashboard runs in Edge, so some files will be in use and skipped."),
        ["brave_cache"] = new("Empty", [E(Local + @"\BraveSoftware\Brave-Browser\User Data\Default\Cache"), E(Local + @"\BraveSoftware\Brave-Browser\User Data\Default\Code Cache")], Note: CloseFirst),
        ["firefox_cache"] = new("Empty", [E(Local + @"\Mozilla\Firefox\Profiles\*\cache2")], Note: "Close Firefox first: files it has open are skipped."),
        ["chat_cache"] = new("Empty", [E(Roaming + @"\discord\Cache"), E(Roaming + @"\discord\Code Cache"), E(Roaming + @"\Slack\Cache"),
            E(Roaming + @"\Slack\Service Worker\CacheStorage"), E(Local + @"\Packages\MSTeams_8wekyb3d8bbwe\LocalCache")], Note: "Quit Discord, Slack and Teams first."),
        ["npm_cache"] = new("Clean", [R("npm cache clean --force", "npm", Local + @"\npm-cache")]),
        ["pnpm_store"] = new("Prune", [R("pnpm store prune", "pnpm")], Note: "Removes only packages no project references."),
        ["yarn_cache"] = new("Clean", [R("yarn cache clean", "yarn", Local + @"\Yarn\Cache")]),
        ["pip_cache"] = new("Purge", [R("pip cache purge", "pip", Local + @"\pip\Cache"), R("uv cache clean", "uv", Local + @"\uv\cache")]),
        ["nuget"] = new("Clear", [R("dotnet nuget locals all --clear", "dotnet", Home + @"\.nuget\packages")], Note: "Packages are restored again on the next build."),
        ["gradle"] = new("Empty", [R("gradle --stop", "gradle"), E(Home + @"\.gradle\caches")], Note: "Stop Android Studio / Gradle daemons first; locked files are skipped."),
        ["cargo"] = new("Empty", [E(Home + @"\.cargo\registry\cache"), E(Home + @"\.cargo\registry\src")], Note: "Crates download again on the next build."),
        ["docker"] = new("Prune", [R("docker builder prune -af", "docker"), R("docker image prune -af", "docker")], Confirm: "CLEAN",
            Note: "Removes build cache and images no container uses. Containers and volumes are untouched. Docker Desktop must be running; the .vhdx shrinks only after Docker Desktop compacts it."),
        ["steam"] = new("Open Steam", [], Open: "steam://open/games", Note: "Uninstall games you have finished from the Steam library."),
        ["onedrive"] = new("Free up space", [R($"attrib +U -P \"{OneDrive}\\*\" /S /D")], Confirm: "CLEAN",
            Note: "Makes every OneDrive file online-only. Files stay visible and download again when opened (needs internet)."),
    };

    // ------------------------------------------------------------------ describe (for the UI)

    static readonly Dictionary<string, bool> ToolCache = new(StringComparer.OrdinalIgnoreCase);

    public static bool ToolExists(string tool)
    {
        lock (ToolCache)
        {
            if (ToolCache.TryGetValue(tool, out var hit)) return hit;
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
            bool found = dirs.Any(d => new[] { ".exe", ".cmd", ".bat", ".com" }.Any(x => { try { return File.Exists(Path.Combine(d.Trim('"'), tool + x)); } catch { return false; } }));
            return ToolCache[tool] = found;
        }
    }

    static string Target(Step s) => s.Pattern != null ? s.Empty + "\\" + s.Pattern : File.Exists(s.Empty) ? s.Empty : s.Empty + "\\*";

    static IEnumerable<StepView> Plan(CleanDef d) => d.Steps.Select(s =>
        s.Cmd != null && (s.Tool == null || ToolExists(s.Tool)) ? new StepView("run", s.Cmd, null)
        : s.Empty != null ? new StepView("empty", Target(s), s.Cmd != null ? $"{s.Tool} is not installed, so the folder is emptied directly" : null)
        : new StepView("skip", s.Cmd, $"{s.Tool} is not installed"));

    public static object Describe(string id)
    {
        if (!Defs.TryGetValue(id, out var d)) return null;
        var steps = Plan(d).ToList();
        if (d.Open == null && !d.Recycle && steps.All(s => s.Type == "skip")) return null; // nothing runnable here
        return new
        {
            label = d.Label,
            kind = d.Open != null ? "open" : d.Recycle ? "recycle" : "clean",
            admin = d.Admin, needsAdmin = d.Admin && !App.IsAdmin, confirm = d.Confirm, note = d.Note,
            bulk = d.Open == null && !d.Recycle && d.Confirm == null && (!d.Admin || App.IsAdmin),
            steps,
        };
    }

    // ------------------------------------------------------------------ execute

    public static object OpenTarget(string id)
    {
        if (!Defs.TryGetValue(id, out var d) || d.Open == null) throw new ArgumentException("Nothing to open for " + id);
        Process.Start(new ProcessStartInfo(d.Open) { UseShellExecute = true });
        App.Log("clean_open", new { id, d.Open });
        return new { opened = d.Open };
    }

    /// <summary>Run the cleanups for these culprits one after another; report bytes freed per item from fresh before/after measurements.</summary>
    public static object Run(string[] ids, Job job)
    {
        var items = new List<object>();
        long freedTotal = 0;
        job.Total = ids.Length;
        foreach (var id in ids)
        {
            job.Cts.Token.ThrowIfCancellationRequested();
            var d = Defs[id];
            var culprit = Audit.Defs.First(x => x.Id == id);
            job.Phase = culprit.Name + ": measuring";
            long before = Size(culprit.Paths).size;
            var steps = new List<object>();
            foreach (var s in d.Steps)
            {
                job.Cts.Token.ThrowIfCancellationRequested();
                if (s.Cmd != null && (s.Tool == null || ToolExists(s.Tool)))
                {
                    job.Phase = culprit.Name + ": " + s.Cmd;
                    var (ok, output) = RunCmd(s.Cmd, job);
                    steps.Add(new { type = "run", text = s.Cmd, ok, output });
                }
                else if (s.Empty != null)
                {
                    job.Phase = culprit.Name + ": emptying " + s.Empty;
                    var (deleted, skipped) = Empty(s.Empty, s.Pattern, job.Cts.Token);
                    steps.Add(new
                    {
                        type = "empty", text = Target(s), ok = true,
                        output = $"{deleted:N0} items deleted" + (skipped > 0 ? $", {skipped:N0} in use or protected (skipped)" : ""),
                    });
                }
                else steps.Add(new { type = "skip", text = s.Cmd, ok = true, output = s.Tool + " is not installed" });
            }
            job.Phase = culprit.Name + ": measuring what is left";
            foreach (var p in culprit.Paths) Scanner.Resync(p);
            var (after, afterFiles) = Size(culprit.Paths);
            Audit.SetMeasured(id, after, afterFiles);
            long freed = Math.Max(0, before - after);
            freedTotal += freed;
            job.Bytes = freedTotal;
            job.Done++;
            App.Log("clean", new { id, before, after, freed });
            items.Add(new { id, name = culprit.Name, before, after, freed, steps });
        }
        return new { freed = freedTotal, items };
    }

    static (long size, long files) Size(string[] paths)
    {
        long size = 0, files = 0;
        foreach (var p in paths)
        {
            var (s, f, _) = Scanner.Measure(p, CancellationToken.None, fresh: true);
            if (s > 0) { size += s; files += f; }
        }
        return (size, files);
    }

    static (bool ok, string output) RunCmd(string cmd, Job job)
    {
        // cmd.exe resolves npm.cmd / yarn.cmd shims. The command text is a constant from Defs, never user input.
        var psi = new ProcessStartInfo("cmd.exe", "/d /s /c \"" + cmd + "\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        var sb = new StringBuilder();
        try
        {
            using var p = Process.Start(psi);
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            var sw = Stopwatch.StartNew();
            while (!p.WaitForExit(250))
            {
                if (job.Cts.IsCancellationRequested || sw.Elapsed > TimeSpan.FromMinutes(45))
                {
                    try { p.Kill(true); } catch { }
                    lock (sb) sb.AppendLine(job.Cts.IsCancellationRequested ? "[cancelled]" : "[timed out after 45 minutes]");
                    break;
                }
            }
            p.WaitForExit();
            string text; lock (sb) text = sb.ToString().Trim();
            if (text.Length > 6000) text = "…" + text[^6000..];
            return (p.ExitCode == 0, text.Length == 0 ? $"exit code {p.ExitCode}" : text);
        }
        catch (Exception e) { return (false, e.Message); }
    }

    /// <summary>Paths may contain "\*\" segments (e.g. every Firefox profile).</summary>
    static IEnumerable<string> Expand(string p)
    {
        int i = p.IndexOf(@"\*\", StringComparison.Ordinal);
        if (i < 0) return [p];
        var parent = p[..i];
        var rest = p[(i + 3)..];
        try { return Directory.Exists(parent) ? Directory.GetDirectories(parent).SelectMany(d => Expand(d + "\\" + rest)).ToList() : []; }
        catch { return []; }
    }

    /// <summary>Permanently delete the contents of a folder (or a single file), skipping anything locked or protected. The folder itself stays.</summary>
    static (int deleted, int skipped) Empty(string target, string pattern, CancellationToken ct)
    {
        int deleted = 0, skipped = 0;
        foreach (var p in Expand(target))
        {
            if (File.Exists(p)) { if (TryDeleteFile(p)) deleted++; else skipped++; continue; }
            if (Directory.Exists(p)) EmptyDir(p, pattern ?? "*", ct, ref deleted, ref skipped);
        }
        return (deleted, skipped);
    }

    static void EmptyDir(string dir, string pattern, CancellationToken ct, ref int deleted, ref int skipped)
    {
        List<string> entries;
        try { entries = Directory.EnumerateFileSystemEntries(dir, pattern).ToList(); }
        catch { skipped++; return; }
        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (Assess(e).level == "blocked") { skipped++; continue; } // defense in depth
            FileAttributes attr;
            try { attr = File.GetAttributes(e); } catch { skipped++; continue; }
            if ((attr & FileAttributes.Directory) == 0) { if (TryDeleteFile(e)) deleted++; else skipped++; continue; }
            if ((attr & FileAttributes.ReparsePoint) != 0)
            {
                try { Directory.Delete(e); deleted++; } catch { skipped++; } // removes the link only, never its target
                continue;
            }
            try { Directory.Delete(e, true); deleted++; }
            catch
            {
                EmptyDir(e, "*", ct, ref deleted, ref skipped); // partial: delete what is not locked
                try { Directory.Delete(e); } catch { }
            }
        }
    }

    static bool TryDeleteFile(string f)
    {
        try
        {
            var a = File.GetAttributes(f);
            if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, a & ~FileAttributes.ReadOnly);
            File.Delete(f);
            return true;
        }
        catch { return false; }
    }
}
