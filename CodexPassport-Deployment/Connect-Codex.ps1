[CmdletBinding()]
param([switch]$Remove,[string]$CodexHome=$(if($env:CODEX_HOME){$env:CODEX_HOME}else{Join-Path $env:USERPROFILE '.codex'}),[string]$Executable=(Join-Path $env:ProgramFiles 'CodexPassport\CodexPassport.exe'))
$ErrorActionPreference = 'Stop'
if (!(Test-Path $Executable) -and !$Remove) {throw 'Install the service first.'}
$hookFile = Join-Path $CodexHome 'hooks.json'
New-Item -ItemType Directory -Force $CodexHome | Out-Null
if (Test-Path $hookFile) {$config=Get-Content -LiteralPath $hookFile -Raw -Encoding UTF8 | ConvertFrom-Json}
else {$config=[pscustomobject]@{hooks=[pscustomobject]@{}}}
if (!$config.PSObject.Properties['hooks']) {$config | Add-Member hooks ([pscustomobject]@{})}
foreach ($name in 'UserPromptSubmit','PermissionRequest','Interrupt','Stop') {
    $entries=@()
    foreach ($entry in @($config.hooks.$name)) {
        if ($null -eq $entry) {continue}
        $keep=@($entry.hooks | Where-Object {$_.statusMessage -ne ('Codex Passport / '+$name)})
        if ($keep.Count) {$entry.hooks=$keep;$entries+=@($entry)}
    }
    if (!$Remove) {
        $fields = @('hook_event_name','session_id','cwd')
        if ($name -eq 'Stop') {$fields += 'stop_hook_active','last_assistant_message'}
        if ($name -eq 'PermissionRequest') {$fields += 'tool_name','tool_input'}
        $eventFields = [ordered]@{}
        foreach ($field in $fields) {$eventFields[$field] = '$'+'{'+$field+'}'}
        $timeout = if ($name -eq 'Interrupt') {3} else {55}
        $handler = [ordered]@{type='mcp_tool';server='codex_passport';tool='passport_hook';input=@{event=$eventFields};timeout=$timeout;statusMessage=('Codex Passport / '+$name)}
        $entries+=@([ordered]@{hooks=@($handler)})
    }
    if($entries.Count) {$config.hooks | Add-Member -Force -NotePropertyName $name -NotePropertyValue $entries}
    else {$config.hooks.PSObject.Properties.Remove($name)}
}
$oldHome=$env:CODEX_HOME
try {
    $env:CODEX_HOME=$CodexHome
    if ($Remove) {& codex mcp remove codex_passport}
    else {
        $found=(& codex mcp list --json | Out-String | ConvertFrom-Json) | Where-Object {$_.name -eq 'codex_passport'}
        if ($LASTEXITCODE -ne 0) {throw 'Could not inspect Codex MCP configuration.'}
        if ($found -and ($found.transport.command -ne $Executable -or ($found.transport.args -join ' ') -ne 'mcp')) {throw 'Another MCP server is already named codex_passport.'}
        if (!$found) {& codex mcp add codex_passport -- $Executable mcp}
    }
    if ($LASTEXITCODE -ne 0) {throw 'Could not update MCP registration.'}
    $tmp=Join-Path $CodexHome ('passport-'+[guid]::NewGuid()+'.tmp')
    [IO.File]::WriteAllText($tmp,($config | ConvertTo-Json -Depth 90),(New-Object Text.UTF8Encoding($false)))
    if(Test-Path $hookFile){[IO.File]::Replace($tmp,$hookFile,$hookFile+'.passport.bak')} else {[IO.File]::Move($tmp,$hookFile)}
} finally {$env:CODEX_HOME=$oldHome}
if(!$Remove) {Write-Host 'Open a new Codex session, review and trust the four Codex Passport hooks in /hooks.'}

