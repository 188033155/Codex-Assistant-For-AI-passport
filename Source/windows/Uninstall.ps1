#Requires -RunAsAdministrator
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$service=Get-CimInstance Win32_Service -Filter "Name='CodexPassport'"
$target=Join-Path $env:ProgramFiles 'CodexPassport'
if ($service) {
    if ($service.PathName -ne ('"'+(Join-Path $target 'CodexPassport.exe')+'" service')) {throw 'Unexpected service executable.'}
    Stop-Service CodexPassport
    & sc.exe delete CodexPassport
    if ($LASTEXITCODE -ne 0) {throw 'Cannot remove service registration.'}
}
Get-NetFirewallRule -Name CodexPassportLAN -ErrorAction SilentlyContinue | Remove-NetFirewallRule
foreach ($file in 'CodexPassport.exe','Install.ps1','Setup-NewPC.ps1','Connect-Codex.ps1','Pair.ps1','Pair-Web.ps1','Set-SpeechProvider.ps1','Uninstall.ps1') {
    $path=Join-Path $target $file
    if(Test-Path -LiteralPath $path) {Remove-Item -LiteralPath $path}
}
Write-Host 'Service removed. Pairing credentials are retained in ProgramData\CodexPassport.'
