using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using static SpaceManager.Safety;

namespace SpaceManager;

record Culprit(string Id, string Name, string Category, string Safety, string Desc, string Tip, string Cmd, params string[] Paths);

sealed class AuditResult
{
    public long At { get; set; }
    public double Seconds { get; set; }
    public bool Admin { get; set; }
    public AuditSummary Summary { get; set; }
    public List<CulpritResult> Culprits { get; set; } = new();
    public object Apps { get; set; }
    public object Installers { get; set; }

    public void Recompute()
    {
        long Sum(string s) => Culprits.Where(c => c.Safety == s).Sum(c => c.Size);
        Summary = new AuditSummary { Safe = Sum("safe"), Review = Sum("review"), Careful = Sum("careful") };
    }
}

sealed class AuditSummary { public long Safe { get; set; } public long Review { get; set; } public long Careful { get; set; } }

sealed class CulpritResult
{
    public string Id { get; set; }
    public string Name { get; set; }
    public string Category { get; set; }
    public string Safety { get; set; }
    public string Desc { get; set; }
    public string Tip { get; set; }
    public string Cmd { get; set; }
    public string Path { get; set; }
    public List<string> Paths { get; set; } = new();
    public long Size { get; set; }
    public long Files { get; set; }
    public object Action { get; set; }   // filled per request by Cleaners.Describe (tool availability / admin can change)
}

static class Audit
{
    static readonly string Sys = Path.GetPathRoot(Win).TrimEnd('\\');

