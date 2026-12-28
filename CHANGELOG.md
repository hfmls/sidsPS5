# Changelog

## 0.0.6 (2026-12-28)

- Check for stable desktop updates while the app stays open. Retry after network failures and show the last check, next retry, download progress and version ready for the next launch.
- Show a short summary after upgrading. Skip a single tool release and get reminders again when the next version arrives.
- Search the current folder, revisit five recent folders per console and see free space when supported by FTP.
- Back up configuration files in the open folder and verify the ZIP and destination before restoring.
- Browse the catalog and last scan offline. Get desktop notifications when transfers finish while minimized.
- Use anonymous reports by default. Export and merge preferences, favorites and named profiles without FTP credentials or GitHub tokens.

## 0.0.5 (2026-12-28)

- Pin favorite tools at the top of the catalog and save folder shortcuts for each console IP.
- See what changed between consecutive scans of the same console, including version changes, new or missing items and changes in payload size.
- Preview old desktop downloads and the space they take up before clearing them. Current versions and backup ZIPs are kept.

## 0.0.4 (2026-12-28)

- Added automatic updates for the Windows, Linux x64 and Linux ARM64 desktop apps. Download this release manually once to enable future updates.
- Check the latest stable GitHub release on startup, verify the package size and SHA-256 and use the new version on the next launch.
- Added controls in Settings to disable automatic app updates or update immediately.
- Added direct download links for all three platforms to both guides.

## 0.0.3 (2026-12-28)

- Added a graphical Linux edition for x64 and ARM64, alongside the Windows executable.
- Added ORION Media Center to the catalog. Install a supported homebrew ZIP directly from Tools, from the catalog or from Files.
- Check the app ID, destination, archive paths and available space before uploading. The console space check requires FTP support.
- Restore the previous catalog ZIP when available. Other files in the app folder are kept.
- Save named console profiles and review multiple updates in one confirmation.
- Resume interrupted FTP transfers once when the server supports it.

## 0.0.2 (2026-12-28)

- sidsPS5 is now open source, under the GNU General Public License v3.0. Ideas, bug reports and pull requests are welcome.
- Updating a payload runs the new version until the next restart, but does not replace an older copy saved on the console. When the app finds such a copy, it now says so before you confirm and tells you where to update it.

## 0.0.1 (2026-12-28)

First public version.

- See which homebrew is on your PS5 and what is out of date.
- Install and update tools, with a confirmation before anything is sent.
- Send payloads, or run and install what is already on the console.
- Manage the console files over FTP: send and download whole folders, create, rename, move and delete.
- English, Português, Español, Français, Deutsch and Italiano.
