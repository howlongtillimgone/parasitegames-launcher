# Writes the winget manifests for a launcher version, so it installs with:  winget install ParasiteGames.Launcher
#
#   tools\make_winget.ps1 -Version 1.5.0
#
# They go in winget\manifests\p\ParasiteGames\Launcher\<version>\ (the same layout as microsoft/winget-pkgs). The
# installer's address is the bot's per-version download (https://launcher.parasitegames.studio/launcher/download/<v>),
# which always answers with that version's file, and the checksum is the published installer's in dist\.
# Submitting them is a pull request to github.com/microsoft/winget-pkgs (Microsoft checks it, scans the installer and
# tries installing it); see docs\WINGET.md.
param([Parameter(Mandatory = $true)][string]$Version, [string]$LicenseUrl = 'https://github.com/howlongtillimgone/parasitegames-launcher/blob/main/LICENSE')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
$installer = "$root\dist\ParasiteGamesLauncher_Setup_$Version.exe"
if (-not (Test-Path $installer)) { throw "No ${installer}: build it with installer\make_installer.ps1 -Version $Version" }
$sha = (Get-FileHash $installer -Algorithm SHA256).Hash.ToUpper()
$id = 'ParasiteGames.Launcher'
$out = "$root\winget\manifests\p\ParasiteGames\Launcher\$Version"
New-Item -ItemType Directory -Force $out | Out-Null
$schema = '1.28.0'
$head = "# Created with ParasiteGames' tools\make_winget.ps1`n"

Set-Content "$out\$id.yaml" -Encoding utf8 -Value ($head + @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $Version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: $schema
"@)

Set-Content "$out\$id.installer.yaml" -Encoding utf8 -Value ($head + @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $Version
MinimumOSVersion: 10.0.17134.0
InstallerType: inno
Scope: user
InstallModes:
- interactive
- silent
- silentWithProgress
UpgradeBehavior: install
ProductCode: '{9B1E4C2A-5D3F-4E8B-A1C7-2F6D8E0B4A93}_is1'
ReleaseDate: $(Get-Date (Get-Item $installer).LastWriteTime -Format 'yyyy-MM-dd')
Installers:
- Architecture: neutral
  InstallerUrl: https://launcher.parasitegames.studio/launcher/download/$Version
  InstallerSha256: $sha
ManifestType: installer
ManifestVersion: $schema
"@)

Set-Content "$out\$id.locale.en-US.yaml" -Encoding utf8 -Value ($head + @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $Version
PackageLocale: en-US
Publisher: ParasiteGames
PublisherUrl: https://home.parasitegames.studio/
PublisherSupportUrl: https://home.parasitegames.studio/contact/
PrivacyUrl: https://home.parasitegames.studio/privacy/
PackageName: ParasiteGames Launcher
PackageUrl: https://home.parasitegames.studio/launcher/
License: GPL-3.0
LicenseUrl: $LicenseUrl
Copyright: (c) 2026 ParasiteGames
ShortDescription: RNG Quest and Blackthorn in one launcher, with news, codes, leaderboards and Blackthorn's test builds.
Description: |-
  The ParasiteGames launcher brings the studio's games together on Windows: RNG Quest and the Blackthorn preview open
  straight in Roblox, with the news, live codes, leaderboards and alerts in one place. Blackthorn testers get the PC
  test build there, kept up to date, and can install the Xbox test build on an Xbox in Developer Mode.
Moniker: parasitegames
Tags:
- games
- launcher
- roblox
- blackthorn
- rng-quest
ReleaseNotesUrl: https://home.parasitegames.studio/news/
ManifestType: defaultLocale
ManifestVersion: $schema
"@)
"winget manifests for $Version -> $out"
"installer SHA-256 $sha"
