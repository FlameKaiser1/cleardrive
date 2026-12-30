<p align="center">
  <img src="assets/logo.png" alt="CLEARDRIVE Logo" width="128" height="128" />
</p>

<h1 align="center">CLEARDRIVE</h1>

<p align="center">
  <strong>Tactile Windows 10/11 C: Drive Cleaner &amp; Duplicate Rescuer</strong><br />
  Safe cleanup, visual C: space mapping, and blazing-fast Rust duplicate scanning — zero telemetry, Recycle Bin safe, 0 MB footprint on C:.
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-1e2126?style=flat-square" />
  <img alt="License" src="https://img.shields.io/badge/License-MIT-e85724?style=flat-square" />
  <img alt="Engine" src="https://img.shields.io/badge/Engine-Czkawka%20CLI%2012.0.2-3fd179?style=flat-square" />
</p>

---

## Download (Ready to Run)

1. Go to the **[Releases](../../releases/latest)** page and download **`ClearDrive-Windows-Portable.zip`**.
2. Extract the folder anywhere *(recommended: your `D:` drive — CLEARDRIVE keeps its own WebView2 cache inside `cache\WebView2\` so it uses **0 MB on `C:`**)*.
3. Double-click **`ClearDrive.exe`**.
   - *Note: Because this is a free, unsigned indie app, Windows SmartScreen may show "Windows protected your PC" on first run. Click **More info → Run anyway** (or verify the SHA-256 checksum listed on the release page).*
4. Click **`? GUIDE`** inside the app for the quick step-by-step walkthrough.

### Requirements
- Windows 10 or Windows 11 (64-bit)
- Microsoft Edge WebView2 Runtime *(pre-installed on Windows 11 and most Windows 10 PCs)*

---

## Features

| Tab | What It Does |
| --- | --- |
| **01 · C: Safe Clean** | Cleans Windows/User Temp (`>12h` grace window), Windows Update cache, Browser & Discord image caches *(keeps logins, cookies & bookmarks)*, NVIDIA/AMD setup leftovers, Dev caches (`pip`/`npm`/`Yarn`/`Gradle`), WER crash logs, Thumbnail cache, and Recycle Bin — plus official Windows **DISM WinSxS trim** and **Hibernation (`hiberfil.sys`)** controls. |
| **02 · C: Space Map** | 100% read-only parallel Win32 scan showing the largest folders on `C:`, heaviest installed apps from Windows Registry, hidden **System Restore / Shadow Copy** usage (`vssadmin`), and a **Move Downloads/Videos to D:** guide. |
| **03 · Duplicates** | Exact hash duplicate & duplicate video scanner *(powered by `czkawka_cli`)* inside personal folders only. Auto-keeps 1 original and sends confirmed extras to the **Windows Recycle Bin**. |
| **04 · Big & Setups** | Finds forgotten `.exe` / `.msi` / `.iso` installers in `Downloads`, top 40 largest personal files, empty folders, and 0-byte files. |
| **05 · Similar Photos** | Detects burst/resized/duplicate screenshots and photos with side-by-side thumbnail previews before recycling. |
| **06 · Auto-Guard** | Optional silent low-space `C:` cache guard at Windows sign-in, System Tray monitor (`TRAY`), cleanup ledger, `.txt` Rescue Receipt export, tactile mechanical sound FX (`SFX`), and Desktop shortcut creator. |

---

## Safety Guarantees

- **Hard-blocked system folders:** `C:\Windows`, `C:\Program Files`, `C:\Program Files (x86)`, `C:\ProgramData`, `AppData`, `.git` folders, drive roots, and reparse points (symlinks/junctions) are never touched by duplicate/file scans.
- **Recycle Bin first:** Personal files are never permanently deleted — confirmed items always move to the Windows Recycle Bin first, with smart file-type warnings for documents, photos/videos, and project files.
- **Browser-safe:** Only rebuildable image/script caches are cleared; logins, passwords, tabs, bookmarks, and Spotify offline downloads stay untouched.
- **Zero telemetry:** Everything runs 100% locally on your PC.

---

## Building from Source

No Visual Studio or .NET SDK required — CLEARDRIVE compiles with Windows' built-in 64-bit .NET Framework compiler (`csc.exe`):

1. Place `Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.WinForms.dll`, and `WebView2Loader.dll` (from the [Microsoft.Web.WebView2](https://www.nuget.org/packages/Microsoft.Web.WebView2) NuGet package, `net462`/`win-x64`) in the project root.
2. Place `czkawka_cli.exe` (`v12.0.2`, Windows x64) from [qarmin/czkawka Releases](https://github.com/qarmin/czkawka/releases) into `engine\czkawka_cli.exe`.
3. Run **`build.bat`**.

---

## Open-Source Credits & Licenses

- **CLEARDRIVE** UI, Windows shell, safe cache engine, Space Map, Auto-Guard, and branding are licensed under the [MIT License](LICENSE).
- Duplicate, Video, Large File, Empty Folder, and Similar Image scanning is powered by **[Czkawka CLI v12.0.2](https://github.com/qarmin/czkawka)** by **Rafał Mikrut (`qarmin`)** and contributors, used under the MIT License — see [LICENSE_CZKAWKA_MIT.txt](LICENSE_CZKAWKA_MIT.txt).
- Web rendering uses the **Microsoft Edge WebView2** SDK.
