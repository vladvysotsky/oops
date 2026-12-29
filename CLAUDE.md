# CLAUDE.md — oops

A Windows utility: fixes the keyboard layout (RU↔EN) and the case of text you
have just typed, on a hotkey. Works globally, in every application.

## Stack / build

- **C# .NET 8 + WinForms** (`net8.0-windows`, `WinExe`, `UseWindowsForms=true`).
- **Windows only.** It does not build on Linux (no `Microsoft.NET.Sdk.WindowsDesktop`)
  — don't try, `dotnet build`/`dotnet test` fail there. Verify on Windows.
- Build and run (PowerShell 7 / cmd):
  ```
  dotnet build -c Release
  dotnet run --project Oops
  dotnet test
  ```
- Single-file exe:
  ```
  dotnet publish Oops -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
  ```
- Build and run in one command: `pwsh -File dev.ps1` (pull → close the running
  copy → tests → publish → run). Switches: `-NoPull`, `-NoTest`, `-NoRun`,
  `-Branch`. Closing a running `oops.exe` is mandatory: it holds the file and
  publish fails with MSB3027.
- Installer: `installer\build.ps1` (needs Inno Setup 6). Our own strings in
  `Oops.iss` go through `[CustomMessages]` with the `russian.`/`english.`
  prefixes and nowhere else: the installer is bilingual, and Russian text hard
  coded into `Description` showed up in an English installation.
- `tools\model-hashes.ps1 <url>` prints a ready-made `ModelFile` line (SHA-256
  and size) for `ModelCatalog`. A checksum cannot be invented or taken from the
  same response as the file — it is measured against the actually published
  file. The script uses `?.`, so it needs **PowerShell 7**, not 5.1.
- The manifest is **asInvoker**. Do NOT set `requireAdministrator`: Windows
  silently ignores `HKCU\...\Run` entries for elevated applications, which
  breaks autostart.

## Git

- Development branch: `prerelease` — all work goes there. The user's local
  checkout is on it too.
- **Commit messages, pull request titles and pull request descriptions are
  written in English.** The repository is public and the code is read by people
  who do not speak Russian; a history they cannot read is a history that does
  not help them. The rule that a message says *why*, not only *what*, stays —
  it just holds in English now.
- **No assistant attribution anywhere** — no `Co-Authored-By` or session
  trailers in commits, no "Generated with" lines in pull requests, commits
  authored as the repository owner, branches without tool prefixes. The
  repository is public and the contributor list is the author's; the whole
  history was rewritten once to remove such traces. Commit messages describe
  the change and why, and nothing else.
- README lives in two files: `README.md` (English, what GitHub shows by default)
  and `README.ru.md`. They are cross-linked at the top; a change to one belongs
  in the other in the same commit.
- The user builds and tests on Windows themselves. If a bug "doesn't
  reproduce", first check that they built the latest commit
  (`git log --oneline -1`).

### Release

The order matters and corners cannot be cut — three tags in a row have already
burned on this:

1. work in `prerelease`, push there;
2. **pull request `prerelease` → `main`**, wait for green CI;
3. merge the PR;
4. the release description goes into `docs/release-notes/vX.Y.Z.md`;
5. the tag — **only via `pwsh -File tools\release.ps1 X.Y.Z`**, never by hand.

The script refuses to create the tag unless the version in csproj on
`origin/main` matches the tag and the release-notes file is there; it warns
when `origin/main` does not yet contain `origin/prerelease`. **Three tags in a
row landed on an old commit** precisely because `git tag origin/main` was run
BEFORE the pull request was merged: the tag lands silently, CI cheerfully
builds the previous version and publishes it under the new number.

A published tag cannot be moved: for anyone who already updated, the number
matches and the update will never arrive again. A spoiled number is burned and
the release goes out as the next one (that is how 2.1.0 became 2.1.1).

Why exactly this way:
- `ci.yml` runs on pull requests into `main`. A tag on an unverified commit
  publishes a broken build — that is how v2.0.0 ended up on a two-week-old
  commit, and the tests caught it only during the release run.
- The tag goes on `origin/main`, not on a local branch: the local `main` turned
  out twice not to be what it was assumed to be.
- Release notes are auto-generated **from merged PRs**. Pushing straight into
  `main` leaves a single "Full Changelog" line in the release — hence the
  `docs/release-notes/` file, which CI substitutes into the description.

## THE CORE IDEA: the "expanding scope" model

The program **never guesses** where the wrong layout began. The user sets the
boundary with repeated hotkey presses:

- 1st press — the last word,
- 2nd press (within the expansion window) — everything typed.

Two steps, not one word at a time: on a five-word phrase, word-by-word
expansion needed five presses. What gets mangled is almost always either the
last word or the whole thing.

Every step is a **1-to-1** transformation of a clearly delimited piece. Correct
text outside the scope is never touched.

**The scope continues by content, not only by the clock.** If the buffer is
still exactly what we left behind, nothing was typed after our edit and the next
press obviously continues the same scope, however long the user took. Going by
the two-second window alone produced the worst possible behaviour: press, look
at the result, press again — a new session started, took the word we had just
fixed and dutifully put it back. The second press was wasted and reaching the
goal took three. The `_step < 2` guard keeps the old way of undoing an edit:
once the scope is fully expanded, a press after the window starts a new session
and converts the last word back.

Text is rewritten with Backspace × N + `SendInput` with `KEYEVENTF_UNICODE`.
The result is **never** written to the clipboard.

### Selection

If the typing buffer is empty, the hotkey tries the selected text and converts
it whole, 1-to-1 (no expansion — the user has already set the boundary).

**A selection is converted LITERALLY: every word, without asking the language
model** (`literal: true`). The margin that protects real words rests entirely on
a refusal being recoverable — the word can be forced with another press. For a
selection it is not: the next press reads the same selection and reaches the
same verdict. That left "я думаю надо предусмотреть такую inere? потомму" with
no way at all to fix it, because a bigram model cannot separate "inere" as
English (4.6) from "штуку" as Russian (6.7). The price is accepted and is the
exact mirror of the typed case: a real foreign word inside a selection is
converted too. The direction is still chosen per word, so mixed text survives.

The order "buffer first, selection second" is not a compromise but a
consequence: text can only be selected with the mouse or Shift+arrows, and both
clear the buffer. So "there is a selection" ⇒ "the buffer is empty". The
reverse order would break in the new Notepad (UWP), where Ctrl+C with no
selection copies the entire current line.

`Core/SelectionReader.cs` is the only place that touches the clipboard, and
only to read: Windows offers no other universal way to learn the selection. The
fact that a copy happened is detected via `GetClipboardSequenceNumber` (it only
grows on a real write), and the previous content is restored immediately from
`ClipboardSnapshot`, using the formats that exclude it from the Win+V history.
The snapshot copies the bytes of every format through Win32, not just the text:
restoring only text silently destroyed screenshots, copied files and Excel
ranges. The essential formats come first and the rest only within a time and
size budget: Excel renders each of its two dozen formats on request, and the
hotkey would hang on a large range. If the snapshot cannot be taken, Ctrl+C is not sent at all. Handles that
are not plain memory (GDI objects, live OLE pointers) are skipped.
`TryRead` pumps messages while it waits, so go through `App.ReadSelection`: its
flag drops a second press that would otherwise run nested inside the first.

### What NOT to bring back

