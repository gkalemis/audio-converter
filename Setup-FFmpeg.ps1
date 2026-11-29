param(
    [string]$Archive
)

$ErrorActionPreference = 'Stop'
$temporary = Join-Path ([System.IO.Path]::GetTempPath()) ('audio-converter-' + [guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $temporary | Out-Null
    if (-not $Archive) {
        $Archive = Join-Path $temporary 'ffmpeg.zip'
        $uri = 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip'
        & curl.exe --fail --location --retry 2 $uri --output $Archive
        if ($LASTEXITCODE -ne 0) { throw "Could not download FFmpeg. Download the essentials ZIP from https://www.gyan.dev/ffmpeg/builds/ and use -Archive." }
    }
    $Archive = (Resolve-Path -LiteralPath $Archive).Path
    $expanded = Join-Path $temporary 'expanded'
    Expand-Archive -LiteralPath $Archive -DestinationPath $expanded
    $ffmpeg = Get-ChildItem -LiteralPath $expanded -Recurse -File -Filter 'ffmpeg.exe' | Select-Object -First 1
    if (-not $ffmpeg) { throw 'The ZIP does not contain ffmpeg.exe.' }
    $ffprobe = Join-Path $ffmpeg.DirectoryName 'ffprobe.exe'
    if (-not (Test-Path -LiteralPath $ffprobe -PathType Leaf)) { throw 'The ZIP does not contain ffprobe.exe.' }
    $tools = Join-Path $PSScriptRoot 'tools'
    New-Item -ItemType Directory -Force -Path $tools | Out-Null
    Copy-Item -LiteralPath $ffmpeg.FullName, $ffprobe -Destination $tools -Force
    Write-Host "FFmpeg and FFprobe are ready in $tools"
}
finally {
    $tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath()).TrimEnd([System.IO.Path]::DirectorySeparatorChar)
    $resolved = [System.IO.Path]::GetFullPath($temporary)
    if ([System.IO.Path]::GetDirectoryName($resolved) -eq $tempRoot -and
        [System.IO.Path]::GetFileName($resolved) -match '^audio-converter-[a-f0-9]{32}$' -and
        (Test-Path -LiteralPath $resolved)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction SilentlyContinue
    }
}

