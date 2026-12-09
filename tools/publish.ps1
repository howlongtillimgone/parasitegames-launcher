# Publishes to the private GitHub releases repo, where the launcher gets its builds (through the bot).
# Uses the GitHub CLI (gh) and git, signed in once with:  gh auth login --web   (your browser; no token files)
#
#   tools\publish.ps1 -What blackthorn-pc                      the newest Blackthorn installer in BlackthornUnity\Build\Installer
#   tools\publish.ps1 -What blackthorn-pc -Notes "- New ward`n- Fixes"
#   tools\publish.ps1 -What launcher                           the newest launcher installer in dist\
#   tools\publish.ps1 -What blackthorn-xbox                    the newest Xbox package in BlackthornUnity\Build\XboxPackage (with the
#                                                              packages it needs): testers install it on a Dev Mode Xbox from the launcher
#   tools\publish.ps1 -What catalog                            commits tools\catalog.json (the game list) and tools\media (gallery pictures)
#   tools\publish.ps1 -What status                             what's in the repo: catalog.json and the newest releases
#   -Prerelease marks a release as a pre-release on GitHub (the launcher still offers it: delete or draft it to hold it back)
#
# Smaller updates (launcher 1.5): a Blackthorn release also gets a file list and a pack, made from the build folder
# (BlackthornUnity\Build\Chapter1, or -BuildDir) by the launcher's --make-delta. The pack holds only the parts of files
# that weren't in the last release's pack, so after the first one it's small; launchers download just what changed.
# The build folder must be the one the installer was made from (nothing in it newer than the installer), else only the
# installer is published. -NoDelta publishes the installer alone. Keep the older releases: newer packs point into them
# (if one is deleted, launchers fall back to the whole installer).
#
# The repo comes from the bot's config.json > launcher > repo (or -Repo owner/name). Its local copy for catalog.json is
# releases-repo\ next to this folder's README (kept out of the launcher's own files).
param(
    [Parameter(Mandatory = $true)][ValidateSet('blackthorn-pc', 'blackthorn-xbox', 'launcher', 'catalog', 'status')][string]$What,
    [string]$File,
    [string]$Version,
    [string]$Notes = '',
    [switch]$Prerelease,
    [string]$Repo,
    [string]$BuildDir,
    [switch]$NoDelta
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
$botConfig = "$root\..\BlackthornUnity\Tools\discord\bot\config.json"
if (-not $Repo) { $Repo = (Get-Content $botConfig -Raw | ConvertFrom-Json).launcher.repo }
if ($Repo -notmatch '^[\w.-]+/[\w.-]+$') { throw "Set the repo first: config.json > launcher > repo = ""owner/name"" (or pass -Repo owner/name)" }

# git and gh: installed by winget into Program Files (a window opened before the install doesn't have them on PATH yet)
foreach ($d in "$env:ProgramFiles\Git\cmd", "$env:ProgramFiles\GitHub CLI") { if ((Test-Path $d) -and ($env:Path -notlike "*$d*")) { $env:Path += ";$d" } }
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw "The GitHub CLI isn't installed (winget install GitHub.cli)" }
& gh auth status *> $null
if ($LASTEXITCODE -ne 0) { throw "Not signed in to GitHub: run  gh auth login --web  once (it opens your browser)" }

function Invoke-Gh { & gh @args; if ($LASTEXITCODE -ne 0) { throw "gh $($args[0]) $($args[1]) failed (exit $LASTEXITCODE)" } }
function Invoke-Git { & git @args; if ($LASTEXITCODE -ne 0) { throw "git $($args[0]) failed (exit $LASTEXITCODE)" } }

if ($What -eq 'status') {
    "repo: https://github.com/$Repo"
    $cat = & gh api "repos/$Repo/contents/catalog.json" --jq '.sha' 2>$null
    "catalog.json: $(if ($LASTEXITCODE -eq 0) { "there ($($cat.Substring(0, 7)))" } else { 'not there yet (publish.ps1 -What catalog)' })"
    & gh release list --repo $Repo --limit 10
    return
}