All of this existed and caused constant complaints — removed deliberately:
dictionaries (`WordDictionary`, `words_ru/en.txt`), layout guessing
(`AutoDetector`), auto-correction while typing, typography (`Typography`),
word-by-word conversion **while typing** (`AutoConvertPerWord`) — note that
choosing the direction per word inside a piece the user has already delimited is
a different thing and is what `AutoConvertWithDirection` does now,
the whole-buffer fallback,
selection handling via Ctrl+C/Ctrl+V (`SelectionConverter`, `ClipboardPaste`,
`ClipboardSafe`), `NeverFixList`.

**Exception, decided by the author: real-time correction returns in 2.5** —
built properly this time and learning as it goes, not restored from the old
code. The old version failed for reasons that are now known, and the competitor
that does it (keyboop) documents the same failures in its own changelog: real
words converted mid-phrase ("appconfig" → "фззсщташп"), short words, uppercase
abbreviations, "ю/б/ж" inside a word read as punctuation, apps where the retype
lands in the wrong window. The conditions it comes back under:
- **Off by default, opt-in.** The hotkey model stays the default and the core.
- **Only the last word, only at a word boundary**, decided by the same
  `LanguageModel` gain as the hotkey path but with a stricter threshold: a wrong
  correction mid-phrase costs far more than a missed one.
- **One press of the layout hotkey right after an automatic fix undoes it** —
  the expanding-scope model already does exactly that, so undo is not a new
  mechanism.
- **Learning from the user, in both directions**: an automatic fix undone at
  once teaches "leave this word alone"; a word the user fixed by hotkey that
  auto mode had left teaches "convert this one". Without this it is the old
  feature again.
- **What is learned is typed text, and "nothing typed reaches the disk" still
  holds.** Store learned words as salted hashes, never plaintext: matching works,
  reading them back does not. The settings then show a count and a reset button,
  not a word list. Changing this needs the author's explicit decision.
- **Never in a password field.** A corrected password is a failed login and a
  confused user. Detect it (Win32 `ES_PASSWORD`, UI Automation `IsPassword`) and
  stay out; when detection is not possible, stay out as well.
- **Per-application exclusions** (terminals, IDEs, games), because the
  boundary between "a word" and "a command" is not ours to judge there.

## Architecture

- `Program.cs` — entry point, single-instance mutex, UI SyncContext.
- `App.cs` — the coordinator. Installs the hooks, maintains `TypingBuffer`,
  matches the hotkeys, drives `ScopeEditor` and applies the result via `Sender`.
- `Core/ScopeEditor.cs` — **the heart of the model**. Holds a frozen `_original`
  and the word count in the scope; on every press it expands the scope by a word
  and returns `Edit(EraseCount, Text, Direction, NewBufferContent)`.
  The invariant everything rests on: **transformations preserve length**, so
  "how many characters are on screen between the start of the scope and the
  caret" equals `Original.Length - scopeStart` regardless of how many rewrites
  came before. There is an explicit length check for exotic Unicode. Thread-safe
  (the hook and the UI thread).
- `Core/CaseCycle.cs` — case on a SELECTION goes round like Shift+F3 in Word:
  toggle, back, sentence case ("ПРИВЕТ → привет → ПРИВЕТ → Привет"), by the
  author's decision. Typed text keeps the expanding scope: a second press there
  already means "everything typed". Typing over a selection drops it, so later
  presses erase our own text and type it again — only while `Place` is unchanged
  (`App._casePlace`), and never by reading the selection: there is none, and
  Ctrl+C without one copies the whole line in many editors. `Rewrite` refuses
  text where one Backspace is not one character (emoji, combining marks, tabs,
  line breaks — editors add an indent of their own after one and erase it a whole
  level at a time); such text is selected again and the round continues, recognised
  by content for ten seconds.
- `Core/TypingBuffer.cs` — the ribbon of typed characters plus the static
  `StartOfLastWords` / `CountWords`. No cursor and no navigation — deliberately.
- `Core/KeyboardLayouts.cs` + `Core/SystemLayouts.cs` — **any two layouts
  installed in Windows, not just RU/EN.** A `KeyboardLayout` is a map
  "physical key ↔ character", and conversion is POSITIONAL: find the character's
  key in the source layout, take what the same key gives in the target. Windows
  builds the map itself — `ToUnicodeEx` for every printable key, with and
  without Shift, flag 0x4 so that probing a dead key (´ ^ in German) does not
  leave it pressed for the user. Dead keys and ligatures are skipped: a
  character that did not map to exactly one character would break the
  length-preserving invariant. `LayoutPair` is the two layouts the hotkey
  converts between; `LayoutPair.Choose` takes the pair picked in settings
  (`LayoutFirst`/`LayoutSecond`, stored as HKL hex masked to 8 digits — x64
  sign-extends values like 0xF0020409) and falls back to English + Russian,
  else the first two, when a chosen layout was removed or both are the same.
  **A pair, not "all installed layouts", by the author's decision**: with RU,
  UA and EN, a word typed in Latin has two candidates, and choosing between
  them is exactly the guessing this program refuses to do. App rebuilds the
  pair before each conversion when `SystemLayouts.Signature()` changed —
  layouts get added without restarting the program.
  The built-in pair (`LayoutPair.BuiltIn`) is built from the JCUKEN↔QWERTY table
  below and is used when Windows cannot be read, and in tests; a test asserts
  it converts exactly like that table. `LayoutConverter.Pair` falls back to it
  through a GETTER, not a field initializer: the built-in pair is itself built
  from `LayoutConverter`'s table, and two static initializers referring to each
  other would leave one of them null depending on which type is touched first.
