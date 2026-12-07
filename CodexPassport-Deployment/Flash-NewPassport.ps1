[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][ValidatePattern('^COM[0-9]+$')][string]$Port,
    [string]$Python
)
$ErrorActionPreference = 'Stop'
$firmware = Join-Path $PSScriptRoot 'firmware'
$image = Join-Path $firmware 'FoloToy-AI-Passport-full.bin'
$manifest = Get-Content -Raw -LiteralPath (Join-Path $firmware 'manifest.json') | ConvertFrom-Json
$stream = [IO.File]::OpenRead($image)
try {$digest = (Get-FileHash -Algorithm SHA256 -InputStream $stream).Hash} finally {$stream.Dispose()}
if ($manifest.target -ne 'esp32c3' -or $manifest.flash_size_bytes -ne 8388608 -or
    $manifest.image_offsets.'bootloader/bootloader.bin' -ne 0 -or
    $digest -ne $manifest.full_bin_sha256) {
    throw 'Unexpected firmware target, flash layout, or SHA-256.'
}
Write-Host "Verified ESP32-C3 8 MB image, SHA-256 $($manifest.full_bin_sha256)"
if (!$PSCmdlet.ShouldProcess($Port, 'Flash a NEW AI Passport from 0x0; existing pairing and Wi-Fi settings may be lost')) {return}
if (!$Python) {$Python = Join-Path $PSScriptRoot '.flash-tools\Scripts\python.exe'}
if (!(Test-Path -LiteralPath $Python -PathType Leaf)) {throw 'Set up the flashing tools as described in README.md, or supply -Python pointing to their python.exe.'}
& $Python -m esptool version
if ($LASTEXITCODE -ne 0) {throw 'The selected Python needs esptool. See README.md.'}
& $Python -m esptool --chip esp32c3 --port $Port --baud 460800 --after hard_reset write_flash 0x0 $image
if ($LASTEXITCODE -ne 0) {throw 'Flashing did not finish. Check the port and USB cable before retrying.'}
Write-Host 'Flash verified. Keep the USB cable connected and run Pair-Web.ps1.'
