#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Arnis,
    [Parameter(Mandatory)][string] $Output,
    [string] $Osm
)

$ErrorActionPreference = 'Stop'
$binary = (Get-Item -LiteralPath $Arnis).FullName
if ((Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash -ne 'b176a640009a45f3966ae91b0c20bc815bd740071a687ecb0956502d30e8e4ea') {
    throw 'Expected the official arnis-windows.exe from Arnis 3.6.0.'
}
if (Test-Path -LiteralPath $Output) { throw 'Choose a new output directory.' }
$root = (New-Item -Path $Output -ItemType Directory).FullName

# The snapshot includes the whole lake polygon even though the export covers only its northeast shore.
if ($Osm) {
    $map = (Get-Item -LiteralPath $Osm).FullName
} else {
    $map = Join-Path $root 'WestLake.osm'
    $inputMap = [IO.File]::OpenRead((Join-Path $PSScriptRoot 'WestLake.osm.gz'))
    try {
        $gzip = [IO.Compression.GZipStream]::new($inputMap, [IO.Compression.CompressionMode]::Decompress)
        try {
            $file = [IO.File]::Open($map, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
            try {
                $buffer = [byte[]]::new(65536)
                while (($count = $gzip.Read($buffer, 0, $buffer.Length)) -gt 0) {
                    if ($file.Length + $count -gt 8000000) { throw 'Map exceeds expected size.' }
                    $file.Write($buffer, 0, $count)
                }
            } finally { $file.Dispose() }
        } finally { $gzip.Dispose() }
    } finally { $inputMap.Dispose() }
}

$base = (New-Item -Path (Join-Path $root 'Arnis') -ItemType Directory).FullName
$options = @(
    '--output-dir="' + $base + '"'
    '--file="' + $map + '"'
    '--bbox=30.25730,120.14270,30.26345,120.15010 --spawn-lat=30.26065 --spawn-lng=120.146815'
    '--scale=1 --mode=geo-terrain --fillground --no-3d --overture=false --legacy-trees --canopy-height=false'
    '--world-time=2600 --map-item=false --signage=none --christmas=off --world-border --vanilla-height'
    '--no-update-check --no-cache-sweep --threads=6 --ram-budget-mb=4096'
)
$start = @{
    FilePath = $binary
    WorkingDirectory = $root
    ArgumentList = $options -join ' '
    WindowStyle = 'Hidden'
    RedirectStandardOutput = Join-Path $root 'arnis.log'
    RedirectStandardError = Join-Path $root 'arnis.err'
    PassThru = $true
}
$process = Start-Process @start
try {
    if (!$process.WaitForExit(600000)) {
        $process.Kill()
        $process.WaitForExit()
        throw 'Arnis timed out.'
    }
    if ($process.ExitCode -ne 0) { throw "Arnis failed. See $root\arnis.err" }
} finally { $process.Dispose() }

$destination = Join-Path $root 'Output'
dotnet run --project (Join-Path $PSScriptRoot 'Toy3D.WestLake.Bake.csproj') -c Release -- (Join-Path $base 'Arnis World 1') $destination
if ($LASTEXITCODE -ne 0) { throw 'The West Lake world failed verification.' }
$world = Join-Path $destination 'WestLake-Duanqiao'
$archive = Join-Path $destination 'WestLake-Java-1.21.4.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($world, $archive, [IO.Compression.CompressionLevel]::Optimal, $true)
Get-Item -LiteralPath $archive, (Join-Path $destination 'WestLake.vxl')
