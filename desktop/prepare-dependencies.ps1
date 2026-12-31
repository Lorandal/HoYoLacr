#requires -Version 5.1
<#
.SYNOPSIS
Verify the three pinned desktop components. Use -Download to fetch missing files.
.DESCRIPTION
No arguments is equivalent to -VerifyOnly. No component is unpacked or run.
For manual placement, licenses and source links see ../THIRD-PARTY.md.
#>
[CmdletBinding(DefaultParameterSetName = 'Local')]
param(
    [Parameter(ParameterSetName = 'Local')][switch]$VerifyOnly,
    [Parameter(ParameterSetName = 'Network', Mandatory = $true)][switch]$Download
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$components = Join-Path $PSScriptRoot 'Components'
$artifacts = @(
    @{
        Name = 'unlockfps_nc_signed.exe'
        Release = '34736384/genshin-fps-unlock/releases/download/v3.6.1'
        Size = 3514760
        SHA256 = '9112fbe64c1cba4a1537c4467ad153d9d37b2d50fad5a70de6a10cb8f09bbf8d'
    }
    @{
        Name = 'PetitPlanetFPSUnlocker.exe'
        Release = 'AizawaHikaru233/PetitPlanet_fps_unlock/releases/download/v1.2.1'
        Size = 1041793
        SHA256 = '1643f825fb5983501d36cea752b5574710bf5c1e7e41150d71fcdb4fff78271c'
    }
    @{
        Name = 'TouchUILaunch-v0.7.1-win-x64-standard.zip'
        Release = 'Jerry12228/TouchUILaunch/releases/download/0.7.1'
        Size = 793587
        SHA256 = '32aedf6368322dc38aea13063669e0bd31e15151f717caac4e2289cef7162bc3'
    }
)

function Assert-LacrRegularPath {
    param([string]$Path, [bool]$Directory)
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer -ne $Directory -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected file type or link at Components/$($item.Name)."
    }
}

function Assert-LacrComponent {
    param([string]$Path, [hashtable]$Artifact)
    Assert-LacrRegularPath $Path $false
    if ((Get-Item -LiteralPath $Path -Force).Length -ne $Artifact.Size -or
        (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Artifact.SHA256) {
        throw "Unexpected size or SHA-256 for $($Artifact.Name). No replacement attempted. Check THIRD-PARTY.md."
    }
}

function Get-LacrReleaseBytes {
    param([uri]$Uri, [hashtable]$Artifact)
    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $handler.UseDefaultCredentials = $false
    $handler.UseCookies = $false
    $client = [System.Net.Http.HttpClient]::new($handler)
    try {
        $client.Timeout = [TimeSpan]::FromSeconds(60)
        $client.MaxResponseContentBufferSize = $Artifact.Size
        $client.DefaultRequestHeaders.UserAgent.ParseAdd('HOYO-LACR-Source/1.0')
        # Permit only the GitHub release endpoint and its single HTTPS asset redirect.
        for ($hop = 0; $hop -le 1; $hop++) {
            try {
                $response = $client.GetAsync($Uri).GetAwaiter().GetResult()
            } catch {
                throw "Could not retrieve $($Artifact.Name). Check the network or use the offline instructions in THIRD-PARTY.md."
            }
            try {
                if ($hop -eq 0 -and [int]$response.StatusCode -in 301,302,303,307,308) {
                    $next = $response.Headers.Location
                    if (!$next -or !$next.IsAbsoluteUri -or $next.Scheme -ne 'https' -or
                        $next.Port -ne 443 -or $next.UserInfo -or $next.Fragment -or
                        $next.Host -notin 'release-assets.githubusercontent.com','objects.githubusercontent.com') {
                        throw "Refused an unexpected release redirect for $($Artifact.Name)."
                    }
                    $Uri = $next
                    continue
                }
                if ([int]$response.StatusCode -ne 200) {
                    throw "HTTP $([int]$response.StatusCode) for $($Artifact.Name). See THIRD-PARTY.md for offline setup."
                }
                $bytes = $response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
                $sha = [Security.Cryptography.SHA256]::Create()
                try { $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '') }
                finally { $sha.Dispose() }
                if ($bytes.Length -ne $Artifact.Size -or $hash -ne $Artifact.SHA256) {
                    throw "Rejected $($Artifact.Name). The release bytes do not match the pinned size and SHA-256."
                }
                return ,$bytes
            } finally { $response.Dispose() }
        }
    } finally { $client.Dispose() }
}

function Save-LacrComponent {
    param([hashtable]$Artifact)
    $url = "https://github.com/$($Artifact.Release)/$($Artifact.Name)"
    $bytes = Get-LacrReleaseBytes $url $Artifact
    Assert-LacrRegularPath $components $true
    $destination = Join-Path $components $Artifact.Name
    $temporary = Join-Path $components ([IO.Path]::GetRandomFileName() + '.partial')
    $stream = [IO.File]::Open($temporary, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        try { $stream.Write($bytes, 0, $bytes.Length) }
        finally { $stream.Dispose() }
        if ([Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT) {
            # Preserve the Internet zone and the public origin, never the signed CDN query.
            Set-Content -LiteralPath $temporary -Stream Zone.Identifier -Encoding Ascii -Value @(
                '[ZoneTransfer]', 'ZoneId=3', "HostUrl=$url"
            )
        }
        Assert-LacrComponent $temporary $Artifact
        # Same directory, no overwrite even if another process supplied the file meanwhile.
        [IO.File]::Move($temporary, $destination)
    } finally {
        if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
    }
    Assert-LacrComponent $destination $Artifact
}

if (!(Test-Path -LiteralPath $components -PathType Container)) {
    throw 'Restore desktop/Components and the license texts from the source checkout first.'
}
Assert-LacrRegularPath $components $true
$missing = @()
foreach ($artifact in $artifacts) {
    $path = Join-Path $components $artifact.Name
    if (Test-Path -LiteralPath $path) {
        Assert-LacrComponent $path $artifact
        Write-Output "Verified $($artifact.Name)"
    } else {
        $missing += $artifact
    }
}
if ($missing.Count -eq 0) { return }
if (!$Download) {
    $names = ($missing | ForEach-Object { $_.Name }) -join ', '
    throw "Missing in desktop/Components: $names. Use -Download or follow THIRD-PARTY.md."
}
Add-Type -AssemblyName System.Net.Http
foreach ($artifact in $missing) {
    Save-LacrComponent $artifact
    Write-Output "Verified and saved $($artifact.Name)"
}
