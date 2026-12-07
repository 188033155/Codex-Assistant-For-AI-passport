#Requires -RunAsAdministrator
[CmdletBinding()]
param([string]$UserSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
$ErrorActionPreference = 'Stop'
$target = Join-Path $env:ProgramFiles 'CodexPassport'
$data = Join-Path $env:ProgramData 'CodexPassport'
$exe = Join-Path $target 'CodexPassport.exe'
$source = Join-Path $PSScriptRoot 'CodexPassport.exe'
if (!(Test-Path $source)) {throw 'Build or extract the complete Windows package first.'}
$existing = Get-Service CodexPassport -ErrorAction SilentlyContinue
if ($existing) {
    $service = Get-CimInstance Win32_Service -Filter "Name='CodexPassport'"
    if ($service.PathName -ne ('"'+$exe+'" service')) {throw 'A different service already uses this name.'}
}
New-Item -ItemType Directory -Force $target,$data | Out-Null
& icacls.exe $data /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
if ($LASTEXITCODE -ne 0) {throw 'Could not protect pairing credentials.'}
$staged = $null
$previous = $null
if ([IO.Path]::GetFullPath($source) -ne [IO.Path]::GetFullPath($exe)) {
    $staged = Join-Path $target ('passport-'+[guid]::NewGuid()+'.new')
    Copy-Item -LiteralPath $source -Destination $staged
    if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $staged).Hash) {throw 'Staged executable hash mismatch.'}
}
if ($existing) {Stop-Service CodexPassport}
try {
if ($staged) {
    if (Test-Path -LiteralPath $exe) {
        $previous = Join-Path $target ('CodexPassport-'+[guid]::NewGuid()+'.previous')
        [IO.File]::Move($exe,$previous)
    }
    [IO.File]::Move($staged,$exe)
}
foreach ($name in 'Install.ps1','Setup-NewPC.ps1','Pair.ps1','Pair-Web.ps1','Set-SpeechProvider.ps1','Connect-Codex.ps1','Uninstall.ps1') {
    if ((Join-Path $PSScriptRoot $name) -ne (Join-Path $target $name)) {Copy-Item (Join-Path $PSScriptRoot $name) $target -Force}
}
& $exe init $UserSid
if ($LASTEXITCODE -ne 0) {throw 'Could not initialize the service.'}
if (!$existing) {New-Service -Name CodexPassport -DisplayName 'Codex Passport LAN' -BinaryPathName ('"'+$exe+'" service') -StartupType Automatic | Out-Null}
if (!(Get-NetFirewallRule -Name CodexPassportLAN -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -Name CodexPassportLAN -DisplayName 'Codex Passport (private LAN)' -Direction Inbound -Action Allow -Protocol TCP -LocalPort 48321 -Program $exe -Profile Private -RemoteAddress LocalSubnet | Out-Null
}
Start-Service CodexPassport
} catch {
    if ($previous -and (Test-Path -LiteralPath $previous)) {
        if (Test-Path -LiteralPath $exe) { [IO.File]::Move($exe,(Join-Path $target ('passport-'+[guid]::NewGuid()+'.failed'))) }
        [IO.File]::Move($previous,$exe)
    }
    if ($existing -and (Get-Service CodexPassport).Status -eq 'Stopped') {Start-Service CodexPassport}
    throw
} finally {
    if ($staged -and (Test-Path -LiteralPath $staged)) {Remove-Item -LiteralPath $staged}
}
# A running MCP client can retain the previous executable until it exits.
Get-ChildItem -LiteralPath $target -Filter 'CodexPassport-*.previous' -File | ForEach-Object {
    try { [IO.File]::Delete($_.FullName) } catch [IO.IOException] {} catch [UnauthorizedAccessException] {}
}
Get-Service CodexPassport | Select-Object Name,Status
