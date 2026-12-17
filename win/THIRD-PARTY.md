# What PhotoMerge for Windows is built with

| Part | What it does here | Licence |
|---|---|---|
| [.NET](https://dotnet.microsoft.com) | the runtime, bundled in PhotoMerge.exe | MIT |
| [Avalonia](https://avaloniaui.net) | the interface | MIT |
| [Inter](https://rsms.me/inter/) | the typeface | SIL OFL 1.1 |
| [Lucide](https://lucide.dev) | the icons | ISC |
| [Magick.NET](https://github.com/dlemstra/Magick.NET) / [ImageMagick](https://imagemagick.org) | decodes photos (JPEG, HEIC, RAW, PNG…) | Apache 2.0 / ImageMagick |
| [MetadataExtractor](https://github.com/drewnoakes/metadata-extractor-dotnet) | reads EXIF | Apache 2.0 |
| [SQLite](https://sqlite.org) via [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) | the catalog | public domain / Apache 2.0 |
| [ExifTool](https://exiftool.org) by Phil Harvey (`exiftool\`) | writes dates and places into saved copies | Perl Artistic / GPL |
| [FFmpeg](https://ffmpeg.org) (`ffmpeg\`, LGPL build by BtbN) | reads frames from videos | LGPL 2.1+, see `ffmpeg\LICENSE.txt` |
| [GeoNames](https://www.geonames.org) (`places.tsv`) | place names, offline | CC BY 4.0 |

ExifTool and FFmpeg are separate programs that PhotoMerge runs; they are not linked into it.
