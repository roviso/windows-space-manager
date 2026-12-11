# Self-check for the scanner: known tree -> exact counts, hard-link dedupe, duplicate detection, dev bloat.
# Run: powershell -ExecutionPolicy Bypass -File scripts\test.ps1   (as admin it also exercises the MFT engine)
$ErrorActionPreference = 'Stop'
$exe = Join-Path (Split-Path $PSScriptRoot -Parent) 'bin\SpaceManager.exe'
$t = Join-Path $env:TEMP ("sm-selftest-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force "$t\a\b", "$t\proj\node_modules\x" | Out-Null
[IO.File]::WriteAllBytes("$t\a\big.bin", (New-Object byte[] (3MB)))
[IO.File]::WriteAllBytes("$t\a\b\copy.bin", (New-Object byte[] (3MB)))      # duplicate of big.bin
[IO.File]::WriteAllBytes("$t\proj\node_modules\x\dep.js", (New-Object byte[] (2MB)))
New-Item -ItemType HardLink -Path "$t\a\hardlink.bin" -Target "$t\a\big.bin" | Out-Null   # must not be double counted
$fail = 0
function Check($ok, $msg) { if ($ok) { Write-Host "[pass] $msg" } else { Write-Host "[FAIL] $msg"; $script:fail++ } }
try {
    $r = & $exe scan $t --top 10 | Out-String | ConvertFrom-Json
    Check ($r.files -eq 3) "3 unique files counted (hard link deduped), got $($r.files)"
    Check ($r.size -ge 8MB -and $r.size -lt 8MB + 64KB) "size on disk ~8 MB, got $($r.size)"
    Check (@($r.devBloat | Where-Object name -eq 'node_modules').Count -eq 1) 'node_modules detected as dev bloat'
    Check (($r.children | Where-Object name -eq 'a').size -ge 6MB) "folder a totals 6 MB"
    $d = & $exe dupes $t | Out-String | ConvertFrom-Json
    Check ($d.groups.Count -eq 1 -and $d.groups[0].count -eq 2) 'big.bin and copy.bin found as one duplicate group'
    Write-Host "engine: $($r.index.engine)  scan time: $($r.index.seconds) s"
}
finally { Remove-Item $t -Recurse -Force }
if ($fail) { exit 1 } else { Write-Host 'All checks passed.' }
