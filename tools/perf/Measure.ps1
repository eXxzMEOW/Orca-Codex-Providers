[CmdletBinding()]
param([Parameter(Mandatory)][string]$Lab, [ValidateRange(1,100)][int]$Runs = 20,
      [string]$Source)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# This script clears its process environment. Never do that in the caller's interactive shell.
$command = [Environment]::GetCommandLineArgs()
$index = [array]::IndexOf([string[]]($command | ForEach-Object { $_.ToLowerInvariant() }), '-file')
if ($index -lt 0 -or (Resolve-Path -LiteralPath $command[$index+1]).ProviderPath -ne $PSCommandPath) {
    throw 'Run in a separate process: powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\perf\Measure.ps1 -Lab <new absolute path>'
}
if (!$Source) { $Source = Join-Path $PSScriptRoot '..\..\plugin' }
$Source = (Resolve-Path -LiteralPath $Source).ProviderPath
if ($Lab -notmatch '^[A-Za-z]:[\\/]') { throw 'Use an absolute local path' }
$Lab = [IO.Path]::GetFullPath($Lab)
if ((Test-Path -LiteralPath $Lab) -or $Lab.StartsWith($Source+'\',[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose a new lab directory outside the plugin'
}
$desktop = [IO.Path]::GetFullPath((Join-Path (Split-Path $env:ORCA_CLI_COMMAND) '..\..\Orca.exe'))
$codex = 'Microsoft\WinGet\Packages\OpenAI.Codex_Microsoft.Winget.Source_8wekyb3d8bbwe\codex-x86_64-pc-windows-msvc.exe'
$exe = Join-Path $env:LOCALAPPDATA $codex
$null = New-Item -ItemType Directory -Path $Lab
$plugin = Join-Path $Lab 'plugin'
Copy-Item -LiteralPath $Source -Destination $plugin -Recurse
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Popup.cs') -Destination (Join-Path $plugin 'native\Program.cs') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'measure.mjs') -Destination $Lab
# Run in a separate powershell.exe: no session, user tokens, login or provider overrides.
foreach ($v in Get-ChildItem Env:) {
    if ($v.Name -notin 'SYSTEMROOT','WINDIR','COMSPEC','PATH','PATHEXT','SYSTEMDRIVE','PROGRAMDATA','PROGRAMFILES',
        'PROGRAMFILES(X86)','PROCESSOR_ARCHITECTURE','OS','NUMBER_OF_PROCESSORS','PSModulePath','USERNAME') {
        [Environment]::SetEnvironmentVariable($v.Name,$null,'Process')
    }
}
$env:USERPROFILE = Join-Path $Lab 'user'
$env:CODEX_HOME = Join-Path $env:USERPROFILE '.codex'
$env:LOCALAPPDATA = Join-Path $Lab 'local'
$env:APPDATA = Join-Path $Lab 'roaming'
$env:ORCA_USER_DATA_PATH = Join-Path $env:APPDATA 'orca'
$env:TEMP = $env:TMP = Join-Path $Lab 'temp'
$binary = Join-Path $env:LOCALAPPDATA $codex
$null = New-Item -ItemType Directory -Path $env:CODEX_HOME,$env:ORCA_USER_DATA_PATH,$env:TEMP,(Split-Path $binary)
Copy-Item -LiteralPath $exe -Destination $binary
Set-Location -LiteralPath $Lab
& (Join-Path $plugin 'build.cmd')
if ($LASTEXITCODE) { throw 'Lab build failed' }
$env:ELECTRON_RUN_AS_NODE = '1'
foreach ($i in 1..$Runs) {
    foreach ($layout in $(if ($i % 2) { 'expanded','compact' } else { 'compact','expanded' })) {
        & $desktop .\measure.mjs $layout $i | Out-Host
        if ($LASTEXITCODE) { throw "Failed: $layout $i" }
    }
}
