param([string]$WorkDirectory = (Join-Path $PSScriptRoot ('../build/failure-test-' + [guid]::NewGuid().ToString('N').Substring(0,8))))
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($WorkDirectory)
if (Test-Path -LiteralPath $root) { throw 'Usa una carpeta nueva para las pruebas.' }
$source = Join-Path $root 'remote-play'
$delivery = Join-Path $root 'dist/RemotePlayCino-V0.15.0'
[IO.Directory]::CreateDirectory($source) | Out-Null
[IO.Directory]::CreateDirectory((Join-Path $delivery 'Datos')) | Out-Null
foreach ($name in @('Compilar-portable.ps1','PortableBuildPaths.ps1','Preparar-publicacion.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot ('../remote-play/'+$name)) -Destination $source
}
. (Join-Path $source 'PortableBuildPaths.ps1')
foreach ($name in (Get-PortableDependencyFiles)) {
    $path = Join-Path $delivery $name
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
    [IO.File]::WriteAllText($path, 'dependency fixture')
}
$exe = Join-Path $delivery 'RemotePlayCino.exe'
$settings = Join-Path $delivery 'Datos/settings.json'
[IO.File]::WriteAllText($exe, 'previous executable fixture')
[IO.File]::WriteAllText($settings, '{"ClientName":"preserved fixture"}')
[IO.File]::WriteAllText((Join-Path $source 'RemotePlay.csproj'), '<Project><PropertyGroup><Version>0.15.0</Version></PropertyGroup></Project>')
$exeHash = (Get-FileHash -LiteralPath $exe).Hash
$settingsHash = (Get-FileHash -LiteralPath $settings).Hash
# Discovery and payload preparation are real; only the failing compiler is simulated.
function dotnet { $global:LASTEXITCODE = 1 }
$rejected = $false
try { & (Join-Path $source 'Compilar-portable.ps1') -WorkDirectory (Join-Path $root 'build/failed') }
catch {
    if ($_.Exception.Message -notlike '*No se pudo compilar el EXE*') { throw }
    $rejected = $true
}
if (-not $rejected) { throw 'No se detecto el fallo del compilador.' }
if ((Get-FileHash -LiteralPath $exe).Hash -ne $exeHash) { throw 'Se modifico el EXE anterior.' }
if ((Get-FileHash -LiteralPath $settings).Hash -ne $settingsHash) { throw 'Se modificaron las preferencias.' }
if (Test-Path -LiteralPath (Join-Path $root 'dist/RemotePlayCino V 0.15.0')) { throw 'Se creo una segunda entrega.' }
Write-Output 'PASS Compilacion fallida en carpeta con guiones conserva EXE, Datos y destino original (compilador simulado).'