- `Core/LayoutConverter.cs` — the JCUKEN↔QWERTY table (`PairsLower`/`PairsUpper`,
  Shift symbols `@"`, `#№`, `&?`, `|/`, `~Ё`, `` `ё``). `ToRussian`/`ToEnglish`
  are 1-to-1; `AutoConvertWithDirection` picks the side **per word**, and
  reports the direction of the last word that had one — the caret sits at the
  end, so the system layout should match what will be typed next.
  Per word rather than per piece because of the ordinary mixed case:
  "Z djn [jxe gjckfnm уьфшд", where the first words were typed in the
  English layout instead of Russian and the last one the other way round. One
  direction for the whole piece lets the majority of letters win (16 against 9),
  everything goes EN→RU, and the Cyrillic word simply does not appear in that
  table and passes through untouched. No number of presses fixed such text.
  A word is converted only when the result looks **more like a word** of the
  target language than the original does of the source one
  (`LanguageModel`, margin 0.5). Counting letters cannot tell "xtuj" from
  "password" — both are pure Latin, and the only difference is that one is a
  word. Without this "password" became "зфыыцщкв". The margin is biased
  towards leaving a word alone: a broken word can be forced with another press,
  a corrupted one in mid-phrase has to be retyped by hand.
  The margin protects BYSTANDERS — words the user did not point at. Where there
  are none, it is dropped and only the threshold remains: the result must simply
  look more plausible than the original. That is the case for a scope of one
  word (the user delimited exactly it) and for a word whose neighbour converted
  on its own. Short words need this: four letter pairs are too few to earn the
  full margin, so "rfr" at 0.35 left "привет rfr дела" — the very mush the model
  was added to remove — and a lone press on "rfr" did nothing at all. Dropping
  the margin is safe because everything real measures negative: "email" −6.1,
  "password" −6.0, "online" −4.0, "Anderson" −4.0, "tot" −1.3, "photo.jpg" −0.7,
  "https://example.com" −0.4, "get" −0.2.
  **A one-letter word needs no gain at all** when it is the scope or a
  neighbour converted: one pair of boundaries tells the model nothing, Latin
  "c" scored no worse than Russian "с", and "xnj nfv c &" kept its "c". In
  that position it is a Russian preposition typed on the wrong layout.
  **Abbreviations are decided by pointing, not by the model.** A word of two or
  more letters, all uppercase, is not a word at all, and letter-pair statistics
  say nothing about it: real Russian abbreviations measured a gain of up to
  +3.2 ("ПДД" → "GLL", "УФНС" → "EAYC"), English ones typed in the Russian
  layout from −2.7 to +6.4 — the ranges overlap, no threshold separates them.
  So such a word is converted when it is the whole scope (the user pointed at
  exactly it) and left alone inside a phrase. The price, accepted: "нужен ФЗШ
  ключ" no longer becomes "нужен API ключ" on the second press — select "ФЗШ"
  for that. When EVERY word is uppercase it is CapsLock, not abbreviations, and
  the model works as usual. A short word right after a number ("5 кг",
  "100 гб") is a unit and is left alone the same way; digits and a separator
  between digits are never converted ("5,5" would positionally become "5?5").
  Numbers and protected words are skipped when looking for a converted
  neighbour — "rfr 5 кг ltkf" used to keep "rfr", whose neighbour was "5".
  **A piece with no letters but typed on letter keys** — "2-[" is "2-х", "," is
  "б" — got no direction at all from `DirectionOf` (it counts letters) and was
  never converted. `LayoutPair.LetterKeyDirectionOf` counts symbols that give a
  LOWERCASE letter on the same key of the other layout, i.e. unshifted keys
  only: shifted ones would turn ":)" into "Ж)" and "<3" into "Б3". Such a piece
  is never judged by the model (nothing to judge) and is converted only when it
  is the whole scope or a neighbour converted ("gjckt 2-[ ktn" → "после 2-х
  лет"); on its own inside a phrase it is an ordinary comma or full stop. It is
  not a neighbour for other words, and a phrase whose only lettered word sits
  next to one ("rfr [") counts as a single word. A piece that comes out
  unchanged ("5,5", "3.14" — `KeepNumbers`) is skipped.
  **A symbol that stays a symbol on the other layout** — Shift+digits and
  Shift+slash: "&" is "?", "^" is ":", "$" is ";" — has neither letters nor
  letter keys, so "xnj nfv c &" left the "&". It has no direction of its own
  ("?" sits on different keys in both layouts), so it takes the direction of a
  neighbour that converted (`ConvertedNeighbour`: left first, then right) and
  converts only then — on its own "Tom & Jerry" keeps its ampersand. If the
  result would contain letters it is left alone: ":)" next to a converted word
  stays ":)", not "Ж)".
  None of this applies to a selection —
  see "Selection": there the conversion is literal, because a refusal there
  cannot be undone. Switched off by
  `AppSettings.SmartWordSelection` when the model gets it wrong and the hotkey
  falls silent.
- `Core/LanguageModel.cs` — how much a piece looks like a word of a given
  language, used for exactly that decision. **Not the dictionary we removed**:
  no word list is stored or searched, only letter-pair frequencies including
  word boundaries — 1156 and 784 bytes, built from open word lists and quantised
  into a byte each. "зфыыцщкв" is rejected not for being absent from a list but
  because "зз", "сщ" and "шп" hardly occur in Russian; a name like "Anderson" or
  "Helsinki" passes even though no word list contains it.
  Tables exist for Russian and English only (`LanguageModel.Supports`). For a
  pair with any other language there is nothing to judge by, and the gain is
  treated as infinite: everything in the scope is converted, as it was before
  the model existed. Going silent on such a pair would mean the hotkey simply
  does not work there.
  A deliberate fallback to brute force was **tried and rejected**: when the smart
  pass changes nothing, converting everything anyway turns
  "https://example.com" into garbage on a single press, and a second press
  cannot bring it back — the scope is already fully expanded. Silence is the
  safer failure here, and the setting is the way out.
- `Core/Sender.cs` — SendInput: `SendBackspaces`, `SendUnicode` (in small
  batches — Electron/React lose batched events), `WaitForModifiersReleased`,
  `ReleaseHotkeyModifiers`, `CancelMenuActivation`.
- `Core/ModelStore.cs` — the shared store for translation and voice models in
  `%AppData%\Oops\models\<package>`. A `ModelPackage` is a set of `ModelFile`
  (name, URL, SHA-256, size, `.gz` flag); `EnsureAsync` downloads only the
  missing files. The checksum in `ModelFile` is of the file **as published**
  (for `.gz` — of the archive): a resumed download cannot be verified against
  uncompressed data that is not on disk yet.
- `Core/Translator.cs` + `Core/ModelCatalog.cs` — local RU↔EN translation with
  the Bergamot engine (`BergamotTranslatorSharp`, MPL-2.0 — the same engine that
  translates pages in Firefox). The text **never goes to the network**: that is
  the condition under which such a feature can exist at all in a program that
  sees everything you type. The models come from Mozilla's registry; the SHA-256
  checksums were measured against the published archives and are baked into
  `ModelCatalog` (the registry arrives from the same host as the files, so
  having them vouch for each other is meaningless). The engine config is written
  on every creation: names in the config drifting from the files in the folder
  gives "Failed to create translator instance" with no explanation. Translation
  has NO expanding scope — it does not preserve length and is not reversible, so
  a second press would translate the already translated text.
  In csproj `IncludeNativeLibrariesForSelfExtract` is mandatory: without it the
  native `bergamot.dll` ends up as a file next to the exe and the single-file
  portable archive loses translation. **`IncludeAllContentForSelfExtract` is
  mandatory alongside it** — see "Traps".
- `Core/Recorder.cs` + `Core/VoiceInput.cs` + `Core/TinyAsr.cs` — voice input:
  NAudio captures the audio, one of two models recognises it, the user picks
  which (`AppSettings.VoiceModel`, labelled "OpenAI" and "Telegram" by the
  author's decision — the one place in the UI where vendors are named).
  The recording format, 16 kHz/mono/16-bit, is nailed down — both engines accept
  nothing else. The audio lives in memory only: the program already sees every
  keystroke, writing speech to disk on top of that is out of the question.
  An `IVoiceSession` is one recording; `App.OnVoiceTick` gives it everything
  recorded so far and types the difference. The engine may change its mind about
  what was already said, so the typed text is compared with the new one by common
  prefix: the diverging tail is erased and retyped. A tick is skipped while the
  previous pass is running — a queue would only fall further behind the speech.
  Turned off by the `VoiceLiveText` setting.
  - **OpenAI** (Whisper.net). Whisper cannot "continue": every pass re-parses the
    recording from the start, in a 30-second window. What makes a pass cheaper:
    half the logical cores instead of whisper.cpp's four threads; the language is
    kept once a pass heard enough letters and re-checked only when the recording
    has grown fourfold (detection is an extra run over the
    full window, measured dearer than the draft itself); drafts
    use a narrower window (`WithAudioContextSize`), the final pass the full one.
    `WhisperFactory` lives until exit — the model weighs half a gigabyte.
  - **Telegram** (TinyASR) runs in **a separate process**, `oops-tinyasr.exe`,
    built from `tinyasr/` (Rust) by `tools/build-tinyasr.ps1`. Never link it into
    oops: it is GPL-3.0 and oops is MIT, and a crash in it must not take down the
    process that holds the keyboard hook. Its license file ships next to it. It
    gets only new audio over stdin and remembers the rest; the protocol is at the
    top of `tinyasr/src/main.rs`. The engine takes exactly ONE language per
    recording, so the helper detects it among the languages of the
    layouts installed in Windows plus English and checks again as more is heard. `tinyasr/engine` is an
    unmodified copy of upstream; the models in `ModelCatalog` come from the same
    commit and change together with it. Without Rust oops still builds, the model
    is then shown as unavailable.
  `VoiceRecognitionTests` run both models on synthesised speech, in CI only
  (`OOPS_TEST_SPEECH`).
  `LimitReached` in `Recorder` is raised OUTSIDE the lock: the subscriber calls
  `Stop()`, which takes the same lock, and inside it that would deadlock on the
  audio driver's thread.
  `VoiceInput.CleanText` is mandatory: Whisper marks non-speech with text in
  square brackets (`[BLANK_AUDIO]`, `[MUSIC]`), and on silence that went
  straight into the input field instead of the phrase.
- `UI/VoiceOverlay.cs` — the "listening" panel at the bottom of the screen with
  the live transcript. The window MUST be non-activating (`ShowWithoutActivation`
  + `WS_EX_NOACTIVATE`): by taking focus it would take away the very field the
  text is being typed into.
- `Core/Snippets.cs` + `UI/SnippetsForm.cs` — snippets (2.4): an abbreviation
  typed and followed by Space is replaced with its text. `App.OnKeyDown` checks
  the last word of `TypingBuffer` on Space, swallows the Space on a match and
  Posts the rewrite (Backspace × trigger length, then text + space) to the UI
  thread; if the buffer changed in between, only the swallowed Space is typed.
  The trigger is matched **by keys, not letters** (`SnippetMatcher.Key`: a
  character of the pair's second layout is mapped to the same key of the first,
  then lower-cased) — "!ee", "!уу" and "!EE" are one snippet, otherwise it would
  go silent exactly when the layout is wrong, which is this program's whole job.
  This is not guessing: the user defined the abbreviation. A trigger cannot
  contain whitespace (it could never be typed), and the editor refuses two
  triggers on the same keys. Snippets are stored in `settings.json` as **plain
  text, by the author's decision**: it is text the user wrote into the settings,
  not text captured from typing. Expansion is off while the editor is open
  (`SnippetsSuspended`), or typing a trigger into it would expand — but the
  hotkeys stay on (NOT `HotkeysSuspended`): the layout gets mixed up in those
  fields like anywhere else, and the editor records no shortcuts.
  `UI/SnippetPickerForm.cs` (2.4.1) is the list on a hotkey, for snippets whose
  abbreviation is forgotten: filter by trigger or text (`SnippetMatcher.Fits`,
  the trigger by keys again), Enter inserts. The target window is remembered
  before the list takes focus and restored before typing — the same
  `TypeInto` as the replace dialog. Expansion is suspended while it is open,
  or a trigger typed into the search box would expand there.
- `Core/TextReplacer.cs` + `UI/ReplaceForm.cs` — find and replace in the selected
  text, plain and by regular expression, with a wizard (ready-made rules +
  building blocks inserted into the search field). The search **must** have a
  timeout: the expression is written by the user, and `(a+)+$` on a long line
  backtracks for hours and would hang the application together with the keyboard
  hook — that is, input across the whole system. A parse error is not thrown
  outwards: an unclosed bracket is the normal state of the field while it is
  being typed. Word boundaries go around the whole expression (`\b(?:…)\b`),
  otherwise `\bcat|dog\b` does not mean what was asked. The preview is computed
  from the ORIGINAL text, which makes "apply twice" impossible by construction.
- `Program.cs` logs **how long startup took** — from process start to hooks
  installed. That single number decides where "the app appears ten seconds after
  logon" comes from: a couple of hundred milliseconds means Windows staggered us
  and the scheduler mode fixes it; seconds mean our own single-file extraction
  is to blame and the scheduler will not help.
- `Core/Log.cs` — the detailed log in `%AppData%\Oops\logs`, off by default
  (`AppSettings.VerboseLog`). **Typed text never reaches the log, and neither do
  key codes.** Until 2.4.5 every key was written "as a code, not a character" —
  but the VK of a letter or digit IS the character, Shift stood next to it, and
  the log was a readable keylog, passwords included, that the settings asked
  users to attach to a public issue. `Log.DescribeKey` names only modifiers and
  F1–F24; everything else gets no line of its own even under Ctrl/Alt, because a
  stuck modifier is one of the failures the log is turned on for, and AltGr
  types text. Shift presses are not written either: they mark the capitals.
  All of that is one rate-limited line (`Rarely`): one line per key would give
  away password length and rhythm. Nothing is logged about keys while
  disabled or paused. Never add a VK, a character or a buffer's content to a log
  line. `DeleteOldKeyLogs` removes the old `oops-*.log` files on every start,
  new ones are `diag-*.log`. The file is capped at 8 MB, the last five are kept.
- `Core/RivalSwitchers.cs` — another keyboard-layout switcher running alongside
  (Punto Switcher, Caramba and the like). Two programs with low-level keyboard
  hooks get in each other's way silently: shortcuts do not fire, inserted text
  arrives with gaps. Recognised by the PRODUCT NAME in the exe's resources, not
  by the process name — Punto's process is a generic `ps.exe`, Caramba's carries
  a version date. The path comes from `QueryFullProcessImageName` with
  `PROCESS_QUERY_LIMITED_INFORMATION`, not `Process.MainModule`, which needs
  read access to the other process's memory and is refused almost everywhere.
  Runs off the UI thread a few seconds after start; warns once per program
  (`AppSettings.RivalsWarned`) — some people run both on purpose.
- Pause (tray menu, 15 min / 1 h / 3 h) is held in `App` only, never in
  settings: after a restart the program simply works. It exists because a
  program switched off with "Enabled" gets forgotten and then taken for broken.
  Pausing stops a running dictation — the voice hotkey is not heard while
  paused, so nothing else could stop it.
- `Core/HotkeyConflicts.cs` — a check at startup for whether a shortcut is
  already taken by another program (`RegisterHotKey` +
  `ERROR_HOTKEY_ALREADY_REGISTERED`). It only catches those who register the
  same way; programs with their own low-level hook cannot be detected this way
  at all. The absence of a conflict here is not a guarantee — its presence is a
  definite answer.
- `Core/LayoutSwitcher.cs` — `WM_INPUTLANGCHANGEREQUEST` to the active window,
  with the HKL of the pair's layout; a built-in layout has none and is looked up
  by language as before.
- `Core/LayoutTracker.cs` — detects a manual layout change → clears the buffer.
- `Hooks/KeyboardHook.cs` — `WH_KEYBOARD_LL`. The character comes from
  `ToUnicodeEx` (flag 0x4, "do not change the state"), modifiers from
  `GetAsyncKeyState`, and it ignores our own injected events (`LLKHF_INJECTED`).
  If the pressed key is itself a modifier, the flag is set immediately
  (otherwise Ctrl+Win did not match because of timing).
- `Hooks/MouseHook.cs`, `Hooks/ForegroundWatcher.cs` — clear the buffer on a
  click and on a window change.
- `Hooks/HookThread.cs` — **the input thread**: its own message loop
  (`Application.Run` with a `WindowsFormsSynchronizationContext`) that hosts the
  app's keyboard and mouse hooks. `App.OnKeyDown` therefore runs on THIS thread,
  not the UI thread: it must only decide "swallow or pass" and `Post` any real
  work to the UI thread, and everything it touches must be thread-safe
  (`TypingBuffer`, `ScopeEditor`, `LayoutTracker` and the hook's own set of held
  keys are locked; `HotkeysSuspended` is volatile). Never `Send`/`Invoke` from
  the input thread to the UI thread — the UI thread waits on the input thread in
  `HookThread.Invoke`, and that would deadlock. The settings window's probe and
  recording hooks deliberately stay on the UI thread: they are short-lived and
  their handlers touch controls.
- `UI/Theme.cs` — the design system: palette, typography, 8px grid, `ThemedForm`,
  `Card`, `FlatButton`, `HotkeyDisplay` (draws a shortcut as "keycaps").
  The palette consists of **properties, not constants**: it reads the Windows
  dark theme (`AppsUseLightTheme`) and `SystemInformation.HighContrast`, and the
  values are fixed once at startup. Every window inherits `ThemedForm`
  (background, font, DPI and the dark title bar via `DwmSetWindowAttribute(20)`);
  the tray menu goes through `ApplyMenuChrome`.
- The interface was reviewed with `emil-design-eng` and `apple-design` from
  `emilkowalski/skills`. The skills themselves are NOT in the repository
  (third-party code, `.agents/` and `.claude/` are gitignored) — install them
  with a single `npx skills add emilkowalski/skills`; the exact set is pinned in
  `skills-lock.json`.
- `UI/SettingsForm.cs` — the settings window. **Three tabs** (general / hotkeys +
  probe / behaviour) on the same `SegmentedControl` as the language switch.
  The probe lives next to the hotkeys: it is needed exactly when a shortcut is
  silent and is being changed. The layout pair is chosen at the top of
  "Behaviour", shown from two installed layouts up — with two there is nothing
  to choose, but hiding the rows until a third was added meant the requested
  feature could not be found at all — on `SegmentedControl`s rather than a `ComboBox` like every
  other choice here; picking the same layout twice is refused on save, like
  clashing hotkeys. The page height is measured after layout
  (`FitPages`) — there is no scrolling on purpose, it would hide part of the
  settings, and the window does not jump when switching tabs. The root is a
  `TableLayoutPanel` with four rows, NOT Dock.Fill+Dock.Bottom: docking order in
  WinForms depends on z-order.
  A language change is applied on the fly: `L10n.Init` plus rebuilding the
  window and the tray menu (`TrayContext.BuildMenu`), because the texts live
  inside already-created controls.
- `UI/WelcomeForm.cs` — the first-run wizard (two pages: how the model works /
  choosing shortcuts + autostart). Shown from `Program.Main` before the tray is
  created, once, guarded by `AppSettings.FirstRunCompleted`. The program appears
  to do nothing, and without an explanation of the model it is taken for broken.
- `UI/Notice.cs` — message windows instead of `MessageBox`: a badge by kind
  (info / warning / error), a separate "what to do" line, collapsible details
  with a "Copy" button and "Report a problem" (opens an issue with the body
  pre-filled). `Notice.Crash` is wired to `Application.ThreadException` and
  `AppDomain.UnhandledException` in `Program.Main`. **Write new messages only
  through it** — `MessageBox` ignores the dark theme and can offer neither a
  hint nor details.
- `UI/WhatsNewForm.cs` + `Core/Changelog.cs` — "What's new": on the left, every
  version starting from 1.0.0; on the right, what appeared in the selected one.
  Shown once after an update (`AppSettings.LastSeenVersion`) and from the tray
  menu. The body height is **fixed**: versions have different numbers of items,
  and fitting the window to the selected one would make it jump on every click
  in the list. When switching versions the old cards are disposed, not merely
  detached — otherwise they pile up and paint on top of each other (the settings
  tabs already burned on this).
  The program updates silently, and without this window people learn about a new
  feature by accident — and a shortcut nobody knows about is no different from
  one that does not exist. So every item answers "how to use this", not "what was
  done", and the shortcut is taken FROM THE SETTINGS rather than from the
  defaults: the user may have changed it. The version is remembered on every
  start, even when the window was not shown — otherwise it would pop up again
  and again. On a fresh install there is no window: the first-run wizard does
  that job.
  **Every release gets a section, fixes included** — `ChangelogTests` fails
  while the csproj version has no entry. 2.2.1 shipped without one on the
  reasoning that a patch has "nothing to learn"; it then did not even appear in
  the version list, and nobody learned that the thing they had complained about
  was fixed. For a fix, "nothing to do, it just works now" IS the answer to
  "how to use this".
- `UI/TrayContext.cs` — NotifyIcon and the menu. The first item shows the state
  as a coloured dot, not a check mark — green working, amber paused, grey off;
  a check next to "Enabled" read as "click to enable" rather than answering
  "is it working". Snippets and Settings sit in a group of their own. Also the **background update
  check**: an hourly WinForms timer that goes to the network only when
  `UpdateCheckInterval` (6 h) has passed since `LastUpdateCheckUtc`. It used to
  run once, at startup — and oops lives in the tray for weeks, so a new version
  went unnoticed until the user checked by hand. A background check that finds
  one must NOT open a modal window: it would pop up mid-typing and take focus
  from the very field being typed into. It shows a balloon notification once
  per version and turns the tray item into "Install update X", which survives a
  missed balloon. Only a check the user asked for opens `UpdateDialog` at once.
- `Core/L10n.cs` + `Resources/lang_{ru,en}.json` — the interface strings.
  **Embedded resources only, not `.resx` with satellites**: under
  `PublishSingleFile` satellite assemblies do not go inside the exe but are laid
  out in culture subfolders next to it — the portable archive is a single file
  and would lose the translations. An unknown key is returned as-is (visible on
  screen, but it does not bring the window down); a gap in English falls back to
  Russian. `L10nTests` checks that the key sets and the placeholders match — a
  forgotten translation is caught without running the app. Language:
  `AppSettings.Language` = `auto`/`ru`/`en`; `auto` comes from
  `CultureInfo.CurrentUICulture` and the value is fixed at startup.
  **Add new strings only through `L10n.T`** — and into both dictionaries at once.
  **The underscore in the file name is mandatory.** With `lang.ru.json` MSBuild
  sees `.ru.` and treats the file as a culture resource — the dictionary moves
  into the `ru\` satellite assembly and disappears from the main one, and the
  application crashes at startup. csproj also carries `WithCulture="false"` as a
  second guard.
- `Settings/AppSettings.cs` — JSON in `%AppData%\Oops\settings.json`. `Save()`
  returns the error text, `Load()` fills `LoadError` — both failures are shown to
  the user. A silent `catch {}` is unacceptable here: a failed write meant the
  person closed the window believing their shortcuts had been reassigned, and
  got the old ones back after a restart.
  `Sanitize()` repairs settings from old files (null → default, Alt+Shift →
  default, two identical shortcuts → default).
  **Settings must survive versions that do not know them** — `[JsonExtensionData]
  Unknown` writes back every field this build does not recognise. Every start
  re-saves the file (`LastSeenVersion`), so one launch of an older build — an
  old local build, an installed copy that autostarts — used to drop whatever it
  did not know: that is how the snippets made in 2.4.0 vanished. The fix only
  protects from 2.4.2 on; builds already out cannot be changed.
  `Save` writes a temp file and swaps it in with `File.Replace`, keeping the
  previous version as `settings.json.bak`: `WriteAllText` truncates first, and
  the installer kills the process (`CloseApplications=force`). `Load` never
  leaves an unreadable file in place under defaults — the next save would erase
  it — it copies it aside as `settings.unreadable-<date>.json` and falls back
  to the `.bak`.
- `Settings/Autostart.cs` — autostart, in two flavours. **The system is the
  single source of truth**; there is no copy in `settings.json` and there must
  not be one — a copy of the flag once wiped the entry the installer had made,
  and the first user got "the checkbox in the installer does nothing". The mode
  is derived the same way, from what actually exists: a scheduled task wins over
  a registry value.
  - `Registry` — `HKCU\...\Run`, as before.
  - `Scheduler` — a logon task with **zero delay**. That is the whole point:
    `Run` entries have no ordering at all, and Windows 8+ deliberately staggers
    them (`StartupDelayInMSec`, about ten seconds), while a scheduled task is
    not subject to that.
  Exactly one of them may exist. Two means two launches, and the second one hits
  the single-instance mutex and shows "oops is already running" at every logon —
  which is why `installer\Oops.iss` carries a `Check: NoSchedulerTask` guard: it
  asks the scheduler before writing the registry value.
  Four settings in the task XML each break autostart silently, so
  `BuildTaskXml` is public and covered by tests: zero `Delay`,
  `DisallowStartIfOnBatteries=false` (otherwise nothing starts on a laptop off
  mains), `RunLevel=LeastPrivilege` (the manifest is asInvoker for a reason) and
  `ExecutionTimeLimit=PT0S` (the default kills the process after three days).

## Default hotkeys

- Layout: **Ctrl+Win** (modifier-only).
- Case: **Alt+Win** (modifier-only).
- Translate: **Ctrl+Alt+Win** (modifier-only). Not Shift+Win — that is Win+Shift+S
  (screen snip), and the hotkey swallows the key that completes the chord.
- Voice input: **Ctrl+Shift+Win** (modifier-only). A toggle, not a hold:
  dictating a phrase while holding three keys is physically impossible.
- Replace in selection: **Alt+Shift+Win** (modifier-only). Alt+Shift on its own
  is forbidden (the system layout switch), but with Win it is a different chord.
- Snippet list: **Ctrl+Alt+Space**. Not modifier-only — none are left: Shift+Win
  takes the screen snip, Ctrl+Alt+Shift+Win is the Office key.
- **Alt+Shift must not be assigned** — it is the Windows system shortcut for
  switching layouts and never reaches us in a usable form. The recording dialog
  rejects it and `Sanitize()` resets such saved values.

## Security

The only place where data from the network turns into executable code is the
auto-update. Invariants that must not be weakened:
- the installer and SHA256SUMS.txt URLs are accepted **only from github.com** /
  `*.githubusercontent.com` over HTTPS (`IsTrustedDownloadUrl`);
- the downloaded exe is **verified by SHA-256** against the release's
  SHA256SUMS.txt before it runs, and deleted on a mismatch; no sums file, or no
  line for exactly this file name, means no installation; the file name in Temp
  carries a random suffix;
- **SHA256SUMS.txt must be signed** (`Core/UpdateSignature.cs`, ECDSA P-256,
  `SHA256SUMS.txt.sig`), and the signature is checked before the installer is
  downloaded. The public key is `Oops/Resources/update-key*.pem`, built into the
  exe; the private one is the repository secret `UPDATE_SIGNING_KEY`, plus the
  author's password manager. No key, no signature or a mismatch means no
  installation. The installer's file name must carry the release's own version
  (`IsInstallerOf`), or an old, genuinely signed installer could be passed off
  as a new one. **What this does not cover, by the author's decision to keep the
  key on GitHub:** whoever can push a tag and run the workflow gets a valid
  signature.
  Never replace the public key in one step — installed copies trust only the
  one they carry and would refuse every update for good. Rotation takes two
  releases, see `tools/new-update-key.ps1`. Copies that skipped the transitional
  release know only the old key, so later releases should carry both signatures:
  `Verify` accepts several, one per line, but `sign-checksums.ps1` writes one for
  now;
- `Process.Start(url, UseShellExecute)` launches anything, not just a browser
  (file://, UNC) — every URL coming from external data is checked for https.

The second place where external data reaches the disk is the model download
(`Core/ModelStore.cs`). The rules are the same: a host from a closed list over
HTTPS (`IsTrustedUrl`), a mandatory SHA-256 check **before** decompression and
before the file gets its real name (we write to `.part`), the file name taken
from the package description rather than from the server's response and passed
through `Path.GetFileName`, and a size cap. A model is not executed, but a
native library parses it — a corrupted or substituted file there gives exactly
what a substituted exe would. The download is resumable (Range): if the server
did not answer with 206, the `.part` is thrown away and fetched again —
otherwise the beginning would be appended to the remainder.

Typed text lives in memory only (`TypingBuffer`) — it is not logged, not written
to disk, not sent anywhere. The only thing that goes to disk is settings.json.
The mutex is `Local\`, not `Global\`: a global name would let a neighbouring
user block the program from starting forever.

## Traps

- The LL keyboard hook is disabled by Windows on timeout while debugging (F5) —
  test with **Ctrl+F5** or the published exe.
- **"The program stopped working at some point" — two known mechanisms, and both
  are handled by the watchdog in `App.OnHookWatchdog` (every 20 s).**
  1. *The hook was removed by the system.* Windows silently removes
     WH_KEYBOARD_LL if the callback did not answer within
     `LowLevelHooksTimeout` (300 ms). The callback lives on the thread that
     installed the hook. It used to be the UI thread, which also waits for
     modifiers to be released (up to a second), types long text in chunks with
     `Sleep` between them and pauses before restoring focus — and our own
     `SendInput` events pass through our own hook too. **Fixed at the root by
     `HookThread`**: the hooks now live on a thread that does nothing but take
     input. `KeyboardHook.Revive()` stays as insurance; it learns about a
     removed hook from `UnhookWindowsHookEx` returning false.
  2. *A stuck modifier.* The key-up does not always arrive: it is eaten by the
     secure desktop (a UAC prompt), a session switch, RDP — and for the **Pause**
     key the driver sends an extra Ctrl press that will never get its matching
     release. The modifier is then considered held forever and no chord matches
     any more. `KeyboardHook.DropStuckKeys` throws away anything "held" for
     longer than a minute: a live chord can never fall under such a threshold.
  The watchdog reinstalls the hook only at a quiet moment — reinstalling clears
  the set of held keys, and doing it mid-chord would break the shortcut under
  the user's fingers.
- A hotkey must ignore auto-repeat (`KeyEvent.IsRepeat`): Windows sends a stream
  of WM_KEYDOWN while a key is held, and a modifier-only chord would otherwise
  fire dozens of times per hold. The hook keeps a list of held keys via KEYUP.
- `SendBackspaces` clears the modifiers before EVERY Backspace, not once before
  the loop: a held key restores the state through auto-repeat, and the Backspace
  goes out as Win+Backspace (does nothing) or Ctrl+Backspace (deletes the whole
  word).
- Our own layout switches are marked with `LayoutTracker.NoteSelfSwitch()`,
  otherwise the tracker takes them for manual ones and clears the buffer —
  breaking expansion.
- Any chord with Ctrl/Alt (other than bare modifiers) must clear the buffer: it
  is a command to the application, and it may change the text in any way.
  `Ctrl+A` especially — without a reset the buffer stays non-empty, the scope
  path is taken, and the very first Backspace eats the whole selection. Bare
  modifiers must NOT clear it: modifier-only hotkeys fire on exactly those.
- **A row of buttons goes only through `ButtonBar`, and the width is passed to it
  explicitly.** Neither `Anchor` nor `Dock` will do: both depend on how the
  parent computes its own width, and gave different results in different
  windows — the right edge of the buttons ended up either past the border or
  flush against it. `ButtonBar.Create` takes the window's `contentWidth`, gets
  its height from the font (`Theme.TextRowHeight`) and does not depend on the
  parent at all. Six attempts were burned on this.
- **Tab height is measured AFTER layout (`FitPages` from `OnLoad`), not while
  building.** Before layout the card widths are unknown, paragraphs wrap
  somewhere other than where they will, and the height comes out invented: the
  window once stretched to twice the screen height with gaping holes between the
  cards. WinForms does not lay out an invisible tab at all — during the
  measurement each one is shown for an instant. The `Card` is given its width
  right at construction: with the default 200 px the rows inside wrap paragraphs
  twenty times over. The window height is capped by the screen's working area;
  once capped, the page scrolls rather than the window, and the header and
  buttons stay put. This surfaced when cards with long paragraphs were added to
  the "Behaviour" tab.
- **`IncludeNativeLibrariesForSelfExtract` without
  `IncludeAllContentForSelfExtract` breaks voice input.** As soon as a
  single-file exe extracts anything, `AppContext.BaseDirectory` points at the
  extraction folder rather than at the folder with the exe. Whisper.net looks
  for its libraries strictly in `<BaseDirectory>\runtimes\win-x64` and ships
  them there as ORDINARY files (`None` with `TargetPath`), not as NuGet native
  assets — so the first flag does not pick them up, they stay next to the exe,
  and recognition fails with "Native Library not found in default paths". Both
  flags are required: then everything is extracted with its paths intact.
- **Every `GetPreferredSize` of ours must return no less than `MinimumSize`
  (`Theme.AtLeastMinimum`).** The parent lays the row out by the size the
  control names, and the control then brings its actual width up to
  `MinimumSize` in `SetBoundsCore` anyway. Name a size smaller than the minimum
  and the control spills out of the cell allotted to it, and the PARENT clips
  it. From the outside this looks like "the button is cut off", even though the
  button is exactly the size it needs and every padding is in place. That is how
  "Got it" was clipped: by its text it asked for 98 px, `MinimumSize` held 168,
  the row was laid out at 98, it was drawn at 168, and the extra 70 were cut off
  by the edge of the panel. Six attempts adjusted paddings and window widths —
  that is, the wrong place.
- **NOTHING SCALES US BY DPI — every pixel number goes through `Theme.Px()`.**
  The forms use `AutoScaleMode.Dpi`, but `AutoScaleDimensions` is empty on
  hand-written windows (the Visual Studio designer fills it in, and we have
  none). With an empty value WinForms treats the factor as one and touches no
  size at all: not `Size`, not `MinimumSize`, not absolute `TableLayoutPanel`
  columns. The font meanwhile is specified in points and is drawn larger at 125%
  on its own — the text grows, the box does not. Hence the WHOLE class of
  "clipped" defects: a button does not fit a 420-wide row, a 24×24 badge does
  not fit its column. At 100% there is no discrepancy at all — which is why, on
  screenshots taken with scaling, the cause read as a layout mistake six times
  over.
- **Any background we paint goes through `Theme.EffectiveBackColor(this)`, never
  `Parent.BackColor`.** On a transparent parent `BackColor` returns
  `Color.Transparent`, and `Graphics.Clear(Color.Transparent)` fills with
  ARGB(0,255,255,255) — that is, white. In the dark theme this shows wherever a
  control does not cover its own rectangle: light corners behind the rounded
  cards, a light strip at the bottom where the shadow is, a white square under
  the round badge in `Notice`. Caught three times — on the button, on the badge
  and on the card.
- The window-size safety net in `ThemedForm.OnShown` measures the content INSIDE
  the root panel, not the panel itself (its right edge IS the current width —
  comparing it with itself plus a padding grew the window on every show), and
  when it does grow the window it turns `AutoSize` off: otherwise the next
  layout pass returns the form to its own undersized preferred size and the fix
  does not survive to be painted.
- **No hard-coded heights on controls with text.** `Theme.TextRowHeight` and
  `KeyRowHeight` are computed from the font: at 125–150% Windows scaling a line
  is taller than 30–34 pixels and a constant clips the text. Three things burned
  on this: the language switch, the steppers and the button row (`ButtonBar`
  used to set its own height to 34 and cut the buttons). Height is dictated by
  `GetPreferredSize`, width by the layout column; `MinimumSize` on buttons holds
  the width only.
- In `SettingsForm` row labels must have a `MaximumSize` width: an AutoSize
  label without a limit demands the full width and pushes the right-hand control
  past the card's edge.
- A single tap of Alt activates the menu bar, a single tap of Win opens the
  Start menu — both steal focus, so `Sender.CancelMenuActivation()` (a Ctrl tap
  while the modifier is held) is called before any work. Win must be checked
  too: we only swallow the key that completed the chord, and if Win was pressed
  first, its key-down went to the system intact.
- **`GetAsyncKeyState` lies about our own modifiers — this is the main source of
  "the hotkey does not come together as a chord".** The key state in the system
  is not updated after `Handled = true` (the system never saw the swallowed
  press), and `ReleaseHotkeyModifiers`/`CancelMenuActivation` inject Alt/Win
  key-ups — after which the system considers the key released for the rest of
  the hold. The symptom: "Alt, then Win" fell apart into two separate presses
  while "Win, then Alt" came together. That is why modifiers in `KeyboardHook`
  are computed from `_physicallyDown` (built from the event stream itself), with
  `GetAsyncKeyState` left as a fallback behind an "or". For the same reason
  `HotkeyRecordDialog` keeps its own list of held keys.
- The hook delivers the **specific L/R variants** of the modifiers (`0xA4`/`0xA5`
  for Alt); the generic `VK_MENU` never arrives — both codes must be checked.
- `WaitForModifiersReleased()` is mandatory before Backspace: a held Ctrl turns
  Backspace into Ctrl+Backspace (deleting the whole word).
- SendInput in large batches gets lost in Electron/React. It is precisely the
  LARGE ones that are lost — when the whole string goes out in a single call;
  `Sender.ChunkSize` (8) sends ten at a time and a phrase is rewritten in tens
  of milliseconds instead of a second. The batch must also stay short because
  clearing the modifiers is repeated in each one: no more than the auto-repeat
  interval (~30 ms) may pass between two clears, or a held Alt comes back. The
  "Type slowly, one character at a time" setting restores the old behaviour
  (`ChunkSize = 1`).
- **`SendUnicode` must clear Alt before EVERY character.** Windows chooses
  WM_CHAR or WM_SYSCHAR by the state of Alt specifically: under a held Alt the
  character goes out as WM_SYSCHAR, input fields ignore it, and the text simply
  never appears. Ctrl does not affect KEYEVENTF_UNICODE. Hence the difference
  "Ctrl+Win works, Alt+Win does not": `WaitForModifiersReleased` waits no longer
  than a second, and a chord is held longer than that.
- **The Win key is not delivered to a WinForms form** — the shell takes it, and
  KeyDown never arrives. That is why `HotkeyRecordDialog` listens to its own
  `KeyboardHook` rather than to form events: otherwise a chord ending in Win was
  recorded as a stump without Win and then silently matched nothing. As a bonus,
  exactly what `HotkeyConfig.Matches` will see is recorded — the same vk and the
  same flags.
- The settings have a "PROBE" card with its own hook: it shows what actually
  reached the program and whether it matched. A silent hotkey is
  indistinguishable from a broken program — without that little window the cause
  had to be guessed.
- Autostart must NOT be duplicated in `settings.json`. The installer writes
  `HKCU\...\Run` itself (the `autostart` task), and saving settings with a copy
  of the field (default `false`) wiped that entry the first time the window was
  opened — the first user got "the checkbox in the installer does nothing". The
  window reads `Autostart.IsEnabled()` and writes `Autostart.Set(...)`, and
  nowhere else.
- Hotkeys must not coincide: `App.OnKeyDown` checks layout first and never
  reaches the second comparison — the second hotkey stays silent without a
  single sign. Filtered out in `Sanitize()` and when saving the settings.
- The replace dialog takes focus, so the selection is read BEFORE it is shown,
  and the window the selection lives in is remembered via `GetForegroundWindow`
  and restored via `SetForegroundWindow` before typing. Without a pause after
  the restore the first characters go to the still-closing dialog and vanish.
- **A runaway conversion must be stoppable, and a huge selection must not start
  one.** Reported: the user missed an input field by a little, pressed Ctrl+A —
  selecting an entire read-only page — then the layout hotkey, and thousands of
  characters began typing themselves one by one. The characters went nowhere
  while the page had focus; then the user clicked into the real field and the
  rest of the flood landed there. Nothing could stop it. Two guards, both
  needed:
  - `App.MaxSelectionLength` (2000) refuses an oversized selection and SAYS SO
    through `Notice` — the hotkey fixes a phrase, not a document, and silence
    would be indistinguishable from a broken program.
  - `Sender.SendUnicode`/`SendBackspaces` return `false` when they stopped early
    and check between chunks for a foreground-window change, Esc, or a fresh
    mouse click — each means the text is no longer going where it was aimed.
    **The checks are direct API calls, not our hook**: they were written when
    the hook lived on this same thread, sitting in a `Sleep` loop and pumping no
    messages. The hook now has its own thread, so it could report Esc and clicks
    itself; the polling stays because it needs no cross-thread plumbing and
    `GetForegroundWindow`/`GetAsyncKeyState` need no message pump. The mouse is compared against its state at the start,
    so a button still held from selecting text does not abort instantly.
    A caller that chains erase-then-type must check the first result: after an
    interrupted erase, typing would land on top of the remainder.
- **THE INSTALLER IS BUILT WITHOUT `PublishSingleFile`; only the portable
  archive is one file.** A single-file exe with
  `IncludeAllContentForSelfExtract` extracts EVERYTHING — managed assemblies
  included — to `%TEMP%\.net\...` and loads them from there, instead of mapping
  them out of the exe. An assembly a feature has not used yet is not open, so
  nothing stops a temp cleanup (Storage Sense, Disk Cleanup, an antivirus) from
  deleting it, and oops sits in the tray for days. **And .NET does not
  re-extract when the folder already exists** — it reuses the damaged one, so a
  single cleanup breaks the feature permanently, at every launch afterwards.
  Reported that way: `FileNotFoundException: System.Text.RegularExpressions`
  from `TextReplacer.Apply`, the first place regular expressions are touched at
  all, on every press of the replace hotkey. Deleting `%TEMP%\.net\oops`
  cured it.
  An installed copy has no use for a single file — it lives in its own folder —
  so `installer\build.ps1` and the release workflow publish it as a plain
  folder into `build\app`, and `Oops.iss` takes that whole tree. No extraction,
  nothing to clean, and `runtimes\win-x64` sits next to the exe, which is
  exactly where Whisper looks by default.
  The portable archive must stay one file, so it keeps single-file and both
  extraction flags, published separately into `build\portable`. It therefore
  keeps the exposure — `Program.PinLazyAssemblies` touches the regex assembly at
  startup while the folder is certainly intact (a loaded assembly is mapped and
  its file cannot be deleted), but that covers only the managed assemblies named
  there. `Notice.Crash` recognises a missing-file failure and says so instead of
  offering to file a bug.
  The two publishes go to SEPARATE output folders on purpose: one output
  directory would mix a bundled exe with loose assemblies from the other build.
- **Text is typed only where it was meant for.** The window is taken in
  `App.OnKeyDown`, at the moment of the press, and passed to every
  `Sender.SendBackspaces`/`SendUnicode` as `target`; without it the guard would
  adopt whatever window happens to be active by then. Results that take seconds
  (translation, dictation) also remember `Place` — the window plus an activity
  counter bumped by any click or non-hotkey key: inside the same window the
  caret may already be elsewhere, and erasing would eat somebody else's text.
  When the place is gone the text is not dropped silently and no window is
  opened mid-typing: `TextNotInserted` shows a balloon and a tray menu item
  (a balloon alone gets missed, and Do Not Disturb hides it); either shows the
  text with a Copy button. Any new feature that types later than the press
  must do the same.
- **Whatever makes the voice hotkey deaf must stop the recording**
  (`App.EndVoice`): turning the program off, opening settings, locking the
  session. Otherwise the microphone stays on with nothing to turn it off. What
  was said is not thrown away: it goes to `TextNotInserted`.
- **Detecting "is a text field focused" is NOT a usable guard** — it was
  considered for the case above and rejected. `GetGUIThreadInfo().hwndCaret` is
  empty in Chromium, Electron and anything else that draws its own caret, which
  is most of what people type into; matching window class names fails on every
  custom control. Such a check would turn the program off precisely where it is
  needed and leave "the hotkey does nothing" with no explanation.
- **Never `Application.Exit()` — exit through `TrayContext.ExitThread()`.**
  `Application.Exit` stops the message loops of EVERY thread, the hook thread
  included, and only then runs our shutdown — which unhooks by invoking into
  that already dead thread. The exit failed, the process stayed alive holding
  its DLLs, and two users updating to 2.3.0 got an installer stuck on a locked
  `Accessibility.dll` until they killed oops by hand. Hence: the update dialog
  returns OK and the tray exits; `HookThread.Invoke` skips a dead thread;
  `App.Dispose` runs each step on its own (`Quietly`). And `Oops.iss` has
  `CloseApplications=force`: a tray app with no window never sees Restart
  Manager's polite request, and older versions still exit the broken way.
- An empty scope step (`ScopeEditor`, "nothing left to expand") does NOT update
  `_lastPressUtc`. Otherwise frequent presses extend the expansion window
  forever: a person presses the hotkey once a second and sees nothing at all.