if ($What -eq 'catalog') {
    $null = Get-Content "$PSScriptRoot\catalog.json" -Raw | ConvertFrom-Json   # (must be valid JSON)
    $clone = "$root\releases-repo"
    & gh auth setup-git *> $null   # git uses gh's sign-in for github.com
    if (-not (Test-Path "$clone\.git")) { Invoke-Gh repo clone $Repo $clone }
    Invoke-Git -C $clone pull --ff-only --quiet
    if (-not (& git -C $clone config user.email)) {
        # commits are signed with GitHub's private no-reply address, never a real e-mail
        $me = & gh api user | ConvertFrom-Json
        Invoke-Git -C $clone config user.name $me.login
        Invoke-Git -C $clone config user.email "$($me.id)+$($me.login)@users.noreply.github.com"
    }
    Copy-Item "$PSScriptRoot\catalog.json" "$clone\catalog.json" -Force
    if (Test-Path "$PSScriptRoot\media") { Copy-Item "$PSScriptRoot\media" $clone -Recurse -Force }   # gallery pictures (tools\media\<game>\...)
    if (-not (& git -C $clone status --porcelain)) { "catalog.json and the pictures are already up to date in $Repo"; return }
    Invoke-Git -C $clone add catalog.json
    if (Test-Path "$clone\media") { Invoke-Git -C $clone add media }
    Invoke-Git -C $clone commit --quiet -m "Update the launcher's game list and pictures"
    Invoke-Git -C $clone push --quiet
    "catalog.json pushed ($(& git -C $clone rev-parse --short HEAD)). The bot picks it up within 5 minutes."
    return
}

