# PhotoMerge

<img src="app/Resources/AppIcon-1024.png" width="112" align="right" alt="PhotoMerge icon">

**PhotoMerge turns photos scattered over many folders into one clean library on your
Mac or Windows PC: each photo once, named by the day it was taken, with its date and
place written in. Your original folders stay as they are.**

<img src="docs/images/before-after.png" width="800" alt="Before: 42 files in 16 folders, including extra copies. After: 38 files in one library, one per photo, named by date; extra copies left out; a photo with no date keeps its name under Undated.">

*A real run on the drawn sample library in this repository (`app/Tests/known_library.py`).*

## Get started in 3 steps

1. **Download** the one for your computer:

   | | |
   |---|---|
   | **Mac** | **[Download PhotoMerge for Mac](https://github.com/Fatmanzbx/PhotoMerge/releases/download/v1.0.3/PhotoMerge-1.0.3.dmg)** (`PhotoMerge-1.0.3.dmg`). Open it and drag **PhotoMerge** into **Applications**. |
   | **Windows** | **[Download PhotoMerge for Windows](https://github.com/Fatmanzbx/PhotoMerge/releases/download/v1.0.3/PhotoMerge-1.0.3-win-x64.zip)** (`PhotoMerge-1.0.3-win-x64.zip`). Unzip it anywhere and double-click **PhotoMerge.exe**. Nothing to install. |

   The first time you open it, macOS or Windows warns you about it. This happens because
   PhotoMerge is free and open source and isn't signed with a paid certificate, not
   because anything is wrong with it. [Opening it the first time](#opening-it-the-first-time)
   shows the one extra click. Older versions are on the
   [releases page](https://github.com/Fatmanzbx/PhotoMerge/releases).
2. **Add your photos.** Drag in folders, a Google Takeout, an old backup drive, or on a Mac
   click **Add my Photos library**. PhotoMerge only reads them. It shows the duplicates it finds
   and works out dates and places. Looking these over is optional.
3. **Save.** Choose an empty folder and click **Write merged copy**. Before you do, **See
   every file** lists each photo and its new name. Afterwards a summary shows what was
   saved, and **Undo** removes the new library again.

<img src="docs/images/app-duplicates.png" width="800" alt="The Duplicates step: 4 extra copies of 3 photos, the copy kept and why, with a Continue button.">

**Mac:** macOS 14 Sonoma or newer, on Apple silicon. An Intel build is included but hasn't
been tried on an Intel Mac yet. **Windows:** Windows 10 or 11, 64-bit. The Windows version
is new in 1.0.3: its tests run on Windows for every change, but few people have used it
yet. The full walkthrough is in **[Install and use](docs/GUIDE.md)**. It shows the Mac
version; on Windows, read *Recycle Bin* for Trash, *File Explorer* for Finder and *Ctrl*
for ⌘.

## Is it safe for my photos?

- **Nothing changes until you save.** Adding folders, reviewing duplicates and filling in
  dates only reads your files.
- **By default, saving makes a copy.** Your folders aren't touched. Every new file is read
  back and checked against its original before it counts as saved.
- **You see the whole plan first.** *See every file* lists every photo, the name it will
  get, and every extra copy that will be left out. You can save the list as a spreadsheet.
- **Everything can be undone.** Undo removes the files a save wrote, and only files still
  exactly as written. Your choices in the app can be undone with ⌘Z.
- **Removing anything is your choice.** Extra copies go to the Trash only when you press
  a Trash button, and come back with ⌘Z or from the Trash. Moving originals into the new
  library (for a nearly full disk) is a separate option: it asks first and says whether it
  can be undone. Nothing is ever taken out of a Photos library.
- **Offline.** No account, no upload, no network. The code is all here, under the MIT licence.

## What it does

- **Finds duplicates.** Identical files, re-saves, resized and re-compressed copies are
  found and the best copy is kept. Burst shots and edited versions are never merged
  without asking you: you see them side by side and decide.
- **Works out when and where.** It reads the date and place from each photo, from Google
  Takeout's `.json` files and from file names. It fills gaps from photos taken nearby the
  same day, and marks anything worked out that way as an estimate.
- **Keeps Live Photos together**, the still and its short video as one photo.
- **Lets you fill in the rest** by hand: select many photos and give them a day and a
  place (a city name works), all offline.
- **Saves a clean library**: `2021/01/20210110_100000.jpg`, one file per photo, with
  every date field written. Photos with no date keep their own names under `Undated/`.
  Or, if you'd rather not make a new library, **Tidy in place** moves just the extra
  copies to the Trash.

## Opening it the first time

PhotoMerge isn't signed with a paid certificate, so your computer asks you to allow it
once.

### On a Mac

macOS blocks the first launch until you allow it:

- **macOS 15 Sequoia and later:** double-click PhotoMerge and click **Done** in the warning.
  Open **System Settings → Privacy & Security**, scroll down to *Security*, and next to
  *"PhotoMerge" was blocked* click **Open Anyway**. Confirm with your password or Touch ID.
- **macOS 14 Sonoma:** right-click PhotoMerge in Applications, choose **Open**, then click
  **Open** again.

If macOS says the app *"is damaged and can't be opened"*, the download is still
quarantined. Run this once in Terminal, then open it again:

```sh
xattr -d com.apple.quarantine /Applications/PhotoMerge.app
```

### On Windows

If a blue *"Windows protected your PC"* window appears, click **More info**, then **Run
anyway**. If Windows says the file was blocked, right-click `PhotoMerge.exe`, choose
**Properties**, tick **Unblock** at the bottom of the *General* tab, and click **OK**.
`Read me first.txt` in the zip says the same.

Not comfortable with that? You can build the app from this source yourself (below).
Each release also lists the SHA-256 checksum of its downloads.

## Questions

**Will it change my Photos library?** No. PhotoMerge can read it and copy photos out of it,
but it never moves, deletes or edits anything inside it.

**How much disk space does it need?** A copy needs room for the photos you keep (extra
copies aren't copied). The Save step shows how much is needed and how much is free. If
there isn't room, *More options for a full disk* moves originals into the new library
instead, so your disk doesn't fill up.

**Why are my files renamed?** So the library sorts by date in any app or folder view.
The Save step shows a real example before you start, and *See every file* shows every
new name.

**What about photos with no date or place?** They're saved too: undated photos keep their
names under `Undated/`, and photos without a place simply get none written. Filling them
in is optional.

**Is the Windows version the same?** Yes: the same steps, the same safety rules, and
English or Simplified Chinese. Tidy in place moves extra copies to the Recycle Bin; copies
on a drive without one (a network share, a memory card) are left where they are. There's
no Photos library button, since Apple Photos is a Mac app. The small differences are listed in
[`win/README.md`](win/README.md#where-it-differs-from-the-mac-app).

## Build it yourself

```sh
brew install exiftool
cd app
./build.sh        # → build/PhotoMerge.app
./test.sh         # engine tests, headless
open build/PhotoMerge.app
./make_dmg.sh 1.0.3   # universal build for macOS 14+ and dist/PhotoMerge-1.0.3.dmg
```

Needs macOS 14 or later and Xcode (for SwiftUI's macro plugin). See
[`app/README.md`](app/README.md) for how it works inside.

The Windows version needs the .NET 11 SDK; [`win/README.md`](win/README.md) has the
commands (`dotnet run --project tests/PhotoMerge.Tests`, `./build.ps1`).

## Repository

| | |
|---|---|
| [`app/`](app/) | **PhotoMerge.app**, the macOS app (Swift, SwiftUI). Start here. |
| [`win/`](win/) | **PhotoMerge.exe**, the Windows version (C#, Avalonia): the Mac app ported file for file. |
| [`docs/GUIDE.md`](docs/GUIDE.md) | Install and use: the four steps, what each button does, what the app never does. |
| [`CHANGELOG.md`](CHANGELOG.md) · [`review.md`](review.md) | What changed in each release, and the code review that drove 1.0.1. |
| [`app/docs/`](app/docs/) | Its design: plan, roadmap, the lessons it inherited, and technical spikes. |
| [`cli/`](cli/) | The original command-line tool (Python) the app grew out of, with its tests. |
| [`docs/BUILDLOG.md`](docs/BUILDLOG.md) | The story of the first real merge (25,471 files) and every edge case it hit. |
| [`docs/history/`](docs/history/) | The first requirements and plans, and the v0 script. |

## Principles

- **Your originals are safe by default.** Reading and reviewing change no file. Saving
  makes a copy in a new folder unless you choose otherwise.
- **Read beats estimated, and estimated says so.** A guess that looks like a measurement is
  worse than a gap.
- **When the evidence can't decide, you do.** And every decision can be taken back (⌘Z).
- **Offline.** No network, no cloud service, no AI model. Place names come from a list
  inside the app.

## Credits

- Place names: [GeoNames](https://www.geonames.org), licensed under
  [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) (`app/Resources/places.tsv`,
  built by `app/Tools/make_places.py`).
- Writing metadata: [ExifTool](https://exiftool.org) by Phil Harvey, under the Perl
  licence (GPL or Artistic). It isn't in this repository; `build.sh` copies an installed
  ExifTool into the app, unmodified, where it runs as a separate program.
- The Windows zip also carries ExifTool and an LGPL build of [FFmpeg](https://ffmpeg.org),
  unmodified, each as a separate program; see [`win/THIRD-PARTY.md`](win/THIRD-PARTY.md).

## License

MIT, see [`LICENSE`](LICENSE). Third-party data and tools keep their own licences, above.
