param(
    [string]$ProjectPath = (Join-Path $PSScriptRoot 'RemotePlay.csproj'),
    [string]$DependenciesDirectory = '',
    [string]$OutputPath = '',
    [string]$PublicationDirectory = '',
    [string]$WorkDirectory = (Join-Path $PSScriptRoot '..\build\portable-current')
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'PortableBuildPaths.ps1')
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$distRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\dist'))
[xml]$project = Get-Content -LiteralPath $ProjectPath -Raw
$version = @($project.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
if ($version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') { throw 'La version del proyecto no tiene un formato valido.' }
$automatic = [string]::IsNullOrWhiteSpace($OutputPath)
if ($automatic) {
    $OutputPath = Join-Path (Resolve-PortableOutputDirectory -DistRoot $distRoot -Version $version) 'RemotePlayCino.exe'
}
if ([string]::IsNullOrWhiteSpace($DependenciesDirectory)) {
    $DependenciesDirectory = Resolve-PortableDependenciesDirectory -DistRoot $distRoot -PreferredDirectory (Split-Path $OutputPath -Parent)
}
$missing = @(Get-MissingPortableDependencies -Directory $DependenciesDirectory)
if ($missing.Count -gt 0) { throw ('Faltan dependencias o licencias: ' + ($missing -join ', ')) }
$workRoot = [System.IO.Path]::GetFullPath($WorkDirectory)
$managed = -not $PSBoundParameters.ContainsKey('WorkDirectory')
$backup = Join-Path $workRoot 'RemotePlayCino.anterior.exe'
if ($managed -and (Test-Path -LiteralPath $workRoot)) {
    if (((Get-Item -LiteralPath $workRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $workRoot -Recurse -Force -Attributes ReparsePoint) -or
        (Test-Path -LiteralPath $backup)) { throw 'Revisa enlaces o copias de recuperacion pendientes.' }
}
if ([string]::IsNullOrWhiteSpace($PublicationDirectory)) { $PublicationDirectory = Join-Path $workRoot 'publicacion' }
$payloadDirectory = Join-Path $workRoot 'dependencias'
# Security patches arrive with the runtime: update this version, QuicRecovery.csproj and packages.portable.lock.json together.
$runtimeVersion = '10.0.16'
$publishProperties = @("-p:RuntimeFrameworkVersion=$runtimeVersion", '-p:SelfContained=true', '-p:PublishSingleFile=true', '-p:EnableCompressionInSingleFile=true')
& dotnet restore $ProjectPath -r win-x64 $publishProperties
if ($LASTEXITCODE -ne 0) { throw 'No se pudo compilar el EXE portatil: fallo la restauracion de paquetes.' }
$packageRoot = [string](& dotnet msbuild $ProjectPath -nologo -getProperty:NuGetPackageRoot)
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($packageRoot)) { throw 'No se pudo localizar la carpeta de paquetes NuGet.' }
# msquic.dll must match the runtime being published, never the copy left by an earlier delivery.
$runtimeQuic = Join-Path $packageRoot.Trim() "microsoft.netcore.app.runtime.win-x64/$runtimeVersion/runtimes/win-x64/native/msquic.dll"
if (-not (Test-Path -LiteralPath $runtimeQuic -PathType Leaf)) { throw "Falta msquic.dll en el runtime $runtimeVersion." }
[System.IO.Directory]::CreateDirectory($payloadDirectory) | Out-Null
$files = @(Get-PortableDependencyFiles)
$manifest = @(foreach ($name in $files) {
    $source = if ($name -eq 'msquic.dll') { $runtimeQuic } else { Join-Path $DependenciesDirectory $name }
    $target = Join-Path $payloadDirectory $name
    [System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($target)) | Out-Null
    Copy-Item -LiteralPath $source -Destination $target
    [pscustomobject]@{ Name=$name; Size=(Get-Item -LiteralPath $target).Length; Sha256=(Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant() }
})
[System.IO.File]::WriteAllText((Join-Path $payloadDirectory 'manifest.json'), ($manifest | ConvertTo-Json), [System.Text.UTF8Encoding]::new($false))
$payload = Join-Path $workRoot ('dependencias-' + [guid]::NewGuid().ToString('N').Substring(0,8) + '.zip')
if ($managed) { $payload = Join-Path $workRoot 'dependencias.zip' }
# Entries must use "/" separators (Windows PowerShell's CreateFromDirectory writes "\"), which the app's manifest expects.
$payloadStream = [System.IO.File]::Create($payload)
$payloadArchive = New-Object System.IO.Compression.ZipArchive($payloadStream, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    # Reused work folders must not add stale files or profiles to the payload.
    foreach ($relative in ($files + @('manifest.json'))) {
        $payloadFile = Get-Item -LiteralPath (Join-Path $payloadDirectory $relative)
        $entryName = $payloadFile.FullName.Substring($payloadDirectory.TrimEnd('\').Length).TrimStart('\').Replace('\', '/')
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($payloadArchive, $payloadFile.FullName, $entryName, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally {
    $payloadArchive.Dispose()
    $payloadStream.Dispose()
}
$publishDirectory = Join-Path $workRoot 'publicado'
$workspaceRoot = Split-Path $PSScriptRoot -Parent
& dotnet publish $ProjectPath -c Release -r win-x64 --self-contained true $publishProperties "-p:PortablePayloadPath=$payload" "-p:PathMap=$workspaceRoot=C:\build" -o $publishDirectory
if ($LASTEXITCODE -ne 0) { throw 'No se pudo compilar el EXE portatil.' }
foreach ($name in @('msquic.dll','SDL3.dll')) {
    if ((Get-FileHash -LiteralPath (Join-Path $publishDirectory $name) -Algorithm SHA256).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $payloadDirectory $name) -Algorithm SHA256).Hash) { throw "La biblioteca compilada difiere del contenido portatil: $name" }
}
$destination = [System.IO.Path]::GetFullPath($OutputPath)
$built = Join-Path $publishDirectory 'RemotePlayCino.exe'
# Validate and prepare the clean publication before touching an installed executable.
& (Join-Path $PSScriptRoot 'Preparar-publicacion.ps1') -ExecutablePath $built -DestinationDirectory $PublicationDirectory -ExpectedVersion $version
$expectedHash = (Get-FileHash -LiteralPath $built -Algorithm SHA256).Hash
$keep = [System.IO.Path]::GetDirectoryName($destination)
$upgradeFrom = $null
$replaced = $false
if ($automatic -and !(Test-Path -LiteralPath $keep)) {
    $installed = @(Get-PortableDistributions -DistRoot $distRoot)
    if ($installed.Count -gt 1) { throw 'Varias entregas existentes. Indica -OutputPath para evitar mezclar perfiles.' }
    if ($installed.Count -eq 1) {
        $prior = $installed[0]
        $oldExe = Join-Path $prior.Directory 'RemotePlayCino.exe'
        if ($prior.Version -ge [version]$version -or $prior.Directory -ine [IO.Path]::GetFullPath($DependenciesDirectory) -or
            ((Get-Item -LiteralPath $prior.Directory -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-ChildItem -LiteralPath $prior.Directory -Force -Recurse -Attributes ReparsePoint) -or
            (Get-Item -LiteralPath $oldExe).VersionInfo.ProductVersion.Split('+')[0] -ne $prior.Version.ToString() -or
            (Get-FileHash -LiteralPath $oldExe).Hash -ine (Get-Content -LiteralPath ($oldExe+'.sha256') -Raw).Trim()) {
            throw 'No se pudo verificar la entrega anterior. Se conserva sin modificar.'
        }
        $upgradeFrom = $prior.Directory
        [IO.Directory]::Move($upgradeFrom, $keep)
    }
}
try {
[System.IO.Directory]::CreateDirectory($keep) | Out-Null
# Keep dependencies beside the EXE, including when dist itself was the dependency source.
foreach ($name in $files) {
    $copyTarget = Join-Path $keep $name
    if ($name -eq 'msquic.dll' -or -not (Test-Path -LiteralPath $copyTarget)) {
        [System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($copyTarget)) | Out-Null
        Copy-Item -LiteralPath (Join-Path $payloadDirectory $name) -Destination $copyTarget -Force
    }
}
$temporary = $destination + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
try {
    Copy-Item -LiteralPath $built -Destination $temporary
    if ((Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash -ne $expectedHash) { throw 'La copia del EXE no coincide con la compilacion.' }
    if (Test-Path -LiteralPath $destination) {
        [System.IO.File]::Replace($temporary, $destination, $backup)
        $replaced = $true
    } else { [System.IO.File]::Move($temporary, $destination) }
} finally {
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force }
}
$hash = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
if ($hash -ine $expectedHash) { throw 'La huella del EXE instalado no coincide con la compilacion.' }
[System.IO.File]::WriteAllText($destination + '.sha256', $hash, [System.Text.UTF8Encoding]::new($false))
if (Test-Path -LiteralPath ($destination + '.sig') -PathType Leaf) {
    $previousHash = if ($replaced) { (Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash } else { '' }
    Move-ObsoletePortableSignature -Signature ($destination + '.sig') -PreviousHash $previousHash -NewHash $hash -WorkRoot $workRoot
}
} catch {
    if ($replaced -and (Test-Path -LiteralPath $backup)) {
        [IO.File]::Copy($backup, $destination, $true)
        [IO.File]::WriteAllText($destination + '.sha256', (Get-FileHash -LiteralPath $destination).Hash.ToLowerInvariant())
    }
    if ($upgradeFrom) {
        [IO.Directory]::Move($keep, $upgradeFrom)
    }
    throw
}
[pscustomobject]@{ Executable=$destination; Version=(Get-Item -LiteralPath $destination).VersionInfo.ProductVersion; SHA256=$hash; Bytes=(Get-Item -LiteralPath $destination).Length; Payload=$payload } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $workRoot 'portable-compilado.json') -Encoding utf8
if ($managed -and $replaced -and (Test-Path -LiteralPath $backup)) { Remove-Item -LiteralPath $backup -Force }
Write-Output ('Portable listo: ' + $destination)
