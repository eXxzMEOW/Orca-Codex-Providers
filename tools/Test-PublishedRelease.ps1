# Run separately after publication. Use the same anonymous, bounded HTTPS
# requests and release checks as the menu, without launching the installer.
[CmdletBinding()]
param([ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$manifest = Join-Path $root 'plugin\orca-plugin.json'
if (!$Version) { $Version = (Get-Content -Raw -Encoding UTF8 -LiteralPath $manifest | ConvertFrom-Json).version }
if ($Version -cnotmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z') { throw 'Expected X.Y.Z' }
$archive = Join-Path $root "releases\$Version"
$file = 'Orca-Codex-Providers-Setup.exe'
foreach ($name in @($file, 'SHA256SUMS')) {
    if (!(Test-Path -LiteralPath (Join-Path $archive $name) -PathType Leaf)) { throw "No archived $name for $Version" }
}
if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $archive $file)).FileVersion -cne "$Version.0") {
    throw 'Archived EXE has an unexpected version'
}
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$source = Join-Path $root 'plugin\native\Releases.cs'
$test = Join-Path $PSScriptRoot 'PublishedRelease.cs'
$runner = Join-Path ([IO.Path]::GetTempPath()) ('OrcaReleaseCheck-' + [Guid]::NewGuid().ToString('N') + '.exe')
if (Test-Path -LiteralPath $runner) { throw 'Temporary file already exists' }
try {
    & $compiler /nologo /codepage:65001 /warnaserror+ /target:exe /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Security.dll "/resource:$manifest,plugin.json" "/out:$runner" $source $test
    if ($LASTEXITCODE -ne 0) { throw 'Cannot compile release verifier' }
    & $runner $Version $archive
    if ($LASTEXITCODE -ne 0) { throw 'Published release verification failed' }
} finally {
    if (Test-Path -LiteralPath $runner -PathType Leaf) { Remove-Item -LiteralPath $runner }
}
