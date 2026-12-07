#Requires -RunAsAdministrator
[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^COM[0-9]+$')][string]$Port,
      [Parameter(Mandatory)][System.Net.IPAddress]$ComputerIP,
      [Parameter(Mandatory)][string]$Ssid,
      [Security.SecureString]$WifiPassword)
$ErrorActionPreference = 'Stop'
if ($ComputerIP.AddressFamily -ne 'InterNetwork') {throw 'Use the IPv4 address of the Windows computer on the Wi-Fi LAN.'}
$exe = Join-Path $PSScriptRoot 'CodexPassport.exe'
$pair = (& $exe pair-info | Out-String | ConvertFrom-Json)
if ($LASTEXITCODE -ne 0 -or !$pair.cert) {throw 'Install the service before pairing.'}
$password = if ($null -ne $WifiPassword) {$WifiPassword} else {Read-Host '2.4 GHz Wi-Fi password (Enter for open network)' -AsSecureString}
$ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($password)
$serial = New-Object System.IO.Ports.SerialPort($Port,115200,'None',8,'One')
try {
    $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)
    $data = [ordered]@{ssid=$Ssid;password=$plain;host=$ComputerIP.ToString();cert=$pair.cert;key=$pair.key}
    $serial.Encoding = New-Object System.Text.UTF8Encoding($false)
    $serial.DtrEnable = $false
    $serial.RtsEnable = $false
    $serial.ReadTimeout = 1000
    $serial.WriteTimeout = 5000
    $serial.Open()
    $serial.WriteLine('')
    $serial.WriteLine('DOT1 '+($data | ConvertTo-Json -Compress))
    $deadline = [DateTime]::UtcNow.AddSeconds(12)
    while ([DateTime]::UtcNow -lt $deadline) {
        try {$reply=$serial.ReadLine()} catch [TimeoutException] {continue}
        if ($reply.Trim() -eq 'DOT-PAIRED') {Write-Host 'Paired. The device is restarting.';return}
        if ($reply.Trim() -eq 'DOT-INVALID') {throw 'The device rejected the supplied settings.'}
    }
    throw 'No confirmation. Check the port, installed firmware and USB data cable.'
} finally {
    $serial.Dispose()
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)
    $plain=$null; $data=$null; $pair=$null
}
