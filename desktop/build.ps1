[CmdletBinding()]
param(
    [switch]$UseSharedRuntime,
    [string]$OutputDirectory = (Split-Path -Parent $PSScriptRoot),
    [string]$BuildDirectory = (Join-Path $PSScriptRoot 'obj\desktop-build')
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'Launcher.csproj'
$source = Join-Path $PSScriptRoot 'NuGet.Config'
# Keep local archives and unrelated notices out of both the executable and its source snapshot.
$componentInputs = @(
    'Components/unlockfps_nc_signed.exe','Components/PetitPlanetFPSUnlocker.exe'
    'Components/hk4e.LICENSE.txt','Components/hyg.LICENSE.txt'
    'Components/Inter.LICENSE.txt','Components/MiSans.LICENSE.txt'
    'Components/QRCoder.LICENSE.txt','Components/WebView2.LICENSE.txt'
)
[xml]$projectFile = Get-Content -LiteralPath $project -Raw -Encoding UTF8
$embeddedInputs = @($projectFile.SelectNodes('//EmbeddedResource') | ForEach-Object {
    $_.Include -split ';' | Where-Object { $_ -match '^Components[/\\]' }
})
if (Compare-Object -ReferenceObject $componentInputs -DifferenceObject $embeddedInputs -CaseSensitive) {
    throw 'Embedded components and source snapshot inputs do not agree.'
}
$work = [System.IO.Path]::GetFullPath($BuildDirectory)
$release = Join-Path $work 'publish'
$intermediate = Join-Path $work 'obj'
$bin = Join-Path $work 'bin'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'

$cn = [DateTimeOffset]::UtcNow.ToOffset([TimeSpan]::FromHours(8))
[xml]$versionFile = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'version.props') -Raw -Encoding UTF8
$number = [string]$versionFile.Project.PropertyGroup.LacrNumber
$channel = [string]$versionFile.Project.PropertyGroup.LacrChannel
$numbers = $number.Split('.')
if ($channel -notin 'Dev','Beta' -or $number -notmatch '^[0-9]+\.[0-9]+\.[0-9]{1,3}\.[0-9]{1,3}$' -or
    ($channel -eq 'Dev' -and [int]$numbers[3] -in (50..99)) -or
    ($channel -eq 'Beta' -and [int]$numbers[3] -notin (50..99)) -or [int]$numbers[3] -gt 499) { throw 'Invalid local build version.' }
[xml]$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Launcher.manifest') -Raw -Encoding UTF8
if ($manifest.assembly.assemblyIdentity.version -ne $number) { throw 'Manifest and version.props do not agree.' }
$date = $cn.ToString('yyyyMMdd')
$sourceRoot = Split-Path -Parent $PSScriptRoot
$snapshotDirectory = Join-Path $work 'source-snapshots'
$null = New-Item -ItemType Directory -Force -Path $snapshotDirectory
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Get-LauncherSourceFiles {
    $files = @(
        Get-Item -LiteralPath (Join-Path $sourceRoot 'LICENSE')
        Get-ChildItem -File -LiteralPath $sourceRoot | Where-Object { $_.Extension -in '.js','.css' -or $_.Name -eq '打开启动器.html' }
        Get-ChildItem -File -LiteralPath (Join-Path $sourceRoot 'assets') | Where-Object { $_.Extension -in '.svg','.png','.jpg','.webp','.webm','.ttf','.otf','.json' }
        foreach ($relativePath in $componentInputs) { Get-Item -LiteralPath (Join-Path $PSScriptRoot $relativePath) }
        Get-ChildItem -File -LiteralPath $PSScriptRoot | Where-Object { $_.Name -eq 'ArtworkCore.zip' -or $_.Extension -in '.cs','.js','.png','.ico','.json','.csproj','.manifest','.props','.Config','.ps1','.txt' }
    )
    [string[]]$names = $files | ForEach-Object { $_.FullName.Substring($sourceRoot.Length + 1).Replace('\','/') }
    [Array]::Sort($names,[StringComparer]::Ordinal)
    return $names
}
function New-LauncherSnapshot([string]$Destination) {
    $destPath = [IO.Path]::GetFullPath($Destination)
    $output = [System.IO.File]::Open($destPath,[IO.FileMode]::Create,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {
        $archive = [IO.Compression.ZipArchive]::new($output,[IO.Compression.ZipArchiveMode]::Create,$false,[Text.Encoding]::UTF8)
        try {
            foreach ($relative in Get-LauncherSourceFiles) {
                $entry = $archive.CreateEntry($relative,[IO.Compression.CompressionLevel]::NoCompression)
                $entry.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
                $sourceStream = [IO.File]::OpenRead((Join-Path $sourceRoot $relative))
                try {
                    $targetStream = $entry.Open()
                    try { $sourceStream.CopyTo($targetStream) } finally { $targetStream.Dispose() }
                } finally { $sourceStream.Dispose() }
            }
        } finally { $archive.Dispose() }
    } finally { $output.Dispose() }
    return (Get-FileHash -Algorithm SHA256 -LiteralPath $destPath).Hash.ToLowerInvariant()
}
$snapshotTemp = Join-Path $snapshotDirectory 'current.zip'
$hash = New-LauncherSnapshot $snapshotTemp
$suffix = if ($channel -ceq 'Beta') { $hash.Substring(0,7).ToUpperInvariant() } else { $date }
$version = "$channel.$($number)_$suffix"

# Forward slashes avoid a trailing Windows backslash before a quoted argument.
$buildSettings = @("-p:BaseIntermediateOutputPath=$intermediate/", "-p:BaseOutputPath=$bin/", "-p:UseSharedCompilation=false")
$buildSettings += "-p:SelfContained=$((!$UseSharedRuntime).ToString().ToLowerInvariant())"
$buildSettings += @("-p:LacrDate=$date","-p:SourceSha256=$hash","-p:BuildTimeCN=$($cn.ToString('yyyy-MM-dd HH:mm:ss'))")
dotnet restore $project @buildSettings --configfile $source --locked-mode --verbosity minimal
if ($LASTEXITCODE -ne 0) { throw 'Failed to restore the locked packages.' }
dotnet publish $project @buildSettings --configuration Release --output $release --no-restore --nologo --verbosity minimal
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

if ((New-LauncherSnapshot $snapshotTemp) -ne $hash) { throw 'Build inputs changed during publish.' }
$snapshot = Join-Path $snapshotDirectory "$hash.zip"
[IO.File]::Copy($snapshotTemp,$snapshot,$true)
$name = 'HOYO LACR+.exe'
$built = (Get-Item -LiteralPath (Join-Path $release $name)).VersionInfo
if ($built.ProductVersion -ne $version -or $built.FileVersion -ne $number) { throw "Unexpected EXE version $($built.ProductVersion) / $($built.FileVersion)" }
Write-Output "$version  $($cn.ToString('yyyy-MM-dd HH:mm:ss'))"
$null = New-Item -ItemType Directory -Force -Path $OutputDirectory
$target = Join-Path $OutputDirectory $name
Copy-Item -LiteralPath (Join-Path $release $name) -Destination $target -Force
Get-Item -LiteralPath $target | Select-Object FullName, Length
Get-FileHash -LiteralPath $target -Algorithm SHA256 | Select-Object -ExpandProperty Hash
