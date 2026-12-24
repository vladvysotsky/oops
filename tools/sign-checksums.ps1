# Подписывает SHA256SUMS.txt. Запускается из release.yml, закрытый ключ берёт
# из переменной UPDATE_SIGNING_KEY.
#
#   -CheckOnly   только проверить, что ключ на месте и подходит к открытому.
#                Запускается в начале сборки: узнать о забытом секрете через
#                десять минут, после установщика, обидно.
#
# Подпись тут же сверяется с открытым ключом из репозитория. Если секрет и
# ключ в программе разошлись, релиз собрался бы как обычно, а обновиться на
# следующий не смог бы никто.

[CmdletBinding()]
param([string] $Path, [switch] $CheckOnly)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

if ([string]::IsNullOrWhiteSpace($env:UPDATE_SIGNING_KEY)) {
    throw "Нет секрета UPDATE_SIGNING_KEY. Ключ создаёт tools/new-update-key.ps1. " +
          "Добавьте секрет и перезапустите эту же сборку — номер версии не сгорел."
}
if (-not $CheckOnly -and -not $Path) { throw "Не указан файл" }

$sha256 = [Security.Cryptography.HashAlgorithmName]::SHA256
[byte[]] $data = if ($CheckOnly) { [Text.Encoding]::ASCII.GetBytes("check") }
                 else { [IO.File]::ReadAllBytes((Resolve-Path $Path)) }

$key = [Security.Cryptography.ECDsa]::Create()
try {
    $key.ImportFromPem($env:UPDATE_SIGNING_KEY)
    [byte[]] $signature = $key.SignData($data, $sha256)
}
finally { $key.Dispose() }

$keys = @(Get-ChildItem (Join-Path $PSScriptRoot ".." "Oops" "Resources") -Filter "update-key*.pem")
$trusted = $false
foreach ($file in $keys) {
    $public = [Security.Cryptography.ECDsa]::Create()
    try {
        $public.ImportFromPem([IO.File]::ReadAllText($file.FullName))
        if ($public.VerifyData($data, $signature, $sha256)) { $trusted = $true }
    }
    finally { $public.Dispose() }
}
if (-not $trusted) { throw "Секрет UPDATE_SIGNING_KEY не подходит ни к одному открытому ключу в Oops/Resources ($($keys.Count) шт.)" }

if ($CheckOnly) { Write-Host "Ключ подписи на месте"; return }
[IO.File]::WriteAllText("$((Resolve-Path $Path).Path).sig", [Convert]::ToBase64String($signature))
Write-Host "Подписано: $Path.sig"
