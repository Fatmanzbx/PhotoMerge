# PhotoMerge — install and use

PhotoMerge tidies a photo collection on your Mac: it finds duplicate copies, keeps the
best one, works out when and where each photo was taken, and saves a clean library.
Everything runs on your Mac. Nothing is uploaded, and your original files are never
modified.

## Install

**Requirements:** a Mac with Apple silicon (M1 or later) or Intel, running macOS 14
Sonoma or newer. About 30 MB of disk for the app; a clean library needs as much free
space as the photos you keep. The Intel build is produced from the same source but has
not yet been run on an Intel Mac — please report how it goes.

1. Download `PhotoMerge-<version>.dmg` from the
   [latest release](https://github.com/Fatmanzbx/PhotoMerge/releases/latest).
2. Open the `.dmg` and drag **PhotoMerge** into **Applications**.
3. The first launch needs one extra step, because the app is not signed with a paid
   Apple developer certificate. Double-click PhotoMerge; macOS will refuse and say it
   could not verify the app. Then:

   - **macOS 15 Sequoia and later:** open **System Settings → Privacy & Security**,
     scroll to the *Security* section, and next to "PhotoMerge was blocked" click
     **Open Anyway**. Confirm with your password or Touch ID. This is needed once.
   - **macOS 14 Sonoma:** right-click PhotoMerge → **Open**, then click **Open** in the
     dialog. Once.

   If macOS instead says the app "is damaged and can't be opened", the download was
   quarantined. Clear the flag in Terminal and open it again:

   ```sh
   xattr -d com.apple.quarantine /Applications/PhotoMerge.app
   ```

4. When PhotoMerge first reads your Photos library, macOS asks for permission to
   access your Pictures folder. Allow it, or the app will find no files.

To build it yourself instead, see the [README](../README.md#build-it-yourself).

## Use

The window is one flow, four steps across the top. Steps 2 and 3 are for looking
things over, in either order, as often as you like, and both are optional: **Save** is
open as soon as your photos are read. Everything you decide can be undone with ⌘Z.
Nothing on disk changes until you save, or until you press a Trash button.

### 1 · Add photos

Drag folders into the window, click **Choose folders…**, or click **Add my Photos
library**. Add as many as you like: a Google Takeout, an old backup drive, a folder of
phone photos. Reading starts at once and results appear as it goes; you can quit at
any time and it carries on where it stopped.

To skip part of a folder (a "Screenshots" subfolder, `*.png`), click **Exclude…** on
that folder.

PhotoMerge reads JPEG, PNG, GIF, WebP, HEIC/HEIF/AVIF, TIFF and TIFF-based RAW (NEF,
ARW, CR2, DNG…) and MP4/MOV/M4V/3GP video. Files of other kinds — AVI, MKV, WMV, PSD —
are counted on the folder's card as "not photos or videos the app reads" and are not
included in a clean library; keep them where they are.

### 2 · Duplicates

Every photo the app has more than one copy of, with the copy it keeps marked **KEEP**
and the reason. The kept copy is a whole file with the most pixels, then the one with
camera data, then the original format over a conversion, then the larger file. It
takes its date, time zone and place from all its copies together, so nothing known
about a photo is lost with the extras. A date shown as *file date* comes only from the
file's own timestamp, which is usually when it was copied, not when it was taken.

- Open a group to see why, or press **1–9** to keep a different copy; **space**
  compares two copies side by side.
- **How alike is a duplicate?** sets how loosely photos are matched. Every setting is
  tried on your photos first, with a table of what it would merge and samples of the
  closest calls, before you apply it.
- **Edited copies** are one shot, edited: the same instant and frame, but a different
  crop, colour or exposure. The app never merges these on its own; say *same* or
  *different* for each, or **Keep all … edited pairs as separate photos**.
- **Move extras to the Trash…** (for everything) and **Move this group's extras to the
  Trash** (for one group) remove extra copies without making a new library. ⌘Z or the
  Trash puts them back.

### 3 · Time & place

The header says how many photos still need a date or a place. Two views:

**Worked out for you** shows what the app found on its own and the few things it puts
to you:

- Rings for how many photos have a date, a time zone and a place.
- **Places worked out, by area.** Photos without GPS whose place was taken from photos
  of the same day, a photo near in time, or the same folder, gathered by area
  (50 km). Look through an area; if a few are wrong, give them their real place under
  *Fill in by hand* first (they leave the area), then **Accept all** for the rest.
- **Checks.** Photos whose time zone cannot be right — clocks at that place showed a
  different zone at that moment. Two things could be wrong, and only you know which:
  **Correct** treats the moment as right and moves the clock shown (a time converted
  under the wrong zone); **Keep the clock** treats the clock as right and moves the
  moment (a camera on local time whose import stamped its home zone). Look at a few of
  the before → after rows before pressing either for a whole group.
- **Which time zone was each day?** Days with a clock but no zone and no way to tell;
  the app lists what the evidence implies and you choose, or leave it.
- Two sliders for how far a photo without GPS may borrow a place, previewed before you
  apply them.

**Fill in by hand** is a grid of every photo that still needs a date or a place, and
of those with a worked-out place. Select many at once — click, ⌘-click, ⇧-click, or
drag a box — then give them a day, a place (a city name such as "Lisbon" or "東京", or
coordinates), or both, and click **Apply**. A date or GPS a file records is never
replaced; a worked-out place is.

All of this is optional. Photos without a date are saved under `Undated/` with their
own names; photos without a place get none written. **Leave the rest as they are**
marks the step as done.

### 4 · Save

- **Save a clean library** writes a new folder you choose: one file per photo, named
  by when it was taken (`IMG_0001.JPG` becomes `2021/01/20210110_100000.jpg`; the
  pane shows a real example from your photos), duplicates left out, Live Photo clips
  beside their stills, and the dates, time zones and places written into each file.
  Every file is read back and checked against its original before it counts as
  written. Photos without a date go under `Undated/`, keeping their names.
  - **See every file, and every copy left out…** lists the whole save before anything
    is written, and can save the list as a spreadsheet (CSV).
  - **Your originals:** *Keep them — make a copy* is the default and changes nothing in
    your folders. Under **More options for a full disk**, two moves put each original
    into the library once its copy is checked, so the disk never needs room for a
    second copy: one sends originals to the Trash (can be put back), the other removes
    them (cannot). Both ask before starting.
  - When it ends, a summary shows what was written, how many extra copies were left
    out, what happened to the originals, and anything that could not be written.
    **Undo** removes only files still exactly as written.
- **Tidy in place** moves the extra copies to the Trash, where you can put them back
  (from the app, with ⌘Z, or from the Trash itself). A copy is moved only if the one
  kept is still there and unchanged. Nothing inside a Photos library is touched;
  save a clean library instead.

### Everything else

**All panes** (top right, or ⌥⌘A) shows the same app with a sidebar: the reasoning
behind any photo's date and place (*Decisions*), the timeline, place rules, exports and
settings. **Back to steps** at the top of the sidebar returns to the flow.

**Help** in the Help menu explains each screen. **File → Export Findings…** writes a
CSV of every photo with its date, zone, place and how each was arrived at.

## What it never does

- It never modifies, moves or deletes a file unless you choose to: a Trash button
  for extra copies, or a save. A save in the default mode only writes new files; the
  moves under *More options for a full disk* say what they remove and ask first.
- It never connects to the internet. Place names come from a bundled list of 34,000
  towns; time zones from macOS.
- It never guesses a time zone without telling you: a date it cannot place in a zone
  is shown as such and put to you.
