# PhotoMerge for Windows

The same app as the Mac one in [`../app`](../app) — merge duplicate photos, fix their
dates, time zones and places, save a clean library or tidy in place — as a native
Windows program. It is a port of the Swift sources, file for file, to C#:

| | |
|---|---|
| `src/PhotoMerge.Core` | the engine: catalog, reading, duplicate matching, dates and places, saving, tidying. No UI. |
| `src/PhotoMerge.App` | the window (Avalonia), one file per pane in `Views/`, on a small toolkit in `Kit/` |
| `tests/PhotoMerge.Tests` | the Mac app's test suite, ported; a console program (716 checks, as on the Mac) |
| `Resources/`, `tools/i18n.py` | the Simplified Chinese table and the tool that builds and checks it |

## Using it

Unzip `PhotoMerge-<version>-win-x64.zip` anywhere and run `PhotoMerge.exe`. Windows 10
or 11, 64-bit; nothing to install. The app is not signed (an open-source project's
choice: no paid certificate), so SmartScreen may ask the first time: **More info → Run
anyway**. `Read me first.txt` in the zip says the same in plain text, with the three
steps. Each release lists the zip's SHA-256 (`build.ps1` writes it next to the zip).

English or Simplified Chinese: the **Language · 语言** menu, or it follows Windows' display
language.

Your originals are only read. What the app learns and what you decide is kept in
`%LOCALAPPDATA%\PhotoMerge`. Tidy in place moves extra copies to the Recycle Bin;
copies on a drive that has none (a network share, a memory card) are left where they are.

## Building it

Needs the [.NET 11 SDK](https://dotnet.microsoft.com/download).

    dotnet run --project tests/PhotoMerge.Tests        # the engine's tests
    dotnet run --project src/PhotoMerge.App            # run the app
    ./build.ps1                                        # dist/PhotoMerge-<version>-win-x64.zip (+ .sha256)
    python3 tools/i18n.py sync && python3 tools/i18n.py check   # the Chinese table

`build.ps1` downloads ExifTool and FFmpeg into the package (see `THIRD-PARTY.md`).

The Chinese table, `Resources/zh-Hans.json`, is generated: it is the Mac app's
`app/Resources/zh-Hans.json` with the Windows wording put in ("the Recycle Bin",
"File Explorer", "Ctrl+Z"), plus the Windows-only sentences in
`Resources/zh-Hans.win.json`. Edit those two, never the generated file.
The engine and the window also build and run on macOS and Linux, which is how most
of the port was developed; the Recycle Bin is the one Windows-only part.

Every push that touches `win/` is built and tested on Windows by
`.github/workflows/windows.yml`, which also keeps the zip as a build artifact.

## Where it differs from the Mac app

- No "Add my Photos library" button: there is no Apple Photos library on Windows. A
  Photos library copied from a Mac can still be added as a folder.
- Photos are decoded by ImageMagick rather than Apple's ImageIO, and video frames by
  FFmpeg rather than AVFoundation. A catalog made on one system should not be carried
  to the other: the two decoders do not give bit-identical pixels.
- Shortcuts are the Windows ones (Ctrl+Z, Ctrl+R, F1 …) and the menu is in the window.
- Switching language redraws the whole window: what the engine holds (groups, choices,
  a save under way) carries on, but a pane's own state — a scroll position, a half-typed
  place — starts afresh. The Mac app keeps those too.
- *Fill in* selects with click, Ctrl-click and Shift-click; there is no dragging a box.
- A copy on a drive with no Recycle Bin (a network share, a memory card) is left where
  it is rather than deleted, and the app says so.
