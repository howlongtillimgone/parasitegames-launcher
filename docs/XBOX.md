# Installing on an Xbox

Testers with an Xbox in Developer Mode can install Blackthorn's Xbox test build from the launcher. The launcher talks
to the console's **Device Portal** over the home network; nothing about the Xbox goes through the studio's server.

## Setting up the console

On the Xbox, in Dev Home: Remote Access Settings turns on Device Portal and sets a user name and password. Dev Home
shows the console's address. The tester enters those in the launcher (the PC build's Build tab, then Set up my Xbox).
The password can be remembered, encrypted for the Windows user (DPAPI); otherwise it's asked for again next time.

## The protocol

Device Portal answers on `https://<address>:11443` with the console's own self-signed certificate.

- **The certificate** is accepted the first time and remembered (its thumbprint). A different certificate at the same
  address later is refused, in case something else is answering there. Forgetting the Xbox clears it.
- **Signing in** is HTTP Basic, with the Device Portal user name and password.
- **CSRF**: the first request (`GET /api/os/info`) gets a `CSRF-Token` cookie. Every request that changes something
  sends it back in an `X-CSRF-Token` header.
- **Installing**: `POST /api/app/packagemanager/package?package=<main package file>` with one multipart upload: the main
  package (`.msix`) first, then its dependencies (`.appx`, e.g. Microsoft.VCLibs). Each part is named after its file.
- **Waiting**: `GET /api/app/packagemanager/state` answers 204 while the Xbox is installing, then 200 when it's done
  (a JSON body with `Success: false` and a `Reason` if it failed).
- **What's installed**: `GET /api/app/packagemanager/packages` lists `InstalledPackages` with each one's
  `PackageFullName`, `PackageRelativeId` and `Version`.
- **Starting it**: `POST /api/taskmanager/app?appid=<base64 of PackageRelativeId>&package=<base64 of PackageFullName>`.

## Where the builds come from

The game's catalog entry names its Xbox releases (`"xbox": {"tag_prefix": "blackthorn-xbox-v", "identity": "Blackthorn"}`).
The launcher asks the bot for the newest one (`GET /launcher/xbox/build`), which answers with short-lived download
links for the package and its dependencies, for testers only. The files are downloaded and checked, then sent to the
console.

The first time a build is on a console, the tester sets its app type to Game in Dev Home, so it gets the console's
full power.

## Testing without an Xbox

The test backend (`tests/test_backend.py`) runs a pretend Device Portal on the port below its own, over plain http,
with the same sign-in, CSRF, upload, state, package list and start. The self-test installs and starts a pretend
package on it.
