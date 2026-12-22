# Ejecuta las pruebas unitarias de RemotePlayCino. Compilar.ps1 lo llama antes de crear el EXE.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location -LiteralPath $root
try {
    & dotnet test (Join-Path $root 'remote-play-tests\RemotePlay.Tests.csproj') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Hay pruebas de RemotePlayCino que fallan.' }
} finally { Pop-Location }
