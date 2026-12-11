<#
  Windows Space Manager launcher.
  Usage: powershell -ExecutionPolicy Bypass -File scripts\start.ps1 <command> [args]
  Commands: start | admin | stop | restart | status | url | doctor | logs | install | uninstall
            build | package [version] | download
            scan <path> [--top N] | audit | dupes <path>      (JSON to stdout, for agents)
#>
param(
    [Parameter(Position = 0)][string]$Command = 'start',
    [Parameter(Position = 1, ValueFromRemainingArguments = $true)][string[]]$Rest
)
$ErrorActionPreference = 'Stop'
$Repo = 'roviso/windows-space-manager'
$Root = Split-Path $PSScriptRoot -Parent
$Proj = Join-Path $Root 'src\SpaceManager.csproj'
$LocalExe = Join-Path $Root 'bin\SpaceManager.exe'
$Port = if ($env:SM_PORT) { [int]$env:SM_PORT } else { 8796 }
$Url = "http://127.0.0.1:$Port/"
$State = Join-Path $env:LOCALAPPDATA 'WinSpaceManager'
$SkillDirs = @("$HOME\.claude\skills\windows-space-manager", "$HOME\.agents\skills\windows-space-manager")

# Which exe to use: $env:SM_EXE, then a local build/download in bin\, then the installed app (registered by Setup).
function Find-Exe {
    if ($env:SM_EXE -and (Test-Path $env:SM_EXE)) { return $env:SM_EXE }
    if (Test-Path $LocalExe) { return $LocalExe }
    foreach ($hive in 'HKCU:', 'HKLM:') {
        $p = (Get-ItemProperty "$hive\Software\Microsoft\Windows\CurrentVersion\App Paths\SpaceManager.exe" -ErrorAction SilentlyContinue).'(default)'
        if ($p -and (Test-Path $p)) { return $p }
    }
    return $LocalExe
}
$Exe = Find-Exe

