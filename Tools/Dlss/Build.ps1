# Optional Windows x64 DLSS dependency. See the linked NVIDIA SDK license before use.
[CmdletBinding()]
param([string]$SdkDirectory = (Join-Path $PSScriptRoot '../../Runtime/obj/NGX/sdk'))
$ErrorActionPreference = 'Stop'
$revision = '9981c6350dc58c0ce21f024fd65e31e851c31689'
$files = @{
    'lib/Windows_x86_64/rel/nvngx_dlss.dll' = 'D00B5B0AB29C3CA101B70C3A5ECB3A01B7EF33766A3383A28A18623083E6123E'
    'include/nvsdk_ngx_defs_vk.h' = '0A24D0861ACE7D6B9362A67B7F08BEA1B33EA123C5CE730B19133DE8A891D031'
    'include/nvsdk_ngx_defs.h' = 'EA23F33497CD274860D1C25A97644FCE807DCB0037C594547203343103FAD03E'
    'include/nvsdk_ngx_helpers_vk.h' = 'C192BFF72138F12F770DB48E12C1D8F712DFC81EA0E8E055EBB27D8DD1B31623'
    'include/nvsdk_ngx_params.h' = '943BC8CC5CDAE03B6303016FBAD3183636F2335AE27A2D18776798C3B4EFABBC'
    'lib/Windows_x86_64/x64/nvsdk_ngx_s.lib' = '7B9A5239C1145AF5F645AB472AA066F9EA79DB36AC819562312AAE69D65F3765'
    'include/nvsdk_ngx_vk.h' = '2D364CE7132881EB669E9498FD570D74CBA563B1FBEBC82C235F8E1AD2DD8B6D'
}
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../Runtime/obj/NGX'))
$build = Join-Path $root 'build'
$dest = Join-Path $root 'bin'
$SdkDirectory = [IO.Path]::GetFullPath($SdkDirectory)
New-Item -ItemType Directory -Force -Path $SdkDirectory, $dest | Out-Null
foreach ($entry in $files.GetEnumerator()) {
    $file = Join-Path $SdkDirectory (Split-Path -Leaf $entry.Key)
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) {
        Invoke-WebRequest -Uri "https://raw.githubusercontent.com/NVIDIA/DLSS/$revision/$($entry.Key)" -OutFile $file
    }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $entry.Value) { throw "Hash mismatch for $file" }
}
$library = Join-Path $SdkDirectory 'nvngx_dlss.dll'
$signature = Get-AuthenticodeSignature -LiteralPath $library
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike 'CN=NVIDIA Corporation,*') {
    throw 'NVIDIA signature check failed.'
}
cmake -S $PSScriptRoot -B $build -A x64 "-DNGX_DIR:PATH=$SdkDirectory"
if ($LASTEXITCODE -ne 0) { throw 'CMake configuration failed.' }
cmake --build $build --config Release
if ($LASTEXITCODE -ne 0) { throw 'NGX build failed.' }
Copy-Item -LiteralPath (Join-Path $build 'Release/Toy3DNGX.dll'), $library -Destination $dest
Write-Output "DLSS ready at $dest. Rebuild Toy3D to copy the two DLLs."