    public static readonly Culprit[] Defs =
    {
        new("user_temp", "User Temp", "Temp & Logs", "safe", "Leftovers from installers, updaters and apps. Files in use are skipped.", "Delete the contents, not the folder. Anything locked is in use.", "Remove-Item \"$env:TEMP\\*\" -Recurse -Force -ErrorAction SilentlyContinue", Temp),
        new("win_temp", "Windows Temp", "Temp & Logs", "safe", "System-wide temp files written by services and installers.", "Needs admin. Settings > System > Storage > Temporary files also clears it.", "Start-Process ms-settings:storagesense", Win + @"\Temp"),
        new("recycle", "Recycle Bin", "Temp & Logs", "safe", "Deleted files still occupying disk space until the bin is emptied.", "Open the Recycle Bin tab to restore or empty.", "Clear-RecycleBin -Force"),
        new("crash_dumps", "Crash Dumps & Error Reports", "Temp & Logs", "safe", "Memory dumps and Windows Error Reporting archives from crashed apps.", "Safe to delete unless you are debugging a crash.", "cleanmgr /sageset:1", Local + @"\CrashDumps", Win + @"\Minidump", Win + @"\MEMORY.DMP", Win + @"\LiveKernelReports", ProgramData + @"\Microsoft\Windows\WER"),
        new("wu_cache", "Windows Update Downloads", "Windows", "safe", "Update packages already installed. Windows re-downloads anything it still needs.", "Run Disk Cleanup > Windows Update Cleanup as admin.", "cleanmgr /d C: /sageset:1", Win + @"\SoftwareDistribution\Download"),
        new("delivery_opt", "Delivery Optimization Cache", "Windows", "safe", "Peer-to-peer update cache.", "Clear it with the PowerShell cmdlet (admin).", "Delete-DeliveryOptimizationCache -Force", Win + @"\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"),
        new("windows_old", "Previous Windows (Windows.old)", "Windows", "review", "Your old Windows install kept after a feature update, for rollback.", "Remove via Settings > Storage > Temporary files > Previous Windows installation(s).", "Start-Process ms-settings:storagesense", Sys + @"\Windows.old"),
        new("winsxs", "Component Store (WinSxS)", "Windows", "careful", "Windows components and superseded updates. Hard links make Explorer over-report it.", "Never delete by hand. DISM safely removes superseded components.", "Dism.exe /Online /Cleanup-Image /StartComponentCleanup", Win + @"\WinSxS"),
        new("installer_cache", "Windows Installer Cache", "Windows", "careful", "MSI/MSP files needed to repair or uninstall programs.", "Never delete by hand: uninstall/repair breaks. Uninstall unused apps instead.", "", Win + @"\Installer"),
        new("hiberfil", "Hibernation File", "Windows", "review", "Reserved RAM image for hibernate and Fast Startup (often 40-75% of RAM).", "Disable hibernate if you never use it (admin). Also disables Fast Startup.", "powercfg /hibernate off", Sys + @"\hiberfil.sys"),
        new("pagefile", "Page File", "Windows", "careful", "Virtual memory. Windows manages it automatically.", "Leave it system-managed unless you know your RAM needs.", "SystemPropertiesPerformance.exe", Sys + @"\pagefile.sys", Sys + @"\swapfile.sys"),
        new("downloads", "Downloads", "Downloads & Media", "review", "Installers (.exe/.msi/.iso), archives and media you downloaded once.", "Check the Installers table below: most setup files are useless after install.", "explorer shell:Downloads", Downloads),
        new("thumbcache", "Thumbnail & Icon Cache", "Caches", "safe", "Explorer thumbnail databases; rebuilt on demand.", "Disk Cleanup > Thumbnails.", "cleanmgr", Local + @"\Microsoft\Windows\Explorer"),
        new("inetcache", "Internet Cache (INetCache)", "Caches", "safe", "Legacy IE/WebView cache used by some apps.", "Safe to clear.", "", Local + @"\Microsoft\Windows\INetCache"),
        new("shader_cache", "GPU Shader Caches", "Caches", "safe", "DirectX / NVIDIA / AMD compiled shader caches. Games rebuild them.", "Disk Cleanup > DirectX Shader Cache, or delete contents.", "", Local + @"\D3DSCache", Local + @"\NVIDIA\DXCache", Local + @"\NVIDIA\GLCache", Local + @"\AMD\DxCache"),
        new("chrome_cache", "Chrome Cache", "Browsers", "safe", "Browser HTTP and code caches (Default profile).", "Chrome > Settings > Privacy > Clear browsing data > Cached images.", "", Local + @"\Google\Chrome\User Data\Default\Cache", Local + @"\Google\Chrome\User Data\Default\Code Cache"),
        new("edge_cache", "Edge Cache", "Browsers", "safe", "Browser HTTP and code caches (Default profile).", "Edge > Settings > Privacy > Clear browsing data.", "", Local + @"\Microsoft\Edge\User Data\Default\Cache", Local + @"\Microsoft\Edge\User Data\Default\Code Cache"),
        new("brave_cache", "Brave Cache", "Browsers", "safe", "Browser HTTP and code caches (Default profile).", "Brave > Settings > Privacy > Clear browsing data.", "", Local + @"\BraveSoftware\Brave-Browser\User Data\Default\Cache", Local + @"\BraveSoftware\Brave-Browser\User Data\Default\Code Cache"),
        new("firefox_cache", "Firefox Cache", "Browsers", "safe", "cache2 folders of every Firefox profile.", "Firefox > Settings > Privacy > Clear Data > Cached Web Content.", "", Local + @"\Mozilla\Firefox\Profiles"),
        new("chat_cache", "Discord / Slack / Teams Caches", "Browsers", "safe", "Electron app caches that regrow constantly.", "Quit the app, then delete its Cache / Code Cache folders.", "", Roaming + @"\discord\Cache", Roaming + @"\discord\Code Cache", Roaming + @"\Slack\Cache", Roaming + @"\Slack\Service Worker\CacheStorage", Local + @"\Packages\MSTeams_8wekyb3d8bbwe\LocalCache"),
        new("npm_cache", "npm Cache", "Developer", "safe", "Downloaded JavaScript packages.", "npm re-downloads on demand.", "npm cache clean --force", Local + @"\npm-cache"),
        new("pnpm_store", "pnpm Store", "Developer", "safe", "Content-addressable pnpm store (hard-linked into projects).", "Prune unreferenced packages.", "pnpm store prune", Local + @"\pnpm\store"),
        new("yarn_cache", "Yarn Cache", "Developer", "safe", "Yarn package cache.", "", "yarn cache clean", Local + @"\Yarn\Cache"),
        new("pip_cache", "pip / uv Cache", "Developer", "safe", "Cached Python wheels and sources.", "", "pip cache purge; uv cache clean", Local + @"\pip\Cache", Local + @"\uv\cache"),
        new("nuget", "NuGet Packages", "Developer", "safe", ".NET package cache.", "Restored again on next build.", "dotnet nuget locals all --clear", Home + @"\.nuget\packages"),
        new("gradle", "Gradle Caches", "Developer", "safe", "Android/JVM dependencies and wrappers.", "", "Remove-Item ~\\.gradle\\caches -Recurse -Force", Home + @"\.gradle\caches"),
        new("cargo", "Cargo Registry", "Developer", "safe", "Downloaded Rust crates.", "", "cargo cache -a  (cargo install cargo-cache)", Home + @"\.cargo\registry"),
        new("dot_cache", "~/.cache (ML models, Playwright...)", "Developer", "review", "Hugging Face models, Playwright browsers, tool caches.", "Unused AI models often take 5-30 GB.", "huggingface-cli delete-cache", Home + @"\.cache", Local + @"\ms-playwright"),
        new("android", "Android Emulators & SDK", "Developer", "review", "AVD system images and emulator snapshots.", "Delete unused virtual devices in Android Studio > Device Manager.", "", Home + @"\.android\avd", Local + @"\Android\Sdk\system-images"),
        new("docker", "Docker Desktop Data", "Developer", "review", "WSL2 virtual disk with images, containers, volumes and build cache.", "Prune build cache and unused images; the .vhdx only shrinks after compaction.", "docker builder prune -a; docker image prune -a", Local + @"\Docker\wsl"),
        new("wsl", "WSL Distros", "Developer", "review", "Linux distro virtual disks (ext4.vhdx) never shrink on their own.", "Enable sparse disks so freed space returns to Windows.", "wsl --manage <distro> --set-sparse true", Local + @"\wsl", Local + @"\Packages\CanonicalGroupLimited.Ubuntu_79rhkp1fndgsc\LocalState"),
        new("iphone_backups", "iPhone / iPad Backups", "Downloads & Media", "careful", "Full device backups from iTunes / Apple Devices.", "Delete old backups from iTunes > Preferences > Devices or Apple Devices.", "", Roaming + @"\Apple Computer\MobileSync\Backup", Home + @"\Apple\MobileSync\Backup"),
        new("steam", "Steam Games", "Downloads & Media", "review", "Installed games (default library).", "Uninstall finished games in Steam; they redownload.", "", Pf86 + @"\Steam\steamapps\common"),
        new("onedrive", "OneDrive (local copies)", "Downloads & Media", "review", "Files kept on this device. Cloud-only files use no space.", "Right-click > Free up space to make files cloud-only.", "attrib +U -P \"%OneDrive%\\*\" /S /D", Home + @"\OneDrive"),
    };

