# winget

With the launcher in winget's community repository, anyone can install it with:

```powershell
winget install ParasiteGames.Launcher
```

## A new version

1. Publish the launcher as usual (`installer\make_installer.ps1`, then `tools\publish.ps1 -What launcher`).
2. `tools\make_winget.ps1 -Version <version>` writes the three manifests into
   `winget\manifests\p\ParasiteGames\Launcher\<version>\`, with the installer's SHA-256 and its per-version address
   (`https://launcher.parasitegames.studio/launcher/download/<version>`, which always serves that exact file).
3. Submit them as a pull request to [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs), with the same
   folder layout. With the GitHub CLI:

```powershell
gh repo fork microsoft/winget-pkgs --clone=false
# then, in a clone of your fork: copy the version's folder to manifests\p\ParasiteGames\Launcher\<version>\,
# commit it on a new branch, push, and:
gh pr create --repo microsoft/winget-pkgs --title "New version: ParasiteGames.Launcher version <version>"
```

Microsoft's checks validate the manifests, download the installer, compare its checksum, scan it and try installing
it. A reviewer merges it, usually within a few days. The launcher updates itself afterwards, so winget only needs each
new version for people who install fresh or run `winget upgrade`.

The installer must stay at its address with the same checksum, so a published version's release on GitHub must not be
replaced.