function Test-Up { try { Invoke-RestMethod "${Url}api/config" -TimeoutSec 2 | Out-Null; $true } catch { $false } }
function Test-Admin { ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
function Test-Sdk { [bool]((& dotnet --list-sdks 2>$null) -match '^(9|[1-9]\d)\.') }

function Invoke-Build {
    if (-not (Test-Sdk)) { throw '.NET 9 SDK not found. Install it with: winget install Microsoft.DotNet.SDK.9  (or run: start.ps1 download)' }
    $out = Split-Path $LocalExe
    # A running (possibly elevated) instance locks its files. Windows still allows renaming them, so move them aside.
    Get-ChildItem $out -Filter '*.old' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
    Get-ChildItem $out -Include 'SpaceManager.exe', 'SpaceManager.dll' -Recurse -ErrorAction SilentlyContinue | ForEach-Object {
        $f = $_  # inside catch, $_ becomes the error record
        try { [IO.File]::Open($f.FullName, 'Open', 'ReadWrite', 'None').Dispose() }
        catch { Rename-Item $f.FullName ($f.Name + '.' + [guid]::NewGuid().ToString('N').Substring(0, 6) + '.old') -Force; Write-Host "Moved aside in-use $($f.Name); restart Space Manager to use the new build." }
    }
    # Needs only the installed SDK, no package downloads. Runs on any PC with the ASP.NET Core 9 runtime.
    Write-Host 'Building SpaceManager.exe...'
    dotnet build $Proj -c Release -p:DebugType=none -o $out --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    $script:Exe = $LocalExe
    Write-Host "Built $LocalExe"
}

function Get-Release {
    # The portable exe from the latest GitHub release: runtime included, nothing else to install.
    $u = "https://github.com/$Repo/releases/latest/download/SpaceManager-portable-x64.exe"
    New-Item -ItemType Directory -Force (Split-Path $LocalExe) | Out-Null
    Write-Host "Downloading $u"
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest $u -OutFile $LocalExe -UseBasicParsing
    $script:Exe = $LocalExe
    Write-Host "Saved $LocalExe"
}

# First run with no exe anywhere: build from source if the SDK is here, else download the release.
function Confirm-Exe { if (-not (Test-Path $Exe)) { if (Test-Sdk) { Invoke-Build } else { Get-Release } } }

function Invoke-Package([string]$Version) {
    if (-not $Version) { $Version = ([xml](Get-Content $Proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1 }
    $Version = $Version.TrimStart('v')
    $dist = Join-Path $Root 'dist'
    if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
    # One self-contained exe with the .NET runtime inside (~45 MB); needs nuget.org for the runtime packs.
    Write-Host "Publishing portable SpaceManager.exe $Version..."
    dotnet publish $Proj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none -p:Version=$Version -o "$dist\publish" --source https://api.nuget.org/v3/index.json --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
    Copy-Item "$dist\publish\SpaceManager.exe" "$dist\SpaceManager-portable-x64.exe"
    Write-Host "Portable: $dist\SpaceManager-portable-x64.exe"

    $iscc = @((Get-Command iscc -ErrorAction SilentlyContinue).Source,
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $iscc) { Write-Host 'Inno Setup not found, so no installer was built. Install it with: winget install JRSoftware.InnoSetup'; return }
    & $iscc /Q "/DMyAppVersion=$Version" "/DSourceExe=$dist\publish\SpaceManager.exe" (Join-Path $Root 'installer\SpaceManager.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Installer build failed' }
    Get-ChildItem $dist -Filter '*Setup*.exe' | ForEach-Object { Write-Host "Installer: $($_.FullName)" }
}

function Wait-Up([int]$Seconds = 15) {
    $end = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $end) { if (Test-Up) { return $true }; Start-Sleep -Milliseconds 250 }
    return $false
}

function Stop-Server {
    $procs = Get-Process SpaceManager -ErrorAction SilentlyContinue
    if (-not $procs) { Write-Host 'Not running.'; return }
    try { $procs | Stop-Process -Force; Write-Host 'Stopped.' }
    catch { Write-Host 'Could not stop it: it is running as administrator. Run this command from an elevated terminal, or close it from Task Manager.' }
}

switch ($Command.ToLower()) {
    'start' {
        Confirm-Exe
        if (Test-Up) { Write-Host "Already running: $Url"; Start-Process $Exe -ArgumentList "--port $Port"; return }
        Start-Process $Exe -ArgumentList "--port $Port" -WindowStyle Hidden
        if (Wait-Up) { Write-Host "Space Manager running at $Url" } else { throw "Server did not start. Try: start.ps1 doctor" }
    }
    'admin' {
        Confirm-Exe
        if (Test-Up) { Stop-Server; Start-Sleep -Milliseconds 500 }
        Start-Process $Exe -ArgumentList "--port $Port --wait" -Verb RunAs
        if (Wait-Up 60) { Write-Host "Space Manager running as administrator (MFT turbo) at $Url" } else { Write-Host 'Did not start (UAC prompt declined?)' }
    }
    'stop' { Stop-Server }
    'restart' { Stop-Server; Start-Sleep -Milliseconds 600; & $PSCommandPath start }
    'status' {
        if (Test-Up) { $c = Invoke-RestMethod "${Url}api/config"; Write-Host "Running at $Url  admin=$($c.admin)  version=$($c.version)" }
        else { Write-Host 'Not running.' }
    }
    'url' { $Url }
    'build' { Invoke-Build }
    'download' { Get-Release }
    'package' { Invoke-Package ($Rest | Select-Object -First 1) }
    'logs' { $f = Join-Path $State 'audit.jsonl'; if (Test-Path $f) { Get-Content $f -Tail 40 } else { 'No log yet.' } }
    'doctor' {
        function Line($good, $msg) { Write-Host ($(if ($good) { '[ok]   ' } else { '[warn] ' }) + $msg) }
        Line ([Environment]::OSVersion.Version.Major -ge 10) "Windows $([Environment]::OSVersion.Version)"
        Line (Test-Path $Exe) "Executable: $Exe$(if (-not (Test-Path $Exe)) { '  -> run: start.ps1 build (needs .NET 9 SDK) or start.ps1 download' })"
        $rt = (& dotnet --list-runtimes 2>$null) -join "`n"
        Line ($rt -match 'Microsoft\.AspNetCore\.App 9\.') 'ASP.NET Core 9 runtime (only needed for source builds; the installer and portable exe include it)'
        Line (Test-Admin) "Administrator: $(Test-Admin)  (admin unlocks the MFT turbo engine)"
        Line (Test-Up) "Server on port ${Port}: $(if (Test-Up) { 'running' } else { 'not running' })"
        Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | ForEach-Object { Line ($_.FileSystem -eq 'NTFS') "$($_.DeviceID) $($_.FileSystem)  free $([math]::Round($_.FreeSpace/1GB,1)) GB of $([math]::Round($_.Size/1GB,1)) GB" }
        $edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
        Line ([bool]$edge) "Microsoft Edge for the app window: $(if ($edge) { 'found' } else { 'missing, default browser will be used' })"
    }
    { $_ -in 'scan', 'audit', 'dupes' } { Confirm-Exe; & $Exe $Command @Rest }
    'install' {
        Confirm-Exe
        foreach ($dest in $SkillDirs) {
            if ((Resolve-Path $Root).Path -eq $dest) { Write-Host "Already installed here: $dest"; continue }
            New-Item -ItemType Directory -Force $dest | Out-Null
            robocopy $Root $dest /MIR /XD obj .vs .git .github dist /NFL /NDL /NJH /NJS /NP | Out-Null
            Write-Host "Installed skill to $dest"
        }
    }
    'uninstall' {
        foreach ($dest in $SkillDirs) {
            if ((Resolve-Path $Root).Path -eq $dest) { Write-Host "Skipping $dest (this script runs from there; delete the folder by hand)"; continue }
            if (Test-Path $dest) { Remove-Item $dest -Recurse -Force; Write-Host "Removed $dest" }
        }
    }
    default { Get-Content $PSCommandPath -TotalCount 6 | Select-Object -Skip 1 }
}