    public static AuditResult Last;
    static readonly string CacheFile = Path.Combine(App.StateDir, "audit.json");

    public static void LoadCached()
    {
        try { if (File.Exists(CacheFile)) Last = JsonSerializer.Deserialize<AuditResult>(File.ReadAllText(CacheFile), App.Json); } catch { }
    }

    public static void Save()
    {
        try { Directory.CreateDirectory(App.StateDir); File.WriteAllText(CacheFile, JsonSerializer.Serialize(Last, App.Json)); } catch { }
    }

    public static object Run(Job job)
    {
        var sw = Stopwatch.StartNew();
        var ct = job.Cts.Token;
        var culprits = new ConcurrentBag<CulpritResult>();
        job.Total = Defs.Length + 2;
        job.Phase = "Measuring known space hogs";

        var recycle = RecycleBin.Query();
        Parallel.ForEach(Defs, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, d =>
        {
            long size = 0, files = 0; bool exists = false;
            var present = new List<string>();
            if (d.Id == "recycle") { size = recycle.size; files = recycle.count; exists = true; }
            foreach (var p in d.Paths)
            {
                var (s, f, _) = Scanner.Measure(p, ct);
                if (s < 0) continue;
                exists = true; size += s; files += f; present.Add(p);
            }
            Interlocked.Increment(ref job.Done);
            Interlocked.Add(ref job.Bytes, size);
            if (exists)
                culprits.Add(new CulpritResult
                {
                    Id = d.Id, Name = d.Name, Category = d.Category, Safety = d.Safety, Desc = d.Desc, Tip = d.Tip, Cmd = d.Cmd,
                    Path = present.FirstOrDefault() ?? d.Paths.FirstOrDefault(), Paths = present, Size = size, Files = files,
                });
        });

        job.Phase = "Reading installed programs";
        var apps = Apps(ct);
        job.Done++;
        job.Phase = "Finding old installers";
        var installers = Installers();
        job.Done++;

        var result = new AuditResult
        {
            At = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Seconds = Math.Round(sw.Elapsed.TotalSeconds, 2),
            Admin = App.IsAdmin,
            Culprits = culprits.OrderByDescending(c => c.Size).ToList(),
            Apps = apps,
            Installers = installers,
        };
        result.Recompute();
        Last = result;
        Save();
        return new { ok = true };
    }

