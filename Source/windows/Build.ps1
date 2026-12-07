[CmdletBinding()]
param([string]$Output = (Join-Path $PSScriptRoot '..\build\windows'))
$ErrorActionPreference = 'Stop'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
New-Item -ItemType Directory -Force $Output | Out-Null
$sources = (Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs').FullName
& "$fx\csc.exe" /nologo /optimize+ /codepage:65001 /target:exe "/out:$Output\CodexPassport.exe" /r:System.Security.dll /r:System.Web.dll /r:System.Web.Extensions.dll /r:System.ServiceProcess.dll "/r:$fx\WPF\System.Speech.dll" $sources
if ($LASTEXITCODE -ne 0) {throw 'Windows build failed'}
foreach ($name in 'Install.ps1','Setup-NewPC.ps1','Pair.ps1','Pair-Web.ps1','Set-SpeechProvider.ps1','Connect-Codex.ps1','Uninstall.ps1') {
    if(Test-Path (Join-Path $PSScriptRoot $name)) {Copy-Item (Join-Path $PSScriptRoot $name) $Output -Force}
}
Copy-Item (Join-Path $PSScriptRoot '..\README.md') $Output -Force
