#Requires -RunAsAdministrator
[CmdletBinding()]
param([switch]$Local,[Security.SecureString]$ApiKey)
$ErrorActionPreference='Stop'
$dir=Join-Path $env:ProgramData 'CodexPassport'
if (!(Test-Path -LiteralPath (Join-Path $dir 'pair.json'))) {throw 'Install the Passport service first.'}
$path=Join-Path $dir 'doubao.key'
if ($Local) {
    if (Test-Path -LiteralPath $path) {Remove-Item -LiteralPath $path}
    Write-Host 'Windows offline recognition is active.'
    return
}
Add-Type -AssemblyName System.Security
Write-Host 'Enabling Doubao sends future button recordings to Volcengine for recognition.'
$key=if ($null -ne $ApiKey) {$ApiKey.Copy()} else {Read-Host 'Doubao Speech API Key (hidden)' -AsSecureString}
$buffer=[IntPtr]::Zero
$bytes=$null
$temp=Join-Path $dir ('speech-'+[guid]::NewGuid()+'.tmp')
try {
    $buffer=[Runtime.InteropServices.Marshal]::SecureStringToBSTR($key)
    $plain=[Runtime.InteropServices.Marshal]::PtrToStringBSTR($buffer).Trim()
    if ($plain.Length -lt 1 -or $plain.Length -gt 4096 -or $plain -match '[^!-~]') {throw 'Invalid key format.'}
    $bytes=[Text.Encoding]::UTF8.GetBytes($plain)
    $protected=[Security.Cryptography.ProtectedData]::Protect($bytes,$null,[Security.Cryptography.DataProtectionScope]::LocalMachine)
    [IO.File]::WriteAllBytes($temp,$protected)
    if ([IO.File]::Exists($path)) {
        [IO.File]::Replace($temp,$path,[System.Management.Automation.Language.NullString]::Value)
    } else {
        [IO.File]::Move($temp,$path)
    }
    Write-Host 'Doubao configured. The next recording will use it.'
} finally {
    $plain=$null
    if ($null -ne $bytes) {[Array]::Clear($bytes,0,$bytes.Length)}
    if ($buffer -ne [IntPtr]::Zero) {[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($buffer)}
    $key.Dispose()
    if ([IO.File]::Exists($temp)) {[IO.File]::Delete($temp)}
}
