# The Microsoft Store

The plan: list the launcher's normal installer in the Microsoft Store, as a Win32 app (an EXE submission). Players
then find it in the Store, install it from there without any "unknown publisher" warning, and the launcher keeps
updating itself as it does now.

## Why the EXE route, not MSIX

- The Store accepts an EXE or MSI installer hosted on your own server, as long as it installs silently (ours does:
  `/VERYSILENT`) and the file at its address never changes (the bot's per-version download address,
  `https://launcher.parasitegames.studio/launcher/download/<version>`, serves exactly one file per version).
- The Store doesn't re-sign EXE installers: the installer and the programs inside it must be code-signed with a
  certificate from a trusted authority. Azure Artifact Signing qualifies, and `installer\make_installer.ps1` already
  signs everything once it's set up (see Blackthorn's `Tools\installer\SIGNING.md`).
- An MSIX package would be signed by the Store instead, but it runs in a container: the games the launcher installs
  would land in the container's private copy of the registry, and the launcher's self-update and "start with Windows"
  would have to change. Not worth it while the EXE route works.

## Steps

1. **Code signing** (Azure Artifact Signing, as an individual). Make a signed installer.
2. **A Store developer account**, free for individuals (Microsoft dropped the fee in 2025). Sign up from the Store's
   "Get started for free" page with a personal Microsoft account; it checks an ID and a selfie. Some older Microsoft
   pages still mention a $19 fee: that's the old sign-up flow.
3. **Reserve the name** "ParasiteGames Launcher" in Partner Center, and fill in the listing: description, screenshots
   (the self-test's pictures work), the privacy policy (`https://home.parasitegames.studio/privacy/`), age rating.
4. **The package**: the installer's address (the per-version download) and its install switches
   (`/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-`).
5. Submit. Certification takes up to a few business days.

Each new launcher version: a new submission with the new version's address. Players who already have it update
through the launcher itself, as now.
