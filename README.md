# TLJ Explorer

[![CI](https://github.com/Victor-Gomez/TLJ-Explorer/actions/workflows/ci.yml/badge.svg)](https://github.com/Victor-Gomez/TLJ-Explorer/actions/workflows/ci.yml)
[![Latest Release](https://img.shields.io/github/v/release/Victor-Gomez/TLJ-Explorer?label=release)](https://github.com/Victor-Gomez/TLJ-Explorer/releases/latest)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20Linux-lightgrey.svg)](#download)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

A cross-platform viewer for the game assets of **The Longest Journey** (2000). Browse a TLJ install like a
file tree and preview its images, textures, sounds, videos, 3D models and animations, XRC resource
trees, and static composites of individual rooms.

![TLJ Explorer screenshot](docs/screenshot.avif)

## Download

Pre-built binaries for **Windows (x64)** and **Linux (x64)** are available on the **[Releases](https://github.com/Victor-Gomez/TLJ-Explorer/releases/latest)** page. They are framework-dependent and require the **[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)** on Windows (or **[.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)** on Linux).

1. Download and extract the archive for your operating system (`TLJExplorer-v*-win-x64.zip` or `TLJExplorer-v*-linux-x64.tar.gz`).
2. Launch `TLJExplorer.exe` (Windows) or `./TLJExplorer` (Linux).
3. Select your *The Longest Journey* installation directory (via **File → Open Folder** or by simply dragging and dropping the folder onto the application window).

*(Optional)* For animated room overlays and Smacker/Bink video decoding, place a static `ffmpeg` executable into an `ffmpeg/` subfolder next to the binary, or configure its path under **Options → Settings → External Tools**.

## Features

- **Full-install browsing.** Reads `.xarc` archives recursively, grafts the friendly names and
  location hierarchy that live inside each archive's `.xrc` back into the tree.
- **Image preview.** Decodes `.xmg` (block-coded YUV/RGB with color-key transparency) and `.tm`
  (palette-indexed texture atlases, including mip levels).
- **Sound playback.** Plays `.isn`/`.iss`/`.ovs` clips — the ADPCM and Ogg Vorbis streams are decoded
  in-process to WAV so playback doesn't depend on system codecs.
- **Video preview.** Extracts `.sss` (Smacker) and `.bbb` (Bink) streams and transcodes them to MP4
  on demand via bundled ffmpeg. Optional cyan chroma-key removal for videos with alpha.
- **3D model viewer.** Renders `.cir` skeletal meshes with `.ani` animation playback (Silk.NET /
  OpenGL). Skin combo picks a `.tm` texture atlas per material.
- **Scene composite.** Click a room folder ("April's Room", etc.) and get a rendered still of the
  scene: backdrop plus every visible sprite and animated overlay at its authored position, mirroring
  the room as the player sees it on entry.
- **Structural dumps.** BIFF, XRC, CIR, and ANI records can be rendered as indented text trees for
  reverse-engineering and debugging.
- **Update checks.** Optionally asks GitHub whether a newer release exists, then links you to it.
  Off until you say yes (see [Updates](#updates)).

## Building

Requires the **.NET 10 SDK**. Builds and runs on Windows and Linux (Avalonia UI).

```
dotnet build TLJExplorer.sln
dotnet run --project src/TLJExplorer
```

The scene viewer's animated overlays are extracted via ffmpeg, which the app expects to find at
`ffmpeg/ffmpeg.exe` (Windows) or `ffmpeg/ffmpeg` (Linux/macOS) next to the built binary. Drop a static
ffmpeg build there, install it via your platform's usual channel and point `AppSettings.FfmpegPath` at
it, or set the path from Options → Settings → External Tools.

Sound and video playback are backed by [LibVLC](https://www.videolan.org/vlc/libvlc.html). The Windows
build bundles it via NuGet; on Linux, install it from your distro's package manager (e.g.
`sudo apt install libvlc-dev vlc` on Debian/Ubuntu) since there's no redistributable NuGet package for
it on that platform.

## Project layout

- `src/TLJExplorer.Core/` — format decoders and virtual filesystem. Engine-agnostic; no UI framework, no GL.
  - `Formats/` — XMG, TM, XRC, CIR, ANI, ISN, Ogg, BIFF, hex-dump.
  - `FileSystem/` — `.xarc` archive reader plus the virtual tree built from it.
  - `Settings/` — persisted user preferences.
- `src/TLJExplorer/` — Avalonia UI.
  - `MainWindow.axaml` + code-behind — the browser, previewer, and scene viewer.
  - `Rendering/` — the OpenGL model renderer, skeleton posing, and scene compositor.
  - `Services/` — resource loading, ffmpeg driver, temp-file scratch dir, model catalog.
  - `ViewModels/` — the lazy tree-view wrapper around the virtual filesystem.

## Updates

**Help → Check for Updates** compares this build's version against the latest GitHub release and, if
there's a newer one, offers to open its release page. Nothing is ever downloaded, extracted or
replaced for you — releases ship as self-contained archives, so upgrading means unzipping the new one
yourself.

On first launch the app asks once whether to also check automatically at startup, and remembers the
answer either way; change it later under **Options → Settings → Updates**. When enabled, a startup
check contacts `github.com` at most once a day and reads only the latest release number. Forks can
point the check at their own repository via the `ReleaseFeedUrl` setting in `settings.json` — the
About box's links follow it too.

**Help → About** reports the exact version and commit the build came from, plus whether ffmpeg and
LibVLC actually resolved on this machine; *Copy Diagnostics* puts all of it on the clipboard for a bug
report.

## Diagnostics

Toggle **Options → Dump Scene Diagnostics** to write a per-scene table (every item's subtype,
`enabled` flag, position, asset filename, and every item-enable script call) to
`TLJExplorer_last_scene_items.txt` in the OS temp folder each time a scene folder is opened. Useful
when a room renders the wrong sprite or picks a mid-animation frame.

**Help → Open Log File** opens the app's own log (`TLJExplorer.log` in the OS temp folder).

## Status

The scene viewer is best-effort. It approximates "what the player sees on entry" by treating each
`Item`'s XRC `enabled` flag plus any item-enable command reachable from an on-enter or on-loop script
as visible. Scripts with conditional branches are always taken, so some scenes will show slightly more
than the game does at the moment you walk in.

## Acknowledgements

None of this would exist without the reverse-engineering work of two prior efforts:

- **[TLJView by Deniz Oezmen](https://oezmen.eu/)** — the original Delphi-based asset browser that
  worked out the shape of most of the container and image formats used here (XARC, XRC, XMG, TM,
  CIR, ANI, ISN). Every decoder in `TLJExplorer.Core/Formats/` builds directly on that foundation.
- **[ScummVM](https://www.scummvm.org/)** and its Stark engine — the open-source reimplementation
  of the TLJ engine. Their `engines/stark/` code was invaluable for understanding the XRC resource
  tree (Items, Anims, Scripts, Commands), the audio ADPCM variants, and the scene composition rules
  that the scene viewer here tries to approximate.

Thanks to both projects and everyone who has contributed to them.

The UI icons are from **[Lucide](https://lucide.dev)** (ISC licensed).

## License

This project is licensed under the [MIT License](LICENSE).
