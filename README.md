# oops

**English** · [Русский](README.ru.md)

[![CI](https://github.com/vladvysotsky/oops/actions/workflows/ci.yml/badge.svg)](https://github.com/vladvysotsky/oops/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/vladvysotsky/oops?label=release)](https://github.com/vladvysotsky/oops/releases/latest)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

> `ghjdthrf njuj rfr 'nj hf,jnftn` → **oops** → `проверка того как это работает`

Typed a whole paragraph and only then noticed the layout was wrong? Press the
hotkey and the text falls into place. Named after that very moment.

Works in every Windows application: browsers, messengers, IDEs, the terminal.

## 🧼 What it does

- **Fixes the keyboard layout** on text you have just typed — between any two
  layouts added to Windows, RU ↔ EN by default.
- **Switches case** — UPPER ↔ lower, by the same logic. On a selection the
  presses go round, as in Word: HELLO → hello → HELLO → Hello.
- **Converts a selection** as a whole, if something is selected with the mouse.
- **Translates** RU ↔ EN right in the input field — *beta*.
- **Types what you dictate** — *beta*.
- **Finds and replaces** inside a selection, regular expressions included — *beta*.
- **Expands snippets**: type an abbreviation and a space, get the full text.

Translation and speech recognition run **on your machine**: neither the text nor
the audio is sent anywhere. The models are downloaded once and need no internet
afterwards.

## ⏪ You set the boundary

The program does not guess where you slipped. It does exactly what you asked for
with the number of presses:

| Press | What it captures |
|---|---|
| 1st | the last word |
| 2nd | everything you typed |

```
typed:     ghjdthrf njuj rfr 'nj hf,jnftn
1st        ghjdthrf njuj rfr 'nj работает
2nd        проверка того как это работает
```

Every step is a 1-to-1 transformation of a clearly delimited piece. Text outside
it is never touched.

Each word decides its own direction, and a word that already looks like a real
word is left alone — `password` inside a Russian phrase stays `password`
instead of turning into `зфыыцщкв`. No dictionary is involved: the check is
letter-pair statistics, under 2 KB, so a name like `Anderson` passes too.

A **selection** is different: it is converted literally, every word. You drew
the boundary yourself, and there is no second press that could change the
verdict — so the program does not argue with you.

Type anything after a fix and the next press starts a new scope, again from the
last word. As long as you have not typed, the presses keep expanding the same
one — however long you spend looking at the result.

## ⌨️ Hotkeys

| Action | Default |
|---|---|
| Layout | `Ctrl` + `Win` |
| Case | `Alt` + `Win` |
| Translate | `Ctrl` + `Alt` + `Win` |
| Voice input | `Ctrl` + `Shift` + `Win` |
| Replace in selection | `Alt` + `Shift` + `Win` |
| Insert a snippet from the list | `Ctrl` + `Alt` + `Space` |

All of them can be changed in the settings: right-click the tray icon →
Settings.

`Alt` + `Shift` cannot be assigned — Windows keeps that combination for
switching layouts and it never reaches the application. The recording dialog
rejects it.

## 🌐 Translation, voice input and replace — beta

These arrived in 2.0 and 2.1 and have seen less mileage than the rest: expect
mistakes and misses. They are switched on in the settings, on the "Behaviour"
tab — the models are downloaded there too.

- **Translation** — the [Bergamot](https://browser.mt/) engine, the same one
  that translates pages in Firefox. Models from Mozilla's official registry,
  about 45 MB. Translates what you typed or the selection, and picks the
  direction from the text itself.
- **Voice input** — with a model of your choice: **Telegram**
  ([TinyASR](https://github.com/dkaraush/tinyasr), 37 MB, light and fast;
  English, Russian and Ukrainian, one language per recording) or **OpenAI**
  (Whisper `small` via [whisper.cpp](https://github.com/ggerganov/whisper.cpp),
  465 MB, almost a hundred languages, heavier). Press the hotkey and speak;
  press it again to finish. Text appears while you speak and is refined as it
  goes; if the churn distracts you, turn that off in the settings.
- **Replace in selection** — plain search and regular expressions, with a
  preview and the number of replacements shown before anything is typed. The
  wizard offers ready-made rules (collapse double spaces, strip HTML tags,
  typographic quotes) and building blocks that go into the search field.

The audio exists only in memory and only until recognition finishes — it is
never written to disk.

## ✂️ Snippets

Tray menu → **Snippets…**: an abbreviation on the left, the text it expands
into on the right. Type the abbreviation and a space, and it is replaced. The
layout and case do not matter — `!ee`, `!уу` and `!EE` are the same keys, so a
snippet works even when the layout is the wrong one.

Forgot an abbreviation? `Ctrl` + `Alt` + `Space` opens the list: type to
filter by abbreviation or text, arrows to move, `Enter` to insert at the
cursor, `Esc` to close.

Snippets are stored in `settings.json` as plain text: you wrote them yourself,
and you can see and copy them there. Do not put passwords in a snippet.

## 📋 The clipboard stays clean

Corrected text is typed through keyboard emulation and never reaches the
clipboard, so your `Win` + `V` history is not polluted.

The clipboard is read only to learn the current selection: Windows offers no
other universal way. The previous content — images, files and tables included —
is restored immediately. The selected text does pass through the clipboard for
a moment, so a clipboard manager may notice it.

## 📦 Installation

Download from the [releases page](https://github.com/vladvysotsky/oops/releases):

- **`oops-Setup-*.exe`** — a normal installation with shortcuts and autostart.
- **`oops-portable-*.zip`** — just unpack and run, no installation.

On the first run a wizard opens: it shows how the model works and offers to pick
your hotkeys. After that the program lives in the tray — double-click the icon
to open the settings.

Windows will show a SmartScreen warning on first run: the builds are not signed
with a certificate. "More info" → "Run anyway".

To check that you downloaded exactly what CI built, use the `SHA256SUMS.txt`
from the same release:

```powershell
Get-FileHash .\oops-Setup-2.3.0.exe -Algorithm SHA256
```

## 🔄 Updates

While it runs, the application checks the releases every six hours. When a new
version is out, a Windows notification says so — it does not steal focus from
whatever you are typing — and the tray menu item turns into "Install update".
Installing downloads the installer and runs it. The downloaded file is verified
against the published SHA-256 before it is launched, and the list of checksums
must be signed with the key built into the application. Turn the check off with a
checkbox in the settings; run it by hand from "Check for updates" in the tray
menu.

## 🚀 Starting with Windows

The installer offers autostart, and the settings let you pick how it happens.
**Normal** uses the usual `Run` registry entry. **Early** registers a logon task
with no delay: `Run` entries have no ordering and Windows staggers them by about
ten seconds, while a scheduled task is not subject to that.

Only one of the two ever exists — two would mean the app launching twice at
every logon.

## 🩺 When a hotkey goes silent

Settings → "Hotkeys" → the **PROBE** card shows what actually reached the
program and whether it matched. That immediately separates "Windows kept the
combination for itself" from "the program did not recognise it".

Right below it is **DIAGNOSTICS**: a detailed log for the case where the program
stops responding after a while. Only Ctrl, Alt, Shift, Win and the F keys are
recorded; about other keys it only says that they reach the program, so what
you type cannot be read from the log. Versions before 2.4.5 did record the code of every key — do
not share log files made by them.

## 🔨 Building from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
Windows only.

```powershell
git clone https://github.com/vladvysotsky/oops.git
cd oops

dotnet test
dotnet run --project Oops
```

A single-file exe:

```powershell
dotnet publish Oops -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

All of it at once — update the branch, run the tests, build and launch — is what
`dev.ps1` does (PowerShell 7 required):

```powershell
pwsh -ExecutionPolicy Bypass -File dev.ps1
```

Switches: `-NoPull`, `-NoTest`, `-NoRun`, `-Branch <name>`. The script closes a
running copy itself: it holds `oops.exe` open and the build fails otherwise.

The Telegram voice model needs a helper built with [Rust](https://rustup.rs),
before `dotnet publish`; without it everything else works:

```
pwsh -File tools\build-tinyasr.ps1
```

For the installer you also need [Inno Setup 6](https://jrsoftware.org/isinfo.php)
and PowerShell 7:

```powershell
pwsh -ExecutionPolicy Bypass -File installer\build.ps1
```

The result lands in `dist\`. Releases are built automatically: pushing a
`vX.Y.Z` tag starts CI, which runs the tests, builds the installer and the
portable archive, and publishes them.

## ⚠️ Limitations

- Windows 10 and 11 only.
- In windows running as administrator (RegEdit, Task Manager) input emulation
  does not work unless the application itself runs elevated. Running it "as
  administrator" fixes that but breaks autostart: Windows ignores `HKCU\...\Run`
  entries for elevated applications.
- Under a debugger Windows disables the keyboard hook on timeout — test with
  **Ctrl+F5** or the published exe.

## 🤝 Contributing

Found a bug — [open an issue](https://github.com/vladvysotsky/oops/issues/new/choose).
The program can do it for you: the error window has a "Report a problem" button
that opens a form with the version and the details already filled in.

Before making changes, read [CLAUDE.md](CLAUDE.md) — it explains the
"expanding scope" model and collects the Win32 traps we have already stepped in:
why `GetAsyncKeyState` lies about our own modifiers, why `SendUnicode` must
clear Alt before every character, why the Win key cannot be recorded through
WinForms events. Most of that list is fixed bugs, not speculation.

## Author

[vladvysotsky](https://github.com/vladvysotsky)

## License

MIT — see [LICENSE](LICENSE).

The exception is the `tinyasr` folder: `oops-tinyasr.exe`, a separate program
that recognises speech with the Telegram model, is GPL-3.0-or-later — see
[tinyasr/LICENSE](tinyasr/LICENSE).
