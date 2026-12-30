# Requires the RenderDoc Vulkan layer and a built Signal Run Player or engine checkout.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [string] $Player = (Join-Path $PSScriptRoot '..\..\bin\Release\net11.0\Toy3D.exe'),
    [string] $Tool = (Join-Path $env:ProgramFiles 'RenderDoc\renderdoccmd.exe')
)

$ErrorActionPreference = 'Stop'
$Player = (Resolve-Path -LiteralPath $Player).Path
$Tool = (Resolve-Path -LiteralPath $Tool).Path
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a new output directory.' }
$folder = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$capture = Join-Path $folder 'Split.rdc'
$events = Join-Path $folder 'Events.xml'
$preview = Join-Path $folder 'Split.png'
$launch = @()
if (!(Test-Path -LiteralPath (Join-Path (Split-Path -Parent $Player) 'Content'))) {
    $launch = @('--project', (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\Examples\Relay')).Path)
}
$log = & $Player @launch --split --renderdoc 12 $capture
$log
if ($LASTEXITCODE -ne 0 -or !($log -match '^\[RenderDoc\] Frame 12 ') -or !($log -match '12 frames .* 2 view')) {
    throw 'Did not capture the requested split-screen frame.'
}
& $Tool replay --loops 1 --width 640 --height 360 $capture
if ($LASTEXITCODE -ne 0) { throw 'Could not replay Vulkan capture.' }
# RenderDoc 1.47 uses a narrow output filename in thumb and may return success on write failure.
Push-Location -LiteralPath $folder
try {
    & $Tool thumb --max-size 800 --out 'Split.png' $capture
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $preview -PathType Leaf) -or
        (Get-Item -LiteralPath $preview).Length -lt 128) { throw 'Could not extract preview.' }
}
finally { Pop-Location }
& $Tool convert --filename $capture --output $events --convert-format xml
if ($LASTEXITCODE -ne 0) { throw 'Could not export events.' }

# Only read the event attributes and labels from the local CLI output.
$draws = $dispatches = $ends = 0
$names = [Collections.Generic.List[string]]::new()
foreach ($line in [IO.File]::ReadLines($events)) {
    if ($line -match '<chunk .*name="vkCmdDraw') { $draws++ }
    elseif ($line -match '<chunk .*name="vkCmdDispatch') { $dispatches++ }
    elseif ($line -match '<chunk .*name="vkCmdEndDebugUtilsLabelEXT"') { $ends++ }
    elseif ($line -match '<string name="pLabelName"[^>]*>([^<]+)</string>') { $names.Add($Matches[1]) }
}
if ($names.Count -ne $ends -or $draws -lt 3 -or $dispatches -lt 2 -or
    ($names -join '|') -notmatch 'View 1\|.*View 2\|.*Split screen\|UI\|Output$') {
    throw 'Missing labels, draws or compute dispatches.'
}
"PASS  $($names.Count) markers, $draws draws, $dispatches dispatches  $capture"
