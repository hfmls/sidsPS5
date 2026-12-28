# sidsPS5

**English** · [Português](README.pt.md)

A small Windows app that shows which homebrew you have on your PS5, tells you what is out of date and installs what is missing.

![Home screen](docs/home.png)

- **All in one.** Versions, installs, payloads and console files, in a single window.
- **One file, no setup.** Nothing to install, no browser, nothing running in the background. Works on Windows 10 and 11.
- **You stay in control.** Scanning only reads. Nothing is sent to the console until you confirm it.
- **Six languages.** English, Português, Español, Français, Deutsch and Italiano.

You need a PS5 that already runs homebrew. The app reads the console over FTP, and nexHEN and etaHEN include an FTP server. If your console has no FTP yet, the app can still send nexHEN to it.

## Getting started

1. Download `sidsPS5.exe` from the [latest release](https://github.com/hfmls/sidsPS5/releases/latest) and put it in a folder of its own: its data is kept next to it.
2. Connect the PS5 and the PC to the same network.
3. Open the app, select **Connect to the PS5** and then **Search the network**, or type the console's IP address. You will find it on the PS5, in Settings > System > System Software > Console Information.
4. **Home** now shows what needs your attention.

The first time, Windows may warn you that the publisher is unknown, because the file is not signed. Select **More info** and then **Run anyway**.

No console at hand? Select **View with sample data**. Nothing is sent in that mode.

## Screens

| Screen | What it is for |
|---|---|
| **Home** | What is missing or out of date, with a button to fix it |
| **Tools** | Every tool in the catalog: status, version, release notes and installation |
| **My PS5** | What was found on the console, and the connection to it |
| **Files** | Browse the console, send and download files or whole folders, create, rename, move and delete, and run an `.elf` or install a `.pkg` that is already there |
| **Send payload** | Send your own `.elf` or `.bin` and see what was sent before |
| **Settings** | Language, firmware, update checks and report |

![Tools screen](docs/tools.png)

## What to expect

- **Each payload goes to the right port.** `.elf` files go to 9021 or, if it is closed, to 9020. `.bin` files go to 9020, and only go to 9021 if they really are ELF files.
- **Every file you send is checked.** Its size on the console is compared with the original.
- **Nothing is replaced by surprise.** Before sending, the app lists what is already there. Renaming and moving never replace anything, and deleting shows how much is inside before you confirm.
- **"Out of date" is only shown with proof.** When the installed version cannot be read, the app says so.
- **Firmware matters.** Tell the app your firmware in Settings to see which exploits support it.

## Your data

Everything stays on your PC, in the `userdata` folder next to the `.exe`: settings, history, last scan and downloaded files. If that folder cannot be written to, the app uses `%LOCALAPPDATA%\sidsPS5`.

The FTP password and the optional GitHub token are stored there unencrypted.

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

It is written in C# with WPF on .NET Framework 4.8, which ships with Windows, and uses no external libraries. Code comments are in Portuguese.

## License

© 2026 hfmls. The code is public so that anyone can read it. You may use the app for non-commercial purposes, but you may not modify it or redistribute it. See [LICENSE](LICENSE.md) (PolyForm Strict 1.0.0).

This project is not affiliated with Sony Interactive Entertainment. PlayStation and PS5 are its trademarks. Each tool in the catalog belongs to its own authors: follow their instructions and warnings.
