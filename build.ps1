# Builds the launcher into bin\ParasiteGamesLauncher.exe with Visual Studio's MSBuild (.NET Framework 4.7.2: nothing to install
# on players' PCs).
#
#   .\build.ps1                  builds with the version in src\Properties\AssemblyInfo.cs
#   .\build.ps1 -Version 1.0.1   sets the version first (the installer and the GitHub tag launcher-v1.0.1 follow it)
param([string]$Version)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
if ($Version) {
    if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version looks like 1.0.1" }
    $ai = "$here\src\Properties\AssemblyInfo.cs"
    $t = Get-Content $ai -Raw
    $t = $t -replace 'AssemblyVersion\("[^"]+"\)', "AssemblyVersion(""$Version.0"")" `
            -replace 'AssemblyFileVersion\("[^"]+"\)', "AssemblyFileVersion(""$Version.0"")" `
            -replace 'AssemblyInformationalVersion\("[^"]+"\)', "AssemblyInformationalVersion(""$Version"")"
    Set-Content $ai $t -NoNewline
}
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw "MSBuild not found (Visual Studio or its Build Tools)" }
& $msbuild "$here\src\ParasiteGamesLauncher.csproj" /nologo /v:minimal /p:Configuration=Release /restore:false
if ($LASTEXITCODE -ne 0) { throw "build failed" }
$exe = Get-Item "$here\bin\ParasiteGamesLauncher.exe"
"built: $($exe.FullName) ($([math]::Round($exe.Length / 1KB)) KB), version $($exe.VersionInfo.ProductVersion)"
