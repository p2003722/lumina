$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$macIconDir = Join-Path (Split-Path -Parent $scriptDir) "mac\displaytool\Assets.xcassets\AppIcon.appiconset"
$winAssetsDir = Join-Path $scriptDir "Lumina\Assets"

New-Item -ItemType Directory -Force -Path $winAssetsDir | Out-Null

$sizes = @(
    @{ File = "mac_16.png";  Dim = 16  },
    @{ File = "mac_32.png";  Dim = 32  },
    @{ File = "mac_128.png"; Dim = 128 },
    @{ File = "mac_256.png"; Dim = 256 }
)

$pngBytesList = @()
foreach ($entry in $sizes) {
    $src = Join-Path $macIconDir $entry.File
    if (-not (Test-Path $src)) {
        throw "Missing source icon: $src"
    }
    $bytes = [System.IO.File]::ReadAllBytes($src)
    $pngBytesList += ,@($entry.Dim, $bytes)
}

$icoPath = Join-Path $winAssetsDir "app.ico"
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
try {
    # ICONDIR header (6 bytes)
    $bw.Write([uint16]0)                     # Reserved
    $bw.Write([uint16]1)                     # Type = 1 (Icon)
    $bw.Write([uint16]$pngBytesList.Count)   # Image count

    $offset = 6 + (16 * $pngBytesList.Count)
    foreach ($item in $pngBytesList) {
        $dim = [int]$item[0]
        $data = [byte[]]$item[1]
        $dimByte = if ($dim -ge 256) { [byte]0 } else { [byte]$dim }

        $bw.Write($dimByte)                  # Width
        $bw.Write($dimByte)                  # Height
        $bw.Write([byte]0)                   # ColorCount
        $bw.Write([byte]0)                   # Reserved
        $bw.Write([uint16]1)                 # Planes
        $bw.Write([uint16]32)                # BitCount
        $bw.Write([uint32]$data.Length)      # BytesInRes
        $bw.Write([uint32]$offset)           # ImageOffset

        $offset += $data.Length
    }

    foreach ($item in $pngBytesList) {
        $data = [byte[]]$item[1]
        $bw.Write($data)
    }
} finally {
    $bw.Dispose()
    $fs.Dispose()
}

Copy-Item -Path (Join-Path $macIconDir "mac_256.png") -Destination (Join-Path $winAssetsDir "logo.png") -Force
Write-Host "Generated $icoPath and $(Join-Path $winAssetsDir 'logo.png')"
