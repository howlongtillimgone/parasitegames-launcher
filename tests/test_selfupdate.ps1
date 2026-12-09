# The launcher updating itself, end to end, against tests/test_backend.py (running on 8799):
# the installed launcher finds a newer launcher release in the (pretend) repo, downloads it, checks it, runs its
# installer quietly and comes back as the new version. Needs dist\ParasiteGamesLauncher_Setup_<new>.exe and the old
# version installed. Shows the launcher window for a few seconds.
#   tests\test_selfupdate.ps1 -New 1.0.1
param([Parameter(Mandatory = $true)][string]$New, [string]$Api = 'http://localhost:8799')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
$setup = Get-Item "$root\dist\ParasiteGamesLauncher_Setup_$New.exe"
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{9B1E4C2A-5D3F-4E8B-A1C7-2F6D8E0B4A93}_is1'
$dir = (Get-ItemProperty $key).InstallLocation
$exe = Join-Path $dir 'ParasiteGamesLauncher.exe'
$before = (Get-Item $exe).VersionInfo.ProductVersion
"installed: $before"

# the pretend repo: the Blackthorn build plus launcher-v<new>
$rel = @(Get-Content "$PSScriptRoot\work\releases.json" -Raw | ConvertFrom-Json)
$rel += [pscustomobject]@{ tag = "launcher-v$New"; name = "Launcher $New"; notes = 'self-update test'; published = (Get-Date).ToUniversalTime().ToString('o')
    assets = @(@{ name = $setup.Name; path = $setup.FullName; sha256 = (Get-FileHash $setup.FullName -Algorithm SHA256).Hash.ToLower() }) }
Invoke-RestMethod "$Api/launcher/test/set" -Method Post -ContentType 'application/json' -Body (@{ releases = $rel } | ConvertTo-Json -Depth 6) | Out-Null

$data = Join-Path $env:TEMP "pg_launcher_selfupdate_test"
Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
$p = Start-Process $exe -ArgumentList '--api', $Api, '--data', $data -PassThru
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]
$win = $null
for ($i = 0; $i -lt 40 -and -not $win; $i++) {
    Start-Sleep -Milliseconds 250
    $win = $A::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children,
        (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $p.Id)))
}
if (-not $win) { throw "the launcher's window didn't appear" }
$btn = $null
for ($i = 0; $i -lt 60 -and -not $btn; $i++) {   # the banner shows once the launcher has asked the bot
    Start-Sleep -Milliseconds 250
    $btn = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, 'Update now')))
    if ($btn -and $btn.Current.IsOffscreen) { $btn = $null }
}
if (-not $btn) { $p.CloseMainWindow() | Out-Null; throw "no 'Update now' banner" }
"banner shown: pressing Update now"
$btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
if (-not $p.WaitForExit(60000)) { throw "the old launcher didn't close for the update" }
"old launcher closed (exit $($p.ExitCode))"
$back = $null
for ($i = 0; $i -lt 120 -and -not $back; $i++) {
    Start-Sleep -Milliseconds 500
    $back = Get-Process ParasiteGamesLauncher -ErrorAction SilentlyContinue | Where-Object { $_.Id -ne $p.Id } | Select-Object -First 1
}
$after = (Get-Item $exe).VersionInfo.ProductVersion
"installed now: $after; relaunched: $([bool]$back)"
Get-Content (Join-Path $data 'launcher.log') | Select-String 'launcher update|download|checksum' | ForEach-Object { "  log: $($_.Line)" }
if ($back) { Start-Sleep 2; $back.CloseMainWindow() | Out-Null }
# put the repo back as it was
Invoke-RestMethod "$Api/launcher/test/set" -Method Post -ContentType 'application/json' -Body (@{ releases = @($rel | Select-Object -SkipLast 1) } | ConvertTo-Json -Depth 6) | Out-Null
if ($after -ne $New -or -not $back) { throw "self-update FAILED" }
"self-update PASSED: $before -> $after"
