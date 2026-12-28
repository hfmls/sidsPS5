# sidsPS5

**English** · [Português](README.pt.md)

A desktop app for Windows and Linux that shows which homebrew you have on your PS5, tells you what is out of date and installs what is missing.

![Home screen](docs/home.png)

- **All in one.** Versions, installs, payloads and console files, in a single window.
- **Portable.** One executable, no browser and nothing left running when you close it.
- **You stay in control.** Scanning only reads. Nothing is sent to the console until you confirm it.
- **Six languages.** English, Português, Español, Français, Deutsch and Italiano.
- **Open source.** Ideas, bug reports and pull requests are welcome.

You need a PS5 that already runs homebrew. The app reads the console over FTP, and nexHEN and etaHEN include an FTP server. If your console has no FTP yet, the app can still send nexHEN to it.

## Getting started

1. Choose your download from the [latest release](https://github.com/hfmls/sidsPS5/releases/latest).
   - **Windows 10 or 11** — put [`sidsPS5.exe`](https://github.com/hfmls/sidsPS5/releases/latest/download/sidsPS5.exe) in its own folder and open it.
   - **Linux** — use [`sidsPS5-linux-x64.tar.gz`](https://github.com/hfmls/sidsPS5/releases/latest/download/sidsPS5-linux-x64.tar.gz) for Intel/AMD or [`sidsPS5-linux-arm64.tar.gz`](https://github.com/hfmls/sidsPS5/releases/latest/download/sidsPS5-linux-arm64.tar.gz) for ARM64. Extract the archive and run the `sidsPS5` file inside. You need a graphical desktop with X11 or XWayland, glibc, ICU and Tk 8.6. On Debian 12, install Tk with `sudo apt install tk8.6`. The .NET runtime is included.
2. Connect the PS5 and the PC to the same network.
3. Open the app, select **Connect to the PS5** and then **Search the network**, or type the console's IP address. You will find it on the PS5, in Settings > System > System Software > Console Information.
4. **Home** now shows what needs your attention.

The first time, Windows may warn you that the publisher is unknown, because the file is not signed. Select **More info** and then **Run anyway**.

No console at hand? Select **View with sample data**. Nothing is sent in that mode.

## Updating sidsPS5

**Coming from 0.0.3 or earlier?** Close the app and replace the executable once. Keep your data folder. On Linux, extract the package first.

Automatic updates are available from 0.0.4. Starting with 0.0.6, sidsPS5 checks for a stable GitHub release at startup and while open when the interval has elapsed (six hours by default). After a network failure it retries in 5 minutes, then in 15 minutes, then hourly. Settings shows the last successful check, download progress or the next retry.

sidsPS5 downloads the matching package and checks its size and SHA-256 against GitHub. Keep the app in a writable folder. Windows keeps one previous copy with the suffix `.sids.old`. Linux replaces the executable when you close the app. The update takes effect on the next launch without interrupting transfers. A short summary shows what changed.

In **Settings**, you can change the interval, turn off **Update sidsPS5 automatically** or select **Update now**. Updating the desktop app leaves your console untouched.

## Favorites, scan changes and cleanup

- **Tools** — Select a tool and click the star or **Add to favorites** to pin it at the top. Click again to unpin it.
- **Files** — Open a folder and use the star or **Favorites** menu to save it or jump to a saved path. Each console IP has its own shortcuts.
- **Home → What changed** — Compare two consecutive complete scans of the same console. See new or missing items, version changes and payload size changes. An unplugged drive can make an item disappear from a scan.
- **Settings → Clear old downloads…** — Review the file names and space you can recover before confirming. This only removes older downloads tracked by sidsPS5 on this computer. Current downloads, backup ZIPs and console files stay in place.

## Everyday shortcuts

- **Tools → Skip this version** hides one update from reminders and batch updates. The next version appears automatically.
- **Files** lets you search the open folder with Ctrl+F and revisit the last five folders per console from the favorites menu. Free space appears when the FTP server supports it.
- **Files → Settings backup…** saves configuration files from the open folder to a private ZIP on your computer. Open the same folder to restore. Review the list before replacing files. Keep the ZIP safe. It may contain private data.
- **Settings → Offline mode** keeps the catalog and last scan available without checking for updates or connecting to the console. You can also enable transfer notifications while minimized. Linux uses `notify-send` when available.
- **Export preferences…** saves settings, favorites, skipped versions and named profiles, including IP addresses. FTP credentials and GitHub tokens are excluded. Import keeps existing profiles with the same name.

Backups cover INI, CFG, CONF, JSON, TOML, XML, YAML, YML and properties files directly inside an app folder under `/data`, `/user/data` or an external drive. Hidden files, app metadata and subfolders are excluded. The limits are 100 files, 2 MiB each and 16 MiB in total.

## Install a homebrew ZIP

Choose **Tools → Install ZIP…** and select one archive. For ORION Media Center, you can also select ORION directly in the catalog after checking for updates. Confirm the destination before sending. With ShadowMount+ running, the app should appear on the PS5 home screen.

The ZIP must contain a single folder app with an ID in the form `PPSA12345`, `eboot.bin` and `sce_sys/param.json`. The app files can also be at the root of the ZIP. The limit is 20,000 entries and 2 GiB unpacked. The installer checks free space on the console when the FTP server reports it.

Updating replaces matching files and leaves other files alone. **Restore previous ZIP** reinstalls the previous catalog download if available. It cannot undo changes to settings or remove files added by a newer version.

## Manage more than one PS5

Use **My PS5 → Save profile…** to name a connection. Select a saved profile and connect to scan that console. **Home** offers a single confirmation for multiple available updates. Review the list, including any warnings, before you approve it. Each result goes into the history.

## Screens

| Screen | What it is for |
|---|---|
| **Home** | What is missing or out of date, with a button to fix it |
| **Tools** | Every tool in the catalog: status, version, release notes and installation |
| **My PS5** | What was found on the console, and the connection to it |
| **Files** | Browse the console, send and download files or whole folders, create, rename, move and delete, run an `.elf` or install a `.pkg` or homebrew `.zip` that is already there |
| **Send payload** | Send your own `.elf` or `.bin` and see what was sent before |
| **Settings** | Language, firmware, update checks and report |

![Tools screen](docs/tools.png)

## What to expect

- **Each payload goes to the right port.** `.elf` files go to 9021 or, if it is closed, to 9020. `.bin` files go to 9020, and only go to 9021 if they really are ELF files.
- **Every file sent over FTP is checked.** Its size on the console is compared with the original.
- **Interrupted FTP transfers** can resume once during the same operation on servers that support `REST`. A canceled transfer never resumes on its own.
- **Nothing is replaced by surprise.** Before sending, the app warns you if something will be replaced. Renaming and moving never replace anything, and deleting shows how much is inside before you confirm.
- **Payloads run until you restart the console.** Updating one sends the new version, but does not replace an older copy saved on the console, for example in Payload Manager. When the app finds one, it tells you where to update it.
- **"Out of date" is only shown with proof.** When the installed version cannot be read, the app says so.
- **Firmware matters.** Tell the app your firmware in Settings to see which exploits support it.

## Your data

Settings, profiles, history, the last scan and downloads stay on your computer. Windows uses `userdata` beside the `.exe` or `%LOCALAPPDATA%\sidsPS5` if that folder is read-only. Linux uses `$XDG_DATA_HOME/sidsPS5`, normally `~/.local/share/sidsPS5`.

The FTP password and the optional GitHub token are stored there unencrypted.

Reports are anonymous by default. They show numeric versions and catalog status. Turning off **Anonymous report** includes your local IP, other installed apps and PC tools. Review the report before sharing.

The app only contacts your PS5, GitHub and PKG-Zone, which is where versions and downloads come from. **Search the network** also tries the other devices on your local network, to find the PS5.

## Building

You need the [.NET SDK](https://dotnet.microsoft.com/download).

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1            # builds, tests and updates dist\sidsPS5.exe
powershell -ExecutionPolicy Bypass -File build.ps1 -NoTests   # the same, without the tests
```

| Folder | Contents |
|---|---|
| `src\Assets\catalog.json` | The tools: repository, file to download, names on the console |
| `src\Assets\lang\` | One translation file per language |
| `src\Core\` | The logic, with no interface: network, FTP, scanning, versions and installation |
| `src\Views\` | One file per screen |
| `tests\` | Automated tests, with a simulated PS5 |

Windows uses WPF on .NET Framework 4.8. The Linux desktop uses Tk 8.6 and the same C# core on .NET 10. Its catalog excludes Windows programs. To build both Linux archives with the .NET 10 SDK and Python 3, run `python3 linux/build.py`. From the extracted folder on a Linux desktop, run `./sidsPS5 --self-test` for a local smoke test with sample data.

## Contributing

Ideas, bug reports and pull requests are welcome. [CONTRIBUTING.md](CONTRIBUTING.md) explains how, and [CHANGELOG.md](CHANGELOG.md) lists what changed in each version.

## License

© 2026 hfmls. sidsPS5 is free software under the [GNU General Public License v3.0](LICENSE): you may use, change and share it, as long as the versions you share stay under the same license and come with their source code. It comes with no warranty.

This project is not affiliated with Sony Interactive Entertainment. PlayStation and PS5 are its trademarks. Each tool in the catalog belongs to its own authors: follow their instructions and warnings.
