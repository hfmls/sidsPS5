# Contributing

Ideas, bug reports and pull requests are welcome, in English or Portuguese. They are reviewed from time to time, so an answer can take a while. The maintainer decides what goes in.

## Reporting a bug

Open an [issue](https://github.com/hfmls/sidsPS5/issues) and say what you did, what you expected and what happened. Please include the version of sidsPS5, the PS5 firmware and the FTP server you use (nexHEN, etaHEN or ftpsrv).

Use **Copy report** in **Settings** on Windows or **My PS5** on Linux. Keep **Anonymous report** enabled to leave out the console's IP address, paths, other installed apps and PC tools. Review the text before posting.

## Sending a change

1. For anything big, open an issue first, so that nobody works on something that will not go in.
2. Fork the repository and make the change in its own branch.
3. Run `build.ps1`. It builds the app and runs the tests against a simulated PS5, so you do not need a console. It takes a few minutes.
4. Open a pull request that says what changes, why, and how you tested it. If you tried it on a real PS5, say which firmware.

Small pull requests, with one change each, are the easiest to accept.

## What fits

- **Light.** No external libraries and nothing running in the background.
- **Safe.** Nothing is sent to a console before the user confirms it, and nothing is replaced or deleted by surprise.
- **Clean.** No commercial games, no piracy, and no links to either.
- **Simple.** One obvious way to do each thing, in plain words.

## Texts and translations

The texts in the code are in Portuguese, inside `T("…")` or `{local:T '…'}`, and each of the other languages has its file in `src\Assets\lang`. A new text needs a translation in all of them, and a text that is no longer used has to be removed from them, or the tests fail. If you do not speak one of the languages, do your best and say so in the pull request.

Corrections to the translations are very welcome, and are a good first contribution.

## Adding a tool to the catalog

The catalog is `src\Assets\catalog.json`. Copy an entry that is similar, point it to the author's own repository, and check that the app finds the latest version and the right file. Its texts are in Portuguese too, and need the same translations.

## License

By sending a contribution, you agree to publish it under the license of the project, the [GNU General Public License v3.0](LICENSE).
