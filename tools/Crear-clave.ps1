# Crea, una sola vez, la clave con la que el autor firma las actualizaciones.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
& dotnet run --project (Join-Path $PSScriptRoot 'Firma/Firma.csproj') -c Release -- crear $root
if ($LASTEXITCODE -ne 0) { throw 'No se creo la clave.' }
