#Requires -RunAsAdministrator
[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^COM[0-9]+$')][string]$Port,
      [Parameter(Mandatory)][Net.IPAddress]$ComputerIP,
      [Parameter(Mandatory)][string]$UserSid)
$ErrorActionPreference='Stop'
if ($ComputerIP.AddressFamily -ne 'InterNetwork' -or !(Get-NetIPAddress -IPAddress $ComputerIP.ToString() -ErrorAction SilentlyContinue)) {
    throw 'Choose the LAN IPv4 address assigned to this computer.'
}
if (!([IO.Ports.SerialPort]::GetPortNames() -contains $Port)) {throw 'The selected USB port is unavailable.'}
$null=New-Object Security.Principal.SecurityIdentifier($UserSid)
$ssid=Read-Host '2.4 GHz Wi-Fi network name (SSID)'
if ([Text.Encoding]::UTF8.GetByteCount($ssid) -notin (1..32)) {throw 'SSID must contain 1-32 UTF-8 bytes.'}
$password=Read-Host 'Wi-Fi password (hidden; Enter for open network)' -AsSecureString
$key=$null
try {
    $key=Read-Host 'Doubao Speech API Key (hidden)' -AsSecureString
    if (!$key.Length) {throw 'A Doubao Speech API Key is required.'}
    & (Join-Path $PSScriptRoot 'Install.ps1') -UserSid $UserSid
    & (Join-Path $PSScriptRoot 'Set-SpeechProvider.ps1') -ApiKey $key
    & (Join-Path $PSScriptRoot 'Pair.ps1') -Port $Port -ComputerIP $ComputerIP -Ssid $ssid -WifiPassword $password
    Write-Host 'USB pairing acknowledged. Continue in the original Codex user session to register hooks and verify online status.'
} finally {
    $password.Dispose()
    if ($null -ne $key) {$key.Dispose()}
}
