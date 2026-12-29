# Создаёт ключ, которым подписываются обновления. Нужен один раз.
#
#   pwsh -File tools\new-update-key.ps1
#
# Открытая половина ложится в Oops\Resources\ — её коммитят, она вшивается в
# программу. Закрытая попадает ТОЛЬКО в буфер обмена: на диск не пишется и на
# экран не выводится. Её место — секрет репозитория UPDATE_SIGNING_KEY и
# менеджер паролей.
#
# Смена ключа (-Rotate) идёт в два релиза, иначе установленные программы
# перестанут обновляться:
#   1. новый открытый ключ кладётся РЯДОМ со старым, секрет НЕ трогаем —
#      релиз подписан старым ключом и приносит людям новый;
#   2. только после этого релиза секрет меняется на новый закрытый ключ.
#
# Кто пропустит релиз из п. 1, знает только старый ключ. Поэтому дальше релизы
# стоит подписывать обоими: программа принимает в .sig несколько подписей, по
# одной в строке. sign-checksums.ps1 пока ставит одну — вторую надо добавить
# до п. 2. Если старый ключ утёк, так делать нельзя: таким людям — только
# скачать установщик вручную.

[CmdletBinding()]
param([switch] $Rotate)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }

function ConvertTo-Pem([string] $Label, [byte[]] $Bytes) {
    $body = [Convert]::ToBase64String($Bytes) -replace '(.{64})(?=.)', "`$1`n"
    "-----BEGIN $Label-----`n$body`n-----END $Label-----`n"
}

$dir = Join-Path $PSScriptRoot ".." "Oops" "Resources"
$existing = @(Get-ChildItem $dir -Filter "update-key*.pem")
if ($existing.Count -gt 0 -and -not $Rotate) {
    throw "Ключ уже есть: $($existing.Name -join ', '). Заменить его просто так нельзя: " +
          "установленные программы доверяют только ему. Для смены ключа есть -Rotate, порядок описан в начале скрипта."
}
$name = if ($existing.Count -eq 0) { "update-key.pem" } else { "update-key-$(Get-Date -Format yyyyMMdd).pem" }
$path = Join-Path $dir $name
if (Test-Path $path) { throw "$name уже существует" }

$key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    # Сначала буфер: не вышло — файла с открытым ключом без пары не останется.
    Set-Clipboard -Value (ConvertTo-Pem "PRIVATE KEY" $key.ExportPkcs8PrivateKey())
    [IO.File]::WriteAllText($path, (ConvertTo-Pem "PUBLIC KEY" $key.ExportSubjectPublicKeyInfo()))
}
finally { $key.Dispose() }

Write-Host "`nЗакрытый ключ — в буфере обмена. Больше его нигде нет." -ForegroundColor Green
Write-Host "1. Вставьте его в менеджер паролей: из секретов GitHub прочитать его обратно нельзя."
if ($Rotate -and $existing.Count -gt 0) {
    Write-Host "2. Секрет на GitHub пока НЕ меняйте — сначала выпустите релиз с новым открытым ключом." -ForegroundColor Yellow
} else {
    Write-Host "2. Откройте страницу и вставьте его в секрет с именем UPDATE_SIGNING_KEY:"
    Write-Host "   https://github.com/vladvysotsky/oops/settings/secrets/actions/new" -ForegroundColor Cyan
}
Read-Host "`nСделали? Нажмите Enter — буфер обмена очистится" | Out-Null
Set-Clipboard -Value " "
Write-Host "Если включён журнал буфера обмена (Win+V), удалите ключ и оттуда."
Write-Host "`nОсталось закоммитить открытый ключ:" -ForegroundColor Green
Write-Host "   git add Oops/Resources/$name" -ForegroundColor Cyan
Write-Host "   git commit -m `"Add the update signing public key`"" -ForegroundColor Cyan
Write-Host "   git push" -ForegroundColor Cyan
