param(
    [Parameter(Mandatory=$true)][string]$PreviousSourcesDirectory,
    [Parameter(Mandatory=$true)][string]$ClipsDirectory,
    [string]$DependenciesDirectory = '',
    [string]$DotnetPath = 'dotnet',
    [string]$WorkDirectory = (Join-Path $PSScriptRoot ('../../build/comparacion-decoder-' + [guid]::NewGuid().ToString('N').Substring(0,8)))
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
. (Join-Path $root 'remote-play/PortableBuildPaths.ps1')
$work = [IO.Path]::GetFullPath($WorkDirectory)
$previous = (Get-Item -LiteralPath $PreviousSourcesDirectory).FullName
if (-not (Test-Path -LiteralPath (Join-Path $previous 'VideoFeed.cs') -PathType Leaf)) { throw 'Indica la carpeta remote-play de las fuentes anteriores.' }
$clips = (Get-Item -LiteralPath $ClipsDirectory).FullName
foreach ($clipName in @('1920x1080-120.flv','2560x1440-120.flv')) {
    if (-not (Test-Path -LiteralPath (Join-Path $clips $clipName) -PathType Leaf)) { throw ("Falta el clip de prueba: $clipName") }
}
if (-not $DependenciesDirectory) { $DependenciesDirectory = Resolve-PortableDependenciesDirectory -DistRoot (Join-Path $root 'dist') }
[IO.Directory]::CreateDirectory($work) | Out-Null
$project = Join-Path $PSScriptRoot 'QuicRecovery.csproj'
$results = @()
foreach ($variant in @('actual','anterior')) {
    $sources = if ($variant -eq 'actual') { Join-Path $root 'remote-play' } else { $previous }
    $output = Join-Path $work $variant
    & $DotnetPath build $project -c Release --nologo -v quiet "-p:ProductionSourcesRoot=$sources" "-p:OutputPath=$output" "-p:DependenciesDirectory=$DependenciesDirectory"
    if ($LASTEXITCODE -ne 0) { throw "No se pudo compilar la prueba $variant." }
    $probe = Join-Path $output 'QuicRecovery.exe'
    foreach ($decoder in @('Nvidia','D3d11')) {
        foreach ($size in @(@(1920,1080),@(2560,1440))) {
            $clip = Join-Path $clips ($size[0].ToString() + 'x' + $size[1] + '-120.flv')
            $lines = @(& $probe --decode $clip $size[0] $size[1] 120 $decoder)
            if ($LASTEXITCODE -ne 0) { throw ($lines -join [Environment]::NewLine) }
            $result = $lines | Where-Object { $_.StartsWith('{') } | Select-Object -Last 1 | ConvertFrom-Json
            $result | Add-Member -NotePropertyName Variant -NotePropertyValue $variant
            $results += $result
            $result | ConvertTo-Json -Compress | Write-Output
        }
    }
}
$results | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $work 'comparacion-decodificacion.json') -Encoding utf8
