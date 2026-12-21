[CmdletBinding()]
param(
    [ValidateSet(60,120)][int]$Fps = 120,
    [ValidateRange(3,120)][int]$Seconds = 20,
    [ValidateRange(1,3)][int]$Guests = 1,
    [string]$DependenciesDirectory = '',
    [string]$DotnetPath = 'dotnet',
    [string]$OutputPath = ''
)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $repo 'remote-play/PortableBuildPaths.ps1')
if ($DependenciesDirectory) { $DependenciesDirectory = [IO.Path]::GetFullPath($DependenciesDirectory) }
$deps = Resolve-PortableDependenciesDirectory -DistRoot (Join-Path $repo 'dist') -PreferredDirectory $DependenciesDirectory
$dotnet = (Get-Command $DotnetPath -ErrorAction Stop).Source
if (-not $OutputPath) {
    $OutputPath = Join-Path $repo ('build/mediciones/' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
}
$output = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath $output) { throw 'OutputPath must be a new directory; existing measurements are preserved.' }
New-Item -ItemType Directory -Path $output | Out-Null
$probe = Join-Path $repo 'build/frame-age-probe'
Push-Location $repo
try {
    & $dotnet publish 'tests/RemotePlayCino.QuicRecovery/QuicRecovery.csproj' -c Release "-p:DependenciesDirectory=$deps" -o $probe *> (Join-Path $output 'publish.log')
    if ($LASTEXITCODE -ne 0) { throw "Diagnostic compilation failed. See $output\publish.log" }
    foreach ($relative in (Get-PortableDependencyFiles)) {
        # msquic.dll must stay the copy supplied by the pinned self-contained runtime.
        if ($relative -eq 'msquic.dll') { continue }
        $target = Join-Path $probe $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $deps $relative) -Destination $target -Force
    }
    $exe = Join-Path $probe 'QuicRecovery.exe'
    $metadata = [ordered]@{
        StartedUtc = [DateTime]::UtcNow.ToString('o'); Fps = $Fps; Seconds = $Seconds; Guests = $Guests
        LogicalProcessors = [Environment]::ProcessorCount; Dotnet = $dotnet; Dependencies = $deps
        DiagnosticSha256 = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
        DiagnosticAssemblySha256 = (Get-FileHash -LiteralPath (Join-Path $probe 'QuicRecovery.dll') -Algorithm SHA256).Hash.ToLowerInvariant()
        FfmpegSha256 = (Get-FileHash -LiteralPath (Join-Path $probe 'ffmpeg/ffmpeg.exe') -Algorithm SHA256).Hash.ToLowerInvariant()
        SdlSha256 = (Get-FileHash -LiteralPath (Join-Path $probe 'SDL3.dll') -Algorithm SHA256).Hash.ToLowerInvariant()
        MsquicSha256 = (Get-FileHash -LiteralPath (Join-Path $probe 'msquic.dll') -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    $metadata | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $output 'metadata.json') -Encoding UTF8
    Write-Host 'Keep the test scene visible. Minimize floating windows. Esc or Cerrar prueba cancels.'
    Write-Host 'Requires NVIDIA NVENC/NVDEC. Local software drawing latency; physical scanout and Internet are not measured.'
    & $exe --frame-age $output $Fps $Seconds $Guests *> (Join-Path $output 'run.log')
    if ($LASTEXITCODE -ne 0) { throw "Measurement failed or was cancelled. See $output\run.log and failure.json" }
    $report = Get-Content -LiteralPath (Join-Path $output 'frame-age.json') -Raw | ConvertFrom-Json
    if (@($report.Viewers | Where-Object { -not $_.ReliableCoverage }).Count -gt 0) { throw 'Invalid marker coverage.' }
    Write-Host ("Verified diagnostic SHA-256: " + $metadata.DiagnosticSha256)
    Write-Host ("Results: " + (Join-Path $output 'frame-age.json'))
} finally { Pop-Location }
