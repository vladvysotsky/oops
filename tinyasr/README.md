# oops-tinyasr

A small separate program that oops starts for dictation when the Telegram model is
chosen in the settings. It takes audio on stdin and answers with text on stdout.
Nothing goes to the network or to the disk.

**License: GPL-3.0-or-later** (`LICENSE`), because it is built on
[tinyasr](https://github.com/dkaraush/tinyasr). oops itself is MIT: the two are
separate programs that talk through a pipe.

Build: `pwsh -File tools\build-tinyasr.ps1` (needs [Rust](https://rustup.rs)).
The protocol is described at the top of `src/main.rs`.
