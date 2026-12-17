PhotoMerge: read me first
=========================

PhotoMerge turns photos scattered over many folders into one clean library on your Mac:
each photo once, named by the day it was taken, with its date and place written in.
Your original folders stay as they are.


1. Install
----------
Drag PhotoMerge onto the Applications folder in this window.


2. Open it the first time
-------------------------
PhotoMerge is free and open source and is not signed with a paid Apple certificate,
so macOS asks you to allow it once.

  macOS 15 Sequoia and later:
    Double-click PhotoMerge and click "Done" in the warning.
    Open System Settings > Privacy & Security, scroll down to "Security",
    and next to "PhotoMerge" was blocked, click "Open Anyway".
    Confirm with your password or Touch ID. You only do this once.

  macOS 14 Sonoma:
    Right-click PhotoMerge in Applications, choose "Open", then click "Open" again.

If macOS says the app "is damaged and can't be opened", open Terminal and run:

    xattr -d com.apple.quarantine /Applications/PhotoMerge.app

then open PhotoMerge again.


3. Use it
---------
  Add photos    Drag in folders, a Google Takeout, a backup drive,
                or click "Add my Photos library". PhotoMerge only reads them.
  Duplicates    See what it found. Optional.
  Time & place  See the dates and places it worked out. Optional.
  Save          Choose an empty folder and click "Write merged copy".
                "See every file" shows the whole plan first.
                Undo removes the new library again.

Nothing in your folders changes unless you choose to. By default, saving makes a new copy.

The full guide: https://github.com/Fatmanzbx/PhotoMerge/blob/main/docs/GUIDE.md
