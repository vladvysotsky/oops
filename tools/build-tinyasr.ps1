# Собирает oops-tinyasr.exe — распознаватель речи для модели Telegram.
#
#   pwsh -File tools\build-tinyasr.ps1
#
# Кладёт его в build\tinyasr, оттуда его забирает Oops.csproj.
#
# Нужен Rust: winget install Rustlang.Rustup. Visual Studio не нужна: берём
# вариант Rust со своим компоновщиком (…-gnu) — один и тот же здесь и в CI.
#
#   -Optional  нет Rust — предупредить и выйти: oops соберётся и без него,
#              только без модели Telegram

[CmdletBinding()]
param([switch] $Optional)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$Toolchain = "1.97.0-x86_64-pc-windows-gnu"
$RepoRoot  = Split-Path $PSScriptRoot -Parent
$Source    = Join-Path $RepoRoot "tinyasr"
$OutDir    = Join-Path $RepoRoot "build\tinyasr"

if (-not (Get-Command rustup -ErrorAction SilentlyContinue)) {
    $message = "Rust не найден — модель Telegram в сборку не попадёт. Поставить: winget install Rustlang.Rustup"
    if ($Optional) { Write-Warning $message; return }
    throw $message
}

# Уже стоит — в сеть не ходим: install проверяет обновления даже для точной
# версии и без сети падает.
$installed = rustup toolchain list | Where-Object { ($_ -split ' ')[0] -eq $Toolchain }
if (-not $installed) {
    rustup toolchain install $Toolchain --profile minimal --no-self-update
    if ($LASTEXITCODE -ne 0) {
        $message = "rustup: код возврата $LASTEXITCODE"
        if ($Optional) { Write-Warning "$message — модель Telegram не собрана заново"; return }
        throw $message
    }
}

cargo "+$Toolchain" build --release --locked --manifest-path (Join-Path $Source "Cargo.toml") --target-dir (Join-Path $Source "target")
if ($LASTEXITCODE -ne 0) { throw "cargo: код возврата $LASTEXITCODE" }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
Copy-Item (Join-Path $Source "target\release\oops-tinyasr.exe") $OutDir -Force
Write-Host "Готово: $OutDir\oops-tinyasr.exe" -ForegroundColor Green
