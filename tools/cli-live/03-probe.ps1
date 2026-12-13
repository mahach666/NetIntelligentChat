# Runs acp-probe.mjs against each installed agent CLI: initialize + session/new (+ a prompt with -Prompt). Starts the real programs.
# Usage: 03-probe.ps1 [-Only claude,codex] [-Prompt "Say hi"] [-Timeout 90]   Output: out\probe-<id>.json and a summary table.
param([string[]]$Only, [string]$Prompt, [int]$Timeout = 90, [string]$Out = (Join-Path $PSScriptRoot 'out'))
$ErrorActionPreference = 'Continue'
New-Item -ItemType Directory -Force $Out | Out-Null
$engines = @(
  @{ id='claude';   names=@('claude-agent-acp.cmd','claude-agent-acp.exe'); args=@() },
  @{ id='codex';    names=@('codex-acp.cmd','codex-acp.exe');               args=@() },
  @{ id='gemini';   names=@('gemini.cmd','gemini.exe');                     args=@('--acp') },
  @{ id='copilot';  names=@('copilot.cmd','copilot.exe');                   args=@('--acp') },
  @{ id='qwen';     names=@('qwen.cmd','qwen.exe');                         args=@('--acp') },
  @{ id='kimi';     names=@('kimi.cmd','kimi.exe');                         args=@('acp') },
  @{ id='cursor';   names=@('cursor-agent.cmd','cursor-agent.exe','agent.exe','agent.cmd'); args=@('acp') },
  @{ id='junie';    names=@('junie.exe','junie.cmd');                       args=@('--acp=true') },
  @{ id='cline';    names=@('cline.cmd','cline.exe');                       args=@('--acp') },
  @{ id='auggie';   names=@('auggie.cmd','auggie.exe');                     args=@('--acp') },
  @{ id='kilo';     names=@('kilo.cmd','kilo.exe');                         args=@('acp') },
  @{ id='vibe';     names=@('vibe-acp.exe','vibe-acp.cmd');                 args=@() },
  @{ id='opencode'; names=@('opencode.cmd','opencode.exe');                 args=@('acp') },
  @{ id='goose';    names=@('goose.exe');                                   args=@('acp') }
)
$probe = Join-Path $PSScriptRoot 'acp-probe.mjs'
$rows = @()
foreach ($e in $engines) {
  if ($Only -and ($Only -notcontains $e.id)) { continue }
  $path = $null
  foreach ($n in $e.names) { $c = Get-Command $n -ErrorAction SilentlyContinue | Select-Object -First 1; if ($c) { $path = $c.Source; break } }
  if (-not $path) { $rows += [pscustomobject]@{ id=$e.id; result='not installed'; detail='' }; continue }
  $json = Join-Path $Out "probe-$($e.id).json"
  $probeArgs = @($probe, '--timeout', $Timeout)
  if ($Prompt) { $probeArgs += @('--prompt', $Prompt) }
  $probeArgs += '--'; $probeArgs += $path; $probeArgs += $e.args
  & node @probeArgs > $json 2> (Join-Path $Out "probe-$($e.id).err")
  try {
    $r = Get-Content $json -Raw | ConvertFrom-Json
    $init = $r.steps | Where-Object { $_.name -eq 'initialize' } | Select-Object -First 1
    $ns = $r.steps | Where-Object { $_.name -eq 'session/new' } | Select-Object -First 1
    $pr = $r.steps | Where-Object { $_.name -eq 'session/prompt' } | Select-Object -First 1
    $bad = $r.steps | Where-Object { $_.error -or $_.name -in 'timeout','exit','spawn-error' } | Select-Object -First 1
    $result = if ($pr -and -not $pr.error) { 'ANSWERED' } elseif ($ns -and -not $ns.error) { 'session ok' } elseif ($init -and -not $init.error) { 'initialized, no session' } else { 'FAILED' }
    $detail = ''
    if ($bad) { $detail = ($bad | ConvertTo-Json -Compress -Depth 4) }
    if ($init -and $init.authMethods) { $detail += '  auth: ' + (($init.authMethods | ForEach-Object { $_.id + '/' + $(if ($_.type) { $_.type } else { 'agent' }) }) -join ', ') }
    $rows += [pscustomobject]@{ id=$e.id; result=$result; detail=$detail.Substring(0, [Math]::Min(300, $detail.Length)) }
  } catch { $rows += [pscustomobject]@{ id=$e.id; result='probe output unreadable'; detail=(Get-Content (Join-Path $Out "probe-$($e.id).err") -Raw -ErrorAction SilentlyContinue) } }
}
$rows | Format-Table -AutoSize -Wrap | Out-String -Width 220 | Tee-Object (Join-Path $Out 'probe-summary.txt')
