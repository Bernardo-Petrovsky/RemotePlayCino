# Firma el EXE exacto que se va a publicar. Escribe RemotePlayCino.exe.sig a su lado.
param([Parameter(Mandatory)][string]$Ejecutable)
$ErrorActionPreference = 'Stop'
$file = (Get-Item -LiteralPath $Ejecutable).FullName
& dotnet run --project (Join-Path $PSScriptRoot 'Firma/Firma.csproj') -c Release -- firmar $file
if ($LASTEXITCODE -ne 0) { throw 'No se firmo el ejecutable.' }
