# Smaller updates

A PC build's release can carry two files next to its installer:

- `<game>-<version>.files.gz`: the **file list**. Every file of the build, cut into chunks by content, with each chunk's
  hash and where it can be downloaded.
- `<game>-<version>.pack`: the **pack**. The chunks that no earlier release's pack already has.

With them, an update downloads only the chunks a player doesn't have yet. Without them (or if anything goes wrong),
the launcher downloads the whole installer, exactly as before.

## Cutting files into chunks

Files are cut with content-defined chunking (FastCDC), so an insertion in the middle of a file only changes the chunks
around it, not every chunk after it.

- Chunk sizes: at least 16 KiB, about 64 KiB on average, at most 256 KiB.
- A 64-bit gear hash rolls over the bytes: `h = (h << 1) + Gear[byte]`. The gear table is 256 values from splitmix64,
  seeded with `0x5061726173697465` ("Parasite"), so the packer and every launcher cut files the same way.
- Before the average size, a cut needs the top 18 bits of `h` to be zero; after it, the top 14 bits (so chunks lean
  towards the average). The first 16 KiB of a chunk are skipped.
- A chunk's hash is the first 16 bytes of its SHA-256, in hex.

## The file list

Gzipped JSON:

```json
{
  "v": 1, "game": "blackthorn-pc", "version": "1.0.13.0", "tag": "blackthorn-pc-v1.0.13.0",
  "display_version": "1.0.13.0 test 20261209-1200", "display_name": "Blackthorn Test Build 1.0.13.0 (2026-12-09 12:00)",
  "packs": ["blackthorn-pc-v1.0.12.0", "blackthorn-pc-v1.0.13.0"],
  "chunks": [["3f2a…", 1, 7340032, 41211, 65536], …],
  "files": [["Blackthorn_Data/level0", 1234567, "sha256 of the whole file", [0, 1, 2]], …]
}
```

- `packs`: release tags. Each of those releases has one `.pack`.
- `chunks`: `[hash, pack index, offset in that pack, stored length, raw length]`. A stored length of 0 means the chunk
  is kept as it is (deflating didn't make it smaller); otherwise it's raw DEFLATE.
- `files`: `[path with "/", size, SHA-256 of the whole file, chunk indexes in order]`.
- `display_version` and `display_name` are what Windows' Installed apps shows, as the installer would set them.

## Making them (publishing)

`tools\publish.ps1 -What blackthorn-pc` runs the launcher's own packer:

```powershell
ParasiteGamesLauncher.exe --make-delta --dir <build folder> --out <folder> --game blackthorn-pc --version 1.0.13.0 `
    --tag blackthorn-pc-v1.0.13.0 --prev <last release's .files.gz> --extra "TEST BUILD - READ ME.txt=<file>" `
    --display-version "..." --display-name "..."
```

Chunks the previous list already has keep pointing into the older packs, so a new pack only holds new chunks. The very
first list's pack holds the whole build once. Older releases must stay on GitHub: newer lists point into their packs.
`--make-delta` writes `<game>-<version>.result.json` with what it did (or the error) and exits with 0 or 1.

## Applying an update (or Verify files)

1. Ask the bot for the build's file list (`GET /launcher/files`), download it and check it's for this game and version.
2. Cut every installed file the same way, and note which chunks this PC already has, and each file's chunk list.
3. Files whose chunk lists already match stay as they are. The rest are rebuilt. Files the new build doesn't have go,
   but only ones a previous build put there (the installed build's file list, or the files the last smaller update
   remembered): anything else in the folder, such as a player's screenshots, stays.
4. Download the missing chunks: for each pack, one signed link (`GET /launcher/files/pack`), then HTTP range requests,
   joining neighbouring chunks into one request (gaps up to 64 KiB, requests up to 32 MiB). Downloaded chunks go into a
   store (`got.bin` and `got.idx`), so a stopped download carries on where it stopped. Background downloads stop here.
5. If more than 85% of the installer's size would be downloaded, use the installer instead.
6. Build the changed files in a folder next to the game (`<game folder>.pg-update`), each from local chunks and
   downloaded ones, and check each file's SHA-256.
7. Swap them in: the old files move aside to `<game folder>.pg-old` first, and go back if anything fails.
8. Update the version Windows shows, and remember the files (so the launcher's uninstall can remove files the
   installer's uninstaller doesn't know about).

Installs for all users (in Program Files) always use the installer, because the launcher runs without admin rights.
