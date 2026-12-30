param([string]$WorkDirectory = (Join-Path $PSScriptRoot ('../build/path-tests-' + [guid]::NewGuid().ToString('N').Substring(0,8))))
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../remote-play/PortableBuildPaths.ps1')
$root = [IO.Path]::GetFullPath($WorkDirectory)
if (Test-Path -LiteralPath $root) { throw 'Usa una carpeta nueva para las pruebas.' }
[IO.Directory]::CreateDirectory($root) | Out-Null
$checks = 0
function Assert-Equal($Actual, $Expected, [string]$Name) {
    if ($Actual -ne $Expected) { throw ("FAIL $Name : $Actual != $Expected") }
    $script:checks++
    Write-Output ("PASS $Name")
}
function New-Dependencies([string]$Directory) {
    foreach ($name in (Get-PortableDependencyFiles)) {
        $path = Join-Path $Directory $name
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
        [IO.File]::WriteAllText($path, 'test fixture')
    }
}
foreach ($name in @('RemotePlayCino V 0.15.0','RemotePlayCino-V0.15.0','RemotePlayCino V0.15.0','RemotePlayCino-V-0.15.0')) {
    $dist = Join-Path $root ([guid]::NewGuid().ToString('N'))
    $directory = Join-Path $dist $name
    New-Dependencies $directory
    Assert-Equal (Resolve-PortableOutputDirectory $dist '0.15.0') $directory ("Reutiliza $name")
    Assert-Equal (Resolve-PortableDependenciesDirectory $dist) $directory ("Detecta dependencias en $name")
}
$dist = Join-Path $root 'carpeta con espacios [perfil]'
$old = Join-Path $dist 'RemotePlayCino V 0.9.0'
$new = Join-Path $dist 'RemotePlayCino-V0.15.0'
New-Dependencies $old
New-Dependencies $new
(Get-Item -LiteralPath $old).LastWriteTime = [datetime]::Now.AddDays(1)
Assert-Equal (Resolve-PortableDependenciesDirectory $dist) $new 'Orden numerico antes que fecha de modificacion'
Assert-Equal (Resolve-PortableDependenciesDirectory $dist $old) $old 'Prefiere las dependencias de la entrega seleccionada'
Remove-Item -LiteralPath (Join-Path $new 'SDL3-LICENSE.txt')
Assert-Equal (Resolve-PortableDependenciesDirectory $dist) $old 'Descarta carpetas incompletas'
Assert-Equal (@(Get-MissingPortableDependencies $new) -join ',') 'SDL3-LICENSE.txt' 'Informa la licencia faltante'
New-Dependencies $new
$canonical = Join-Path $dist 'RemotePlayCino V 0.15.0'
New-Dependencies $canonical
[IO.Directory]::CreateDirectory((Join-Path $new 'Datos')) | Out-Null
$settings = Join-Path $new 'Datos/settings.json'
[IO.File]::WriteAllText($settings, '{"ClientName":"fixture"}')
$before = (Get-FileHash -LiteralPath $settings).Hash
Assert-Equal (Resolve-PortableOutputDirectory $dist '0.15.0') $new 'Conserva la carpeta que tiene Datos'
Assert-Equal (Get-FileHash -LiteralPath $settings).Hash $before 'No modifica preferencias al resolver rutas'
[IO.Directory]::CreateDirectory((Join-Path $canonical 'Datos')) | Out-Null
$rejected = $false
try { Resolve-PortableOutputDirectory $dist '0.15.0' | Out-Null } catch { $rejected = $true }
Assert-Equal $rejected $true 'Rechaza perfiles ambiguos'
Assert-Equal (Resolve-PortableOutputDirectory $dist '0.16.0') (Join-Path $dist 'RemotePlayCino V 0.16.0') 'Destino para una version nueva'
$flat = Join-Path $root 'dependencias planas'
New-Dependencies $flat
Assert-Equal (Resolve-PortableDependenciesDirectory $flat) $flat 'Admite dependencias directamente en dist'
$sig = Join-Path $root 'RemotePlayCino.exe.sig'
[IO.File]::WriteAllText($sig, 'signature fixture')
Move-ObsoletePortableSignature -Signature $sig -PreviousHash 'abc' -NewHash 'ABC' -WorkRoot $root
Assert-Equal (Test-Path -LiteralPath $sig) $true 'Conserva firma si no cambia el EXE'
Move-ObsoletePortableSignature -Signature $sig -PreviousHash 'abc' -NewHash 'def' -WorkRoot $root
Assert-Equal (Test-Path -LiteralPath $sig) $false 'El EXE distinto no hereda la firma'
Assert-Equal (Get-ChildItem -LiteralPath $root -Filter 'anterior-*.sig').Count 1 'Aparta solo la firma anterior'
Write-Output ("Checks=$checks; WorkDirectory=$root")
