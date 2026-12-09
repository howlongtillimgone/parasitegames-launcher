# Makes the launcher's installer in dist\ (Inno Setup 7).
#
#   installer\make_installer.ps1                                  the bot on this PC (http://localhost:8792)
#   installer\make_installer.ps1 -Api https://1.2.3.4.sslip.io    once the bot is hosted (what testers need)
#   installer\make_installer.ps1 -Version 1.0.1                   a new launcher version (sets it, builds, packs)
#   installer\make_installer.ps1 -Unsigned                        skips code signing even when it's set up
#
# Code signing (Azure Artifact Signing): the same set-up as Blackthorn's installer, BlackthornUnity\Tools\installer\
# SIGNING.md and its signing.json. Once that file exists, every run signs the launcher, the uninstaller and the
# installer, and checks the signatures. If signing is set up but can't happen (the tools are missing, or you're not
# signed in to Azure), it stops rather than make an unsigned installer by mistake.
#
# Then publish it for the launchers already out there to update themselves:  tools\publish.ps1 -What launcher
param([string]$Api, [string]$Version, [switch]$Unsigned)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
$signCfg = "$root\..\BlackthornUnity\Tools\installer\signing.json"
$timestamp = 'http://timestamp.acs.microsoft.com'

if (-not $Api) { $Api = (Get-Content "$root\src\launcher.json" -Raw | ConvertFrom-Json).api }
if ($Api -notmatch '^https://' -and $Api -notmatch '^http://(localhost|127\.0\.0\.1)(:\d+)?$') {
    throw "The bot's address must be https (or localhost for testing on this PC): $Api"
}

# ---- signing: find the tools and check the sign-in first, before anything slow (as Blackthorn's make_installer.ps1) ----
$sign = $null
if (-not $Unsigned -and (Test-Path $signCfg)) {
    $signCfg = (Resolve-Path $signCfg).Path
    $cfg = Get-Content $signCfg -Raw | ConvertFrom-Json
    foreach ($k in 'Endpoint', 'CodeSigningAccountName', 'CertificateProfileName') {
        if (-not $cfg.$k -or $cfg.$k -like '<*') { throw "signing.json: fill in $k (see BlackthornUnity\Tools\installer\SIGNING.md), or run with -Unsigned" }
    }
    # The Artifact Signing Client Tools: their plugin for SignTool (x64), and the SignTool that came with them
    $roots = @("${env:ProgramFiles(x86)}\Microsoft", "$env:ProgramFiles\Microsoft", "$env:LOCALAPPDATA\Microsoft") | Where-Object { Test-Path $_ }
    $dlib = $roots | ForEach-Object { Get-ChildItem $_ -Directory -ErrorAction SilentlyContinue | Where-Object Name -match 'Signing' } |
        ForEach-Object { Get-ChildItem $_.FullName -Recurse -Filter Azure.CodeSigning.Dlib.dll -ErrorAction SilentlyContinue } |
        Where-Object { $_.FullName -match '\\x64\\' -or $_.Directory.Name -notmatch 'x86|arm' } | Select-Object -First 1 -ExpandProperty FullName
    if (-not $dlib) { throw "signing.json is set up, but the Artifact Signing Client Tools aren't installed (SIGNING.md, step 8). Or run with -Unsigned" }
    $signtool = @(Get-ChildItem (Split-Path $dlib) -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName) +
        @(Get-ChildItem (Split-Path (Split-Path $dlib)) -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue | Where-Object FullName -match 'x64' | Select-Object -ExpandProperty FullName) +
        @(Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue | Where-Object FullName -match '\\x64\\' | Sort-Object FullName -Descending | Select-Object -ExpandProperty FullName) |
        Select-Object -First 1
    if (-not $signtool) { throw "no SignTool found (it comes with the Artifact Signing Client Tools)" }
    # Signed in to Azure? (the plugin runs "az" itself, so its folder goes on PATH for this run)
    $az = (Get-Command az.cmd -ErrorAction SilentlyContinue).Source
    if (-not $az) { $az = @("$env:ProgramFiles\Microsoft SDKs\Azure\CLI2\wbin\az.cmd", "${env:ProgramFiles(x86)}\Microsoft SDKs\Azure\CLI2\wbin\az.cmd") | Where-Object { Test-Path $_ } | Select-Object -First 1 }
    if (-not $az) { throw "the Azure CLI isn't installed (SIGNING.md, step 8)" }
    $env:PATH = (Split-Path $az) + ';' + $env:PATH
    $who = & $az account show --query user.name -o tsv 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $who) { throw "not signed in to Azure: run 'az login' once, then try again" }
    $sign = @{ tool = $signtool; dlib = $dlib }
    "signing as $who with $($cfg.CodeSigningAccountName) / $($cfg.CertificateProfileName)"
}
elseif (-not $Unsigned) { "no signing.json: the installer won't be signed (BlackthornUnity\Tools\installer\SIGNING.md says how to set it up)" }

function Invoke-Sign([string[]]$files) {
    & $sign.tool sign /fd SHA256 /tr $timestamp /td SHA256 /dlib $sign.dlib /dmdf $signCfg @files | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "signing failed (exit $LASTEXITCODE): see SignTool's messages above" }
}

function Test-Signed([string]$file) {
    $s = Get-AuthenticodeSignature $file
    if ($s.Status -ne 'Valid') { throw "$file isn't validly signed ($($s.Status): $($s.StatusMessage))" }
    return $s.SignerCertificate.Subject
}

# ---- the launcher ----
& "$root\build.ps1" -Version $Version
if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "build failed" }
$exe = Get-Item "$root\bin\ParasiteGamesLauncher.exe"
$ver = $exe.VersionInfo.ProductVersion
if ($sign) {
    "signing the launcher..."
    Invoke-Sign @($exe.FullName)
    $null = Test-Signed $exe.FullName
}

$stage = "$root\obj\installer"
New-Item -ItemType Directory -Force $stage | Out-Null
@{ _about = "Where the launcher finds the ParasiteGames bot."; api = $Api.TrimEnd('/') } | ConvertTo-Json | Set-Content "$stage\launcher.json" -Encoding utf8

# ---- the installer ----
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe", "$env:ProgramFiles\Inno Setup 7\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 7 isn't installed (jrsoftware.org)" }
$isccArgs = @('/Q', "/DAppVer=$ver", "/DStage=$stage")
if ($sign) {
    # Inno Setup signs the uninstaller and the installer itself with this command ($q is a quote, $f the file)
    $isccArgs += '/DSign=1'
    $isccArgs += ('/Sartifact=$q' + $sign.tool + '$q sign /fd SHA256 /tr ' + $timestamp + ' /td SHA256 /dlib $q' + $sign.dlib + '$q /dmdf $q' + $signCfg + '$q $f')
}
& $iscc @isccArgs "$PSScriptRoot\Launcher.iss"
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed (exit $LASTEXITCODE)" }

$out = Get-Item "$root\dist\ParasiteGamesLauncher_Setup_$ver.exe"
"installer: $($out.FullName)"
"size: {0:N1} MB, launcher $ver, bot address $Api" -f ($out.Length / 1MB)
"SHA-256: " + (Get-FileHash $out.FullName -Algorithm SHA256).Hash
if ($sign) { "signed by: " + (Test-Signed $out.FullName) } else { "not signed" }
