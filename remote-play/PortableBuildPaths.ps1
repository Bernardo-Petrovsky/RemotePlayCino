# Shared by the portable compiler, launchers and build regression checks (PowerShell 5.1+).
function Get-PortableDependencyFiles {
    @('msquic.dll','SDL3.dll','SDL3-LICENSE.txt','Wired-Pro2-LICENSE.txt','ffmpeg/ffmpeg.exe','ffmpeg/LICENSE','ffmpeg/README.txt')
}

function Get-PortableDistributions {
    param([Parameter(Mandatory=$true)][string]$DistRoot)
    if (-not (Test-Path -LiteralPath $DistRoot -PathType Container)) { return }
    foreach ($directory in (Get-ChildItem -LiteralPath $DistRoot -Directory)) {
        if ($directory.Name -match '^RemotePlayCino[ -]+V[ -]*(\d+\.\d+\.\d+(?:\.\d+)?)$') {
            [pscustomobject]@{
                Directory = $directory.FullName
                Version = [version]$Matches[1]
                HasProfile = Test-Path -LiteralPath (Join-Path $directory.FullName 'Datos') -PathType Container
            }
        }
    }
}

function Resolve-PortableOutputDirectory {
    param([Parameter(Mandatory=$true)][string]$DistRoot, [Parameter(Mandatory=$true)][string]$Version)
    $current = @(Get-PortableDistributions -DistRoot $DistRoot | Where-Object { $_.Version -eq [version]$Version })
    $profiles = @($current | Where-Object { $_.HasProfile })
    if ($profiles.Count -gt 1) { throw 'Hay varios perfiles Datos para esta version. Indica -OutputPath para elegir la entrega.' }
    if ($profiles.Count -eq 1) { return $profiles[0].Directory }
    $canonical = [IO.Path]::GetFullPath((Join-Path $DistRoot ("RemotePlayCino V $Version")))
    if (@($current | Where-Object { $_.Directory -eq $canonical }).Count -gt 0) { return $canonical }
    if ($current.Count -gt 0) { return ($current | Sort-Object Directory | Select-Object -First 1).Directory }
    return $canonical
}

function Get-MissingPortableDependencies {
    param([Parameter(Mandatory=$true)][string]$Directory)
    foreach ($name in (Get-PortableDependencyFiles)) {
        $path = Join-Path $Directory $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) { $name }
    }
}

# After a successful replacement, a signature belongs only to the bytes it signed.
function Move-ObsoletePortableSignature {
    param([string]$Signature, [string]$PreviousHash, [string]$NewHash, [string]$WorkRoot)
    if ($PreviousHash -ieq $NewHash -or !(Test-Path -LiteralPath $Signature -PathType Leaf)) { return }
    if ((Get-Item -LiteralPath $Signature -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'La firma es un enlace. Revisa la entrega antes de reemplazarla.'
    }
    $archive = Join-Path $WorkRoot ('anterior-' + [guid]::NewGuid().ToString('N') + '.sig')
    [IO.File]::Move($Signature, $archive)
}

function Resolve-PortableDependenciesDirectory {
    param([Parameter(Mandatory=$true)][string]$DistRoot, [string]$PreferredDirectory = '')
    $candidates = @()
    if ($PreferredDirectory) { $candidates += $PreferredDirectory }
    $candidates += @(Get-PortableDistributions -DistRoot $DistRoot | Sort-Object Version -Descending | ForEach-Object { $_.Directory })
    $candidates += $DistRoot
    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (@(Get-MissingPortableDependencies -Directory $candidate).Count -eq 0) { return [IO.Path]::GetFullPath($candidate) }
    }
    throw 'No hay una entrega con todas las dependencias y licencias. Indica -DependenciesDirectory.'
}