    /// <summary>Record a culprit's size measured after a cleanup, and refresh the summary.</summary>
    public static void SetMeasured(string id, long size, long files)
    {
        var c = Last?.Culprits?.FirstOrDefault(x => x.Id == id);
        if (c == null) return;
        c.Size = size; c.Files = files;
        Last.Recompute();
        Save();
    }

    static readonly string[] InstallerExt = { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".iso", ".img", ".zip", ".7z", ".rar", ".tar", ".gz", ".dmg", ".apk" };

    static List<object> Installers()
    {
        var res = new List<object>();
        if (!Directory.Exists(Downloads)) return res;
        var opt = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var f in new DirectoryInfo(Downloads).EnumerateFiles("*", opt))
        {
            if (f.Length < (1 << 20) || !InstallerExt.Contains(f.Extension, StringComparer.OrdinalIgnoreCase)) continue;
            res.Add(new { path = f.FullName, name = f.Name, size = f.Length, mtime = new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeSeconds(), ext = f.Extension.TrimStart('.').ToLowerInvariant() });
        }
        return res.OrderByDescending(x => ((dynamic)x).size).Take(200).ToList();
    }

    public static List<object> Apps(CancellationToken ct)
    {
        var raw = new List<(string name, string ver, string pub, string loc, long est, string date, string uninst, string key)>();
        void Read(RegistryKey hive, string sub)
        {
            using var root = hive.OpenSubKey(sub);
            if (root == null) return;
            foreach (var k in root.GetSubKeyNames())
            {
                using var a = root.OpenSubKey(k);
                var name = a?.GetValue("DisplayName") as string;
                if (string.IsNullOrWhiteSpace(name) || a.GetValue("SystemComponent") is int sc && sc == 1 || a.GetValue("ParentKeyName") != null) continue;
                var loc = (a.GetValue("InstallLocation") as string)?.Trim().Trim('"').TrimEnd('\\');
                long est = a.GetValue("EstimatedSize") is int e ? e * 1024L : 0;
                raw.Add((name.Trim(), a.GetValue("DisplayVersion") as string, a.GetValue("Publisher") as string, string.IsNullOrEmpty(loc) ? null : loc, est,
                    a.GetValue("InstallDate") as string, (a.GetValue("UninstallString") as string)?.Trim(), (hive == Registry.CurrentUser ? "HKCU\\" : "HKLM\\") + sub + "\\" + k));
            }
        }
        const string U = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", U32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
        Read(Registry.LocalMachine, U); Read(Registry.LocalMachine, U32); Read(Registry.CurrentUser, U);

        var apps = raw.GroupBy(r => (r.name, r.ver)).Select(g => g.First()).ToList();
        var measured = new ConcurrentDictionary<int, (long size, bool measured)>();
        Parallel.For(0, apps.Count, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, i =>
        {
            var loc = apps[i].loc;
            // ponytail: only measures InstallLocation folders that are not a shared root like C:\Program Files itself
            if (loc != null && loc.Length > 3 && Directory.Exists(loc) && Assess(loc).level != "blocked")
            {
                var (s, _, _) = Scanner.Measure(loc, ct);
                if (s > 0) { measured[i] = (s, true); return; }
            }
            measured[i] = (apps[i].est, false);
        });
        return apps.Select((a, i) => (object)new
        {
            name = a.name, version = a.ver, publisher = a.pub, location = a.loc, size = measured[i].size, measured = measured[i].measured,
            installed = a.date, uninstall = a.uninst, key = a.key,
        }).OrderByDescending(x => ((dynamic)x).size).ToList();
    }

    public static string Uninstall(string key)
    {
        if (key == null || !(key.StartsWith(@"HKLM\SOFTWARE\") || key.StartsWith(@"HKCU\SOFTWARE\")) || !key.Contains(@"\CurrentVersion\Uninstall\"))
            throw new ArgumentException("Not an uninstall registry key");
        using var k = (key.StartsWith("HKCU") ? Registry.CurrentUser : Registry.LocalMachine).OpenSubKey(key[5..]) ?? throw new ArgumentException("App not found");
        var name = k.GetValue("DisplayName") as string;
        var cmd = (k.GetValue("UninstallString") as string)?.Trim();
        if (string.IsNullOrWhiteSpace(cmd)) throw new ArgumentException("This app has no uninstaller registered; use Settings > Apps");
        // /s strips only the outer quotes so quoted exe paths with arguments survive.
        Process.Start(new ProcessStartInfo("cmd.exe", "/s /c \"" + cmd + "\"") { UseShellExecute = false, CreateNoWindow = true });
        App.Log("uninstall", new { key, name, cmd });
        return name;
    }
}

/// <summary>Reads $Recycle.Bin\&lt;SID&gt;\$I* metadata directly: no COM, works per drive, supports restore.</summary>
static class RecycleBin
{
    static readonly string Sid = WindowsIdentity.GetCurrent().User?.Value;

    public static (long size, long count) Query()
    {
        var info = new Native.SHQUERYRBINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.SHQUERYRBINFO>() };
        return Native.SHQueryRecycleBinW(null, ref info) == 0 ? (info.i64Size, info.i64NumItems) : (0, 0);
    }

    /// <summary>Keep the Clean up view's Recycle Bin row in step after anything changes the bin.</summary>
    public static void SyncAudit() { var (s, n) = Query(); Audit.SetMeasured("recycle", s, n); }

    static IEnumerable<string> BinDirs() =>
        DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable)
            .Select(d => Path.Combine(d.RootDirectory.FullName, "$Recycle.Bin", Sid)).Where(Directory.Exists);

    static (string original, long size, long deleted) ParseI(string iPath)
    {
        var b = File.ReadAllBytes(iPath);
        long ver = BitConverter.ToInt64(b, 0), size = BitConverter.ToInt64(b, 8), ft = BitConverter.ToInt64(b, 16);
        string orig = ver >= 2
            ? Encoding.Unicode.GetString(b, 28, Math.Min(BitConverter.ToInt32(b, 24) * 2, b.Length - 28))
            : Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24));
        return (orig.TrimEnd('\0'), size, Native.FiletimeToUnix(ft));
    }

    public static object List()
    {
        var items = new List<object>();
        string error = null;
        try
        {
            foreach (var dir in BinDirs())
                foreach (var i in Directory.EnumerateFiles(dir, "$I*"))
                {
                    try
                    {
                        var r = Path.Combine(dir, "$R" + Path.GetFileName(i)[2..]);
                        bool isDir = Directory.Exists(r);
                        if (!isDir && !File.Exists(r)) continue;
                        var (orig, size, deleted) = ParseI(i);
                        items.Add(new { id = r, original = orig, name = Path.GetFileName(orig), size, deleted, dir = isDir });
                    }
                    catch { }
                }
        }
        catch (Exception e) { error = e.Message; }
        var (total, count) = Query();
        return new { items = items.OrderByDescending(x => ((dynamic)x).size), total, count, error };
    }

    static (string dir, string iPath) Validate(string rPath)
    {
        if (string.IsNullOrEmpty(rPath)) throw new ArgumentException("No Recycle Bin item given");
        var dir = Path.GetDirectoryName(rPath);
        var name = Path.GetFileName(rPath);
        if (!name.StartsWith("$R") || !BinDirs().Contains(dir, StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("Not a Recycle Bin item");
        return (dir, Path.Combine(dir, "$I" + name[2..]));
    }

    public static string Restore(string rPath)
    {
        var (_, iPath) = Validate(rPath);
        var (orig, _, _) = ParseI(iPath);
        if (File.Exists(orig) || Directory.Exists(orig)) throw new IOException("Something already exists at " + orig);
        Directory.CreateDirectory(Path.GetDirectoryName(orig));
        if (Directory.Exists(rPath)) Directory.Move(rPath, orig); else File.Move(rPath, orig);
        File.Delete(iPath);
        App.Log("recycle_restore", new { orig });
        return orig;
    }

    public static void Purge(string rPath)
    {
        var (_, iPath) = Validate(rPath);
        if (Directory.Exists(rPath)) Directory.Delete(rPath, true); else File.Delete(rPath);
        File.Delete(iPath);
        App.Log("recycle_purge", new { rPath });
    }

    public static void Empty()
    {
        const uint SHERB_NOCONFIRMATION = 1, SHERB_NOPROGRESSUI = 2, SHERB_NOSOUND = 4;
        int rc = Native.SHEmptyRecycleBinW(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
        App.Log("recycle_empty", new { rc });
        if (rc != 0 && rc != unchecked((int)0x8000FFFF)) throw new IOException($"Empty Recycle Bin failed (0x{rc:X})"); // E_UNEXPECTED = already empty
    }
}
