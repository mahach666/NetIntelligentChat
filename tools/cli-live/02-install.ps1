# Installs the agent CLIs the chat's catalog knows, the way a user would (npm install -g, no admin rights).
# Usage: 02-install.ps1 [-Only claude,codex]  Output: out\install-<id>.log and a summary.
param([string[]]$Only, [string]$Out = (Join-Path $PSScriptRoot 'out'))
$ErrorActionPreference = 'Continue'
New-Item -ItemType Directory -Force $Out | Out-Null
$packages = [ordered]@{
  claude   = '@agentclientprotocol/claude-agent-acp'
  codex    = '@agentclientprotocol/codex-acp'
  gemini   = '@google/gemini-cli'
  copilot  = '@github/copilot'
  qwen     = '@qwen-code/qwen-code'
  kimi     = '@moonshot-ai/kimi-code'
  auggie   = '@augmentcode/auggie'
  kilo     = '@kilocode/cli'
  cline    = 'cline'
  opencode = 'opencode-ai'
}
if (-not (Get-Command npm -ErrorAction SilentlyContinue)) { throw 'npm is not installed: install Node.js first (winget install OpenJS.NodeJS.LTS).' }
foreach ($id in $packages.Keys) {
  if ($Only -and ($Only -notcontains $id)) { continue }
  $log = Join-Path $Out "install-$id.log"
  $sw = [Diagnostics.Stopwatch]::StartNew()
  & npm install -g $packages[$id] --no-audit --no-fund *> $log
  Write-Host ("{0,-9} {1,-40} exit {2}  {3:n0} s" -f $id, $packages[$id], $LASTEXITCODE, $sw.Elapsed.TotalSeconds)
}
