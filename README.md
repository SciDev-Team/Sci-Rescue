<div align="center">

<img src="assets/icon-256.png" width="104" alt="">

# Sci Rescue

**Recovers files from drives that were wiped, formatted or are failing.**

[![Latest release](https://img.shields.io/github/v/release/SciDev-Team/Sci-Rescue)](https://github.com/SciDev-Team/Sci-Rescue/releases/latest) [![Downloads](https://img.shields.io/github/downloads/SciDev-Team/Sci-Rescue/total)](https://github.com/SciDev-Team/Sci-Rescue/releases)

[Download for Windows](https://github.com/SciDev-Team/Sci-Rescue/releases/latest/download/SciRescue.exe) · [All releases](https://github.com/SciDev-Team/Sci-Rescue/releases) · [فارسی](README.fa.md)

![Scan results](docs/results.png)

</div>

The drive you recover from is only ever read. Sci Rescue never writes to it, and won't let you save recovered files onto it either.

## Get started

Download [SciRescue.exe](https://github.com/SciDev-Team/Sci-Rescue/releases/latest/download/SciRescue.exe) and open it. There's nothing to install.

> If your files were lost from this same computer, download the app to a USB stick or another drive, so it doesn't overwrite them.

It needs 64-bit Windows 10 or 11 with WebView2, which most PCs already have. USB sticks and memory cards can be read right away. For internal drives, the app offers to reopen itself as administrator.

The app isn't code-signed yet, so SmartScreen may show a warning.

## What happened to your drive?

![Choosing a drive](docs/drives.png)

| Choice | What it does |
|---|---|
| **I deleted files** | Reads the drive's file list and Recycle Bin. Names and folders are kept. Usually takes under a minute. |
| **It was formatted, or it won't open** | Reads the whole drive, finds lost partitions and folders, and recognizes the remaining files by their content. |
| **It's failing, or keeps disconnecting** | Copies every readable part to a healthy drive right away, skips the spots that make the drive drop out, waits for you to plug it back in, and carries on. Empty areas are read last, and it can start from the end of the drive. |

While it reads, a live map shows what was found where. Drag across the map to see the files in one part. Photos, videos, audio and text can be previewed before you save anything, and scans can be stopped and continued later.

## What it recognizes

- **File systems:** NTFS (including compressed and fragmented files), exFAT, FAT12, FAT16 and FAT32, on MBR and GPT drives.
- **Photos:** JPG, PNG, GIF, BMP, WebP, TIFF, HEIC, AVIF, PSD, and camera raw (CR2, CR3, NEF, ARW, DNG, RAF, ORF, RW2).
- **Video and audio:** MP4, MOV, 3GP, MKV, WebM, AVI, WMV, MPG, TS, FLV, MP3, M4A, WAV, FLAC, OGG, Opus, AAC, AMR, WMA.
- **Documents and more:** PDF, Word, Excel, PowerPoint, RTF, vCard, HTML, XML, PST, ZIP, RAR, 7z, APK, SQLite.

## What the condition means

| Condition | Meaning |
|---|---|
| **Intact** | The file's structure is complete. In the "I deleted files" search, only its beginning is checked. |
| **Incomplete** | Part of it couldn't be read, was overwritten, or its pieces had to be guessed. |
| **Damaged** | Its beginning, or most of it, is gone. |
| **Unknown** | The format has nothing to check, such as plain text. |

**Look inside the file** goes further: it samples 64 frames across a video, or checks every item in an archive.

## Limits

- Overwritten files can't be recovered. SSDs also tend to clear deleted files on their own.
- A file that was stored in pieces and lost its name can't be fully rebuilt from its content.
- Unlock a BitLocker drive in Windows first, then scan it by its drive letter.
- Mac and Linux file systems aren't read, but searching by content still works on them.
- A drive that keeps disconnecting may die at any moment. If the files matter and you have no other copy, stop and take it to a data recovery lab.

## Build

You need the .NET 10 SDK.

```powershell
dotnet publish src/App -c Release -r win-x64 --self-contained true -o dist
```

```powershell
dotnet run --project tests/Tests -c Release
```

The full test run needs sample files. `tests/Tests/corpus.py` makes them (with Pillow and ffmpeg); pass that folder as an argument. `tests/Tests/fat.py` prepares FAT volumes for a Linux kernel to fill in WSL.

| Folder | Contents |
|---|---|
| `src/Engine` | Reading drives, file systems, recognizing content, saving |
| `src/App` | The window, the bridge, and the interface in `ui` |
| `assets` | Logo and icon |
| `lib/webview2` | Microsoft WebView2 |

## Updates and privacy

The app contacts GitHub to see if there's a new version, and nothing else. You can turn that off in **About us**. An update is downloaded only when you ask for it, and its checksum is verified before it's used. Your files and scans stay on your computer.

## Buy me a coffee

Sci Rescue is free, and it stays free. If it got your files back, you can say thanks with a coffee in USDT, Litecoin or Bitcoin. No account needed.

<a href="https://scidev.dev/coffee/"><img src="assets/buy-me-a-coffee.png" width="201" alt="Buy me a coffee"></a>

## Who made it

[Ebrahim](https://github.com/ebrahimhaghighat77) and the [SciDev Team](https://github.com/SciDev-Team). Find us at [SciDev.dev](https://scidev.dev), [SciDev.ir](https://scidev.ir) and on [Telegram](https://t.me/SciDevTeam).

Released under the [MIT License](LICENSE). Fonts are under the [OFL](src/App/ui/fonts/OFL.txt), and WebView2 is under [Microsoft's license](lib/webview2/LICENSE.txt).
