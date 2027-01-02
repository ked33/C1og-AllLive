#requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateRange(5, 120)]
    [int]$TimeoutSeconds = 30
)

$ErrorActionPreference = 'Stop'
$family = 'ked33.AllLive_xmtp6ak2vffbp'
$log = Join-Path $env:LOCALAPPDATA "Packages\$family\LocalState\log\AllLive.log"
$explorer = Join-Path $env:WINDIR 'explorer.exe'
if (Get-Process -Name 'AllLive.UWP' -ErrorAction SilentlyContinue) {
    throw 'AllLive is running or suspended. Exit the app before measuring a new process.'
}

# Timestamp the launch request, not the later arrival of a buffered log entry.
$start = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
Start-Process -FilePath $explorer -ArgumentList ('shell:AppsFolder\' + $family + '!App')
$deadline = [Diagnostics.Stopwatch]::StartNew()
while ($deadline.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
    Start-Sleep -Milliseconds 250
    if (-not (Test-Path -LiteralPath $log -PathType Leaf)) { continue }
    try {
        $lines = Get-Content -LiteralPath $log -Tail 500 -Encoding UTF8 -ErrorAction Stop
    } catch [System.IO.IOException] {
        continue # NLog may be rotating the file.
    }
    foreach ($line in $lines) {
        if ($line -notmatch '\[Startup\] favoritesPageMs=(\d+) localFrameMs=(\d+) result=(\w+) renderedUnixMs=(\d+)') { continue }
        $page = [long]$Matches[1]
        $local = [long]$Matches[2]
        $state = $Matches[3]
        $rendered = [long]$Matches[4]
        if ($rendered -lt $start) { continue }
        $elapsed = $rendered - $start
        [pscustomobject]@{
            LaunchToPageMs  = $elapsed - $local + $page
            LaunchToLocalMs = $elapsed
            LocalState      = $state
            BeforeAppMs     = $elapsed - $local
            AppToPageMs     = $page
            PageToLocalMs   = $local - $page
        }
        return
    }
}
throw 'No new favorites render sample. Check the installed version (2.3.95+), runtime logging, and window visibility.'
