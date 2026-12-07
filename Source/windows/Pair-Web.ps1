#Requires -RunAsAdministrator
[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^COM[0-9]+$')][string]$Port,
      [System.Net.IPAddress]$ComputerIP,
      [ValidatePattern('^[A-Fa-f0-9]{40}$')][string]$CertificateThumbprint)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'CodexPassport.exe'
if (!$ComputerIP) {
    $route = Get-NetIPConfiguration | Where-Object {$_.IPv4DefaultGateway -and $_.NetAdapter.Status -eq 'Up'} | Select-Object -First 1
    if (!$route) {throw 'Specify the Windows LAN IPv4 address with -ComputerIP.'}
    $ComputerIP = $route.IPv4Address[0].IPAddress
}
$ip = $ComputerIP.ToString()
if ($ComputerIP.AddressFamily -ne 'InterNetwork' -or !(Get-NetIPAddress -IPAddress $ip -ErrorAction SilentlyContinue)) {throw 'Specify an IPv4 address assigned to this computer.'}
$endpoint = $ip + ':48322'
$bound = $false
$rule = $null
$temporaryCert = $null
try {
    if ($CertificateThumbprint) {
        $cert = Get-Item -LiteralPath ('Cert:\LocalMachine\My\'+$CertificateThumbprint)
    } else {
        $temporaryCert = New-SelfSignedCertificate -Type Custom -Subject ('CN='+$ip) -CertStoreLocation Cert:\LocalMachine\My -KeyAlgorithm RSA -KeyLength 2048 -KeyExportPolicy NonExportable -KeyUsage DigitalSignature,KeyEncipherment -TextExtension @(('2.5.29.17={text}IPAddress='+$ip),'2.5.29.37={text}1.3.6.1.5.5.7.3.1') -NotAfter (Get-Date).AddDays(1)
        $cert = $temporaryCert
    }
    & netsh http add sslcert ('ipport='+$endpoint) ('certhash='+$cert.Thumbprint) 'appid={2b237166-807a-415e-94da-017dd724c955}' 'certstorename=MY' | Out-Null
    if ($LASTEXITCODE -ne 0) {throw 'Could not bind HTTPS. Check whether port 48322 already has an HTTP.sys certificate binding.'}
    $bound = $true
    $rule = New-NetFirewallRule -Name ('CodexPassportWeb-'+[guid]::NewGuid()) -DisplayName 'Passport temporary USB setup' -Direction Inbound -Protocol TCP -LocalAddress $ip -LocalPort 48322 -RemoteAddress LocalSubnet -Profile Private -Action Allow
    $sha = [Security.Cryptography.SHA256]::Create()
    try {Write-Host ('HTTPS certificate SHA-256: '+[BitConverter]::ToString($sha.ComputeHash($cert.RawData)))} finally {$sha.Dispose()}
    Write-Host 'Use the URL and code on the device. For a temporary self-signed certificate, verify the fingerprint on this PC before entering credentials.'
    & $exe pair-web $Port $ip
    if ($LASTEXITCODE -ne 0) {throw 'Setup ended without a USB confirmation.'}
} finally {
    if ($rule) {Remove-NetFirewallRule -Name $rule.Name}
    if ($bound) {& netsh http delete sslcert ('ipport='+$endpoint) | Out-Null}
    if ($temporaryCert) {Remove-Item -LiteralPath ('Cert:\LocalMachine\My\'+$temporaryCert.Thumbprint) -DeleteKey}
}