if (-not $File -and $What -eq 'blackthorn-xbox') {
    $pkgDir = Get-ChildItem "$root\..\BlackthornUnity\Build\XboxPackage" -Directory -Filter 'Blackthorn_*_Test' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $pkgDir) { throw "No Xbox package in BlackthornUnity\Build\XboxPackage: make one with Tools\xbox\package.ps1" }
    $File = (Get-ChildItem $pkgDir.FullName -Filter '*.msix' | Select-Object -First 1).FullName
    if (-not $File) { throw "No .msix in $($pkgDir.FullName)" }
}
if (-not $File) {
    $dir, $pattern = if ($What -eq 'launcher') { "$root\dist", 'ParasiteGamesLauncher_Setup_*.exe' } else { "$root\..\BlackthornUnity\Build\Installer", 'Blackthorn_TestBuild_*_Setup.exe' }
    $File = (Get-ChildItem $dir -Filter $pattern | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
    if (-not $File) { throw "No installer found in $dir" }
}
$f = Get-Item $File
if (-not $Version) {
    $m = [regex]::Match($f.Name, '_(\d+(\.\d+)+)(_|\.exe)')
    if (-not $m.Success) { throw "Couldn't read the version from $($f.Name): pass -Version" }
    $Version = $m.Groups[1].Value
}
$tag = if ($What -eq 'launcher') { "launcher-v$Version" } elseif ($What -eq 'blackthorn-xbox') { "blackthorn-xbox-v$Version" } else { "blackthorn-pc-v$Version" }
$title = if ($What -eq 'launcher') { "Launcher $Version" } elseif ($What -eq 'blackthorn-xbox') { "Blackthorn $Version (Xbox test build)" } else { "Blackthorn $Version (PC test build)" }
$sha = (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLower()
"publishing $($f.Name) ($([math]::Round($f.Length / 1MB)) MB) to $Repo as $tag"

$all = & gh api "repos/$Repo/releases?per_page=100" | ConvertFrom-Json
if ($all | Where-Object tag_name -eq $tag) { throw "$tag is already in the repo (maybe as a draft). Delete it on GitHub first, or publish a new version." }

# ---- the Xbox package's dependencies (x64): they go up with it, and the launcher sends them to the Xbox with it ----
$extra = @()
if ($What -eq 'blackthorn-xbox') {
    $deps = Get-ChildItem (Join-Path $f.DirectoryName 'Dependencies\x64') -Filter '*.appx' -ErrorAction SilentlyContinue
    if (-not $deps) { throw "No Dependencies\x64 next to $($f.Name): the Xbox needs them" }
    $extra += $deps.FullName
    "with $($deps.Count) dependency package(s): $(($deps.Name) -join ', ')"
}

# ---- smaller updates: the file list and the pack (the PC build) ----
if ($What -eq 'blackthorn-pc' -and -not $NoDelta) {
    $delta = $null
    if (-not $BuildDir) { $BuildDir = "$root\..\BlackthornUnity\Build\Chapter1" }
    $launcherExe = "$root\bin\ParasiteGamesLauncher.exe"
    $newest = if (Test-Path "$BuildDir\Blackthorn.exe") { Get-ChildItem $BuildDir -Recurse -File | Sort-Object LastWriteTime -Descending | Select-Object -First 1 } else { $null }
    if (-not $newest) { "no build in ${BuildDir}: publishing the installer only (testers download all of it)" }
    elseif ($newest.LastWriteTime -gt $f.LastWriteTime.AddMinutes(1)) { "the build folder changed after the installer was made ($($newest.Name)): publishing the installer only. Make the installer again for a smaller update." }
    elseif (-not (Test-Path $launcherExe)) { "the launcher isn't built (build.ps1): publishing the installer only" }
    else {
        $work = Join-Path $env:TEMP "pg-delta-$Version"
        if (Test-Path $work) { Remove-Item -Recurse -Force $work }
        New-Item -ItemType Directory -Force "$work\prev" | Out-Null
        # the newest released file list (not a pre-release: everyone must be able to fetch the packs it points into)
        $last = $all | Where-Object { $_.tag_name -like 'blackthorn-pc-v*' -and -not $_.draft -and -not $_.prerelease -and ($_.assets | Where-Object name -like '*.files.gz') } |
            Sort-Object { [version](($_.tag_name -replace '^blackthorn-pc-v', '') -replace '[^\d.].*$', '') } -Descending | Select-Object -First 1
        $prev = $null
        if ($last) {
            $listName = ($last.assets | Where-Object name -like '*.files.gz' | Select-Object -First 1).name
            Invoke-Gh release download $last.tag_name --repo $Repo --pattern $listName --dir "$work\prev"
            $prev = "$work\prev\$listName"
            "smaller update: building on $($last.tag_name)'s file list"
        }
        else { "smaller update: the first file list, so its pack holds the whole build (once)" }
        $stamp = [regex]::Match($f.Name, '_(\d{8}-\d{4})_').Groups[1].Value
        $built = if ($stamp) { [datetime]::ParseExact($stamp, 'yyyyMMdd-HHmm', $null).ToString('yyyy-MM-dd HH:mm') } else { '' }
        $terms = "$root\..\BlackthornUnity\Tools\installer\TestBuildTerms.txt"
        $dargs = @('--make-delta', '--dir', "`"$BuildDir`"", '--out', "`"$work`"", '--game', 'blackthorn-pc', '--version', $Version, '--tag', $tag,
            '--extra', "`"TEST BUILD - READ ME.txt=$terms`"", '--display-version', "`"$Version test $stamp`"", '--display-name', "`"Blackthorn Test Build $Version ($built)`"")
        if ($prev) { $dargs += @('--prev', "`"$prev`"") }
        "making the file list and pack (about a minute)..."
        $p = Start-Process $launcherExe -ArgumentList $dargs -Wait -PassThru
        $res = if (Test-Path "$work\blackthorn-pc-$Version.result.json") { Get-Content "$work\blackthorn-pc-$Version.result.json" -Raw | ConvertFrom-Json } else { $null }
        if ($p.ExitCode -ne 0 -or -not $res.ok) { "couldn't make the file list ($($res.error)): publishing the installer only" }
        else {
            $delta = $res
            $extra += $res.list
            if ($res.pack) { $extra += $res.pack }
            "file list: $($res.files) files, $($res.new_chunks) new parts of $($res.chunks); pack $([math]::Round($res.pack_size / 1MB, 1)) MB"
        }
    }
}

# A draft first: no launcher sees it until the files are up and the installer's checksum matches
$args2 = @('release', 'create', $tag, $f.FullName) + $extra + @('--repo', $Repo, '--title', $title, '--notes', $Notes, '--draft')
if ($Prerelease) { $args2 += '--prerelease' }
"uploading..."
Invoke-Gh @args2
$rel = & gh api "repos/$Repo/releases?per_page=100" | ConvertFrom-Json | Where-Object tag_name -eq $tag | Select-Object -First 1
$asset = $rel.assets | Where-Object name -eq $f.Name | Select-Object -First 1
$digest = "$($asset.digest)".Replace('sha256:', '')
if (-not $asset -or $asset.size -ne $f.Length) { throw "the upload didn't complete: the draft is left on GitHub to delete ($($rel.html_url))" }
if ($digest -and $digest -ne $sha) { throw "GitHub's checksum ($digest) doesn't match the file's ($sha): the draft is left on GitHub to delete" }
foreach ($x in $extra) {
    $xi = Get-Item $x
    $xa = $rel.assets | Where-Object name -eq $xi.Name | Select-Object -First 1
    if (-not $xa -or $xa.size -ne $xi.Length) { throw "$($xi.Name) didn't upload completely: the draft is left on GitHub to delete ($($rel.html_url))" }
}
Invoke-Gh release edit $tag --repo $Repo --draft=false | Out-Null
"released ${tag}: https://github.com/$Repo/releases/tag/$tag"
"SHA-256 $sha (GitHub's checksum: $(if ($digest) { 'matches' } else { 'not given' }))"
"The launcher sees it within a minute."
