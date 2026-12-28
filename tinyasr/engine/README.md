# tinyasr (unmodified copy)

Source of https://github.com/dkaraush/tinyasr at commit
`39021c5372df3d311c9968583c60331e03ab097b`, without the models, the web demo and
the benchmark. Copied rather than fetched at build time: the upstream repository
carries 1.3 GB of models, and the GPL asks us to provide the source of what we ship.

License: GPL-3.0-or-later, see `LICENSE`. Nothing here is edited; to update, copy
`src`, `include`, `Cargo.toml` and `LICENSE` from a newer commit and change the hash
above and in `ModelCatalog.cs` (the models are taken from the same commit).
