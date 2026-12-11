namespace SpaceManager;

/// <summary>Risk levels: blocked (refused), careful, review, safe, normal. Never weaken BLOCKED.</summary>
static class Safety
{
    static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f).TrimEnd('\\');
    public static readonly string Home = F(Environment.SpecialFolder.UserProfile);
    public static readonly string Win = F(Environment.SpecialFolder.Windows);
    public static readonly string Local = F(Environment.SpecialFolder.LocalApplicationData);
    public static readonly string Roaming = F(Environment.SpecialFolder.ApplicationData);
    public static readonly string ProgramData = F(Environment.SpecialFolder.CommonApplicationData);
    public static readonly string Pf = F(Environment.SpecialFolder.ProgramFiles);
    public static readonly string Pf86 = F(Environment.SpecialFolder.ProgramFilesX86);
    public static readonly string Temp = Path.GetTempPath().TrimEnd('\\');
    public static readonly string Downloads = Home + @"\Downloads";
    static readonly string Sys = Path.GetPathRoot(Win).TrimEnd('\\'); // "C:"

    static readonly HashSet<string> Blocked = new(StringComparer.OrdinalIgnoreCase)
    {
        Win, Win + @"\System32", Win + @"\SysWOW64", Win + @"\WinSxS", Win + @"\Installer", Win + @"\Temp", Win + @"\SoftwareDistribution",
        Pf, Pf86, ProgramData, Sys + @"\Users", Home, Home + @"\AppData", Local, Roaming, Home + @"\AppData\LocalLow",
        F(Environment.SpecialFolder.Desktop), F(Environment.SpecialFolder.MyDocuments), Downloads, F(Environment.SpecialFolder.MyPictures),
        F(Environment.SpecialFolder.MyVideos), F(Environment.SpecialFolder.MyMusic), Home + @"\OneDrive", Home + @"\.ssh", Temp,
        Sys + @"\Boot", Sys + @"\Recovery", Sys + @"\EFI", Sys + @"\pagefile.sys", Sys + @"\hiberfil.sys", Sys + @"\swapfile.sys", Sys + @"\DumpStack.log.tmp",
        Sys + @"\Program Files\WindowsApps",
    };

    // Inside C:\Windows only these may be touched.
    static readonly string[] WinAllowed = { Win + @"\Temp\", Win + @"\SoftwareDistribution\Download\", Win + @"\Minidump\", Win + @"\Logs\", Win + @"\LiveKernelReports\", Win + @"\MEMORY.DMP" };

    static readonly string[] SafePrefixes =
    {
        Temp + "\\", Win + @"\Temp\", Win + @"\SoftwareDistribution\Download\", Win + @"\Minidump\", Win + @"\LiveKernelReports\", Win + @"\MEMORY.DMP",
        Local + @"\CrashDumps\", Local + @"\npm-cache\", Local + @"\pip\Cache\", Local + @"\Yarn\Cache\", Local + @"\uv\cache\", Local + @"\pnpm\store\",
        Local + @"\D3DSCache\", Local + @"\NVIDIA\DXCache\", Local + @"\AMD\DxCache\", Local + @"\Microsoft\Windows\INetCache\",
        ProgramData + @"\Microsoft\Windows\WER\", Home + @"\.nuget\packages\", Home + @"\.gradle\caches\", Home + @"\.cargo\registry\",
    };

    static readonly string[] BloatSegments = { @"\node_modules", @"\.venv", @"\__pycache__", @"\.next", @"\.gradle", @"\.pytest_cache", @"\.mypy_cache", @"\.turbo", @"\.parcel-cache" };

    public static string Normalize(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) throw new ArgumentException("Empty path");
        var p = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
        if (p.StartsWith("~")) p = Home + p[1..];
        p = Path.GetFullPath(p.Replace('/', '\\'));
        if (p.Length > 3) p = p.TrimEnd('\\');
        if (p.Length == 2 && p[1] == ':') p += "\\";
        return p;
    }

    static bool Under(string p, string prefix) => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || (p + "\\").Equals(prefix, StringComparison.OrdinalIgnoreCase);

    public static (string level, string reason) Assess(string path)
    {
        var p = path.TrimEnd('\\');
        if (p.Length <= 2 || Blocked.Contains(p)) return ("blocked", "Protected system or profile folder");
        var root = p[..2];
        if (Under(p, root + @"\$Recycle.Bin\") || Under(p, root + @"\System Volume Information\") || p.Equals(root + @"\$Recycle.Bin", StringComparison.OrdinalIgnoreCase))
            return ("blocked", "Use the Recycle Bin tab instead");
        if (Under(p, Win + "\\") && !WinAllowed.Any(a => Under(p, a)))
            return ("blocked", "Inside Windows: use Disk Cleanup or DISM, never delete by hand");
        if (Under(p, Sys + @"\Program Files\WindowsApps\")) return ("blocked", "Store apps: uninstall from Settings > Apps");
        if (SafePrefixes.Any(s => Under(p, s))) return ("safe", "Cache or temp data that regenerates");
        if (BloatSegments.Any(s => p.Contains(s + "\\", StringComparison.OrdinalIgnoreCase) || p.EndsWith(s, StringComparison.OrdinalIgnoreCase)))
            return ("safe", "Regenerable dependency / build folder");
        if (Under(p, Pf + "\\") || Under(p, Pf86 + "\\")) return ("careful", "Installed program files: uninstall from the Apps tab instead");
        if (Under(p, ProgramData + "\\")) return ("careful", "Shared app data used by installed programs");
        if (Under(p, Home + @"\AppData\")) return ("review", "App data: close the app first; settings may be lost");
        return ("normal", "");
    }

    public static string ConfirmText(IEnumerable<string> paths, bool permanent) =>
        permanent || paths.Any(p => Assess(p).level == "careful") ? "DELETE" : null;
}
