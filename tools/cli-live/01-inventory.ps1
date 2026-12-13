# Read-only inventory of what a user's PC has for running agent CLIs. Starts no agent. Writes out\inventory.txt.
param([string]$Out = (Join-Path $PSScriptRoot 'out'))
$ErrorActionPreference = 'Continue'
New-Item -ItemType Directory -Force $Out | Out-Null
$lines = New-Object System.Collections.Generic.List[string]
function Add($t) { $lines.Add([string]$t); Write-Host $t }

Add "== Windows"
Add ((Get-CimInstance Win32_OperatingSystem).Caption + ' ' + (Get-CimInstance Win32_OperatingSystem).Version)
Add ("PowerShell " + $PSVersionTable.PSVersion + "; ExecutionPolicy " + ((Get-ExecutionPolicy -List | ForEach-Object { $_.Scope.ToString() + '=' + $_.ExecutionPolicy }) -join ', '))
Add ("Proxy variables: " + ((Get-ChildItem Env: | Where-Object { $_.Name -match '^(HTTP|HTTPS|ALL|NO)_PROXY$' } | ForEach-Object { $_.Name + '=' + $_.Value }) -join '; '))

Add "`n== Tools (version of the first one on PATH)"
foreach ($t in 'node','npm','npx','git','dotnet','python','py','uv','pipx','winget','pwsh','cargo','go','curl') {
  $c = Get-Command $t -ErrorAction SilentlyContinue | Select-Object -First 1
  if (-not $c) { Add ("{0,-8} -" -f $t); continue }
  $v = ''
  try { $v = ((& $c.Source '--version' 2>&1 | Select-Object -First 1) | Out-String).Trim() } catch { $v = 'error' }
  Add ("{0,-8} {1}  [{2}]" -f $t, $v, $c.Source)
}
if (Get-Command dotnet -ErrorAction SilentlyContinue) { Add "dotnet SDKs:"; dotnet --list-sdks | ForEach-Object { Add ("  " + $_) } }
if (Get-Command npm -ErrorAction SilentlyContinue) {
  Add ("npm prefix: " + (npm config get prefix 2>&1))
  Add "npm global packages:"; npm ls -g --depth=0 2>&1 | ForEach-Object { Add ("  " + $_) }
}

Add "`n== Agent CLIs already on PATH (looked up, not started)"
foreach ($n in 'claude','claude-agent-acp','codex','codex-acp','gemini','copilot','qwen','kimi','cursor-agent','agent','junie','cline','auggie','kilo','kilocode','vibe','vibe-acp','opencode','goose') {
  $c = @(Get-Command $n -All -ErrorAction SilentlyContinue)
  if ($c.Count -eq 0) { Add ("{0,-18} -" -f $n) } else { Add ("{0,-18} {1}" -f $n, (($c | ForEach-Object { $_.Source }) -join ' | ')) }
}

Add "`n== PATH"
$env:PATH.Split(';') | Where-Object { $_ } | ForEach-Object { Add ("  " + $_) }

Add "`n== Chat data folders and engines.json (names only)"
foreach ($root in $env:LOCALAPPDATA, $env:APPDATA) {
  Get-ChildItem $root -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match 'Chat|Pilot|OpenTools' } | ForEach-Object {
    Add ("  " + $_.FullName)
    Get-ChildItem $_.FullName -Recurse -File -Depth 2 -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '\.(json|log|txt)$' } | Select-Object -First 40 | ForEach-Object { Add ("      {0}  {1} B  {2}" -f $_.FullName.Substring(0, [Math]::Min(150, $_.FullName.Length)), $_.Length, $_.LastWriteTime) }
  }
}
$lines | Set-Content -Encoding UTF8 (Join-Path $Out 'inventory.txt')
Write-Host "`nSaved: $(Join-Path $Out 'inventory.txt')"
