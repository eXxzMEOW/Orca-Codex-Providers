# Explicit release operation. Never runs the installer, tags or publishes.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'plugin'
$setup = Join-Path $root 'installer'
$package = Join-Path $setup 'package'
$build = Join-Path $setup 'Build.ps1'
$constants = Join-Path $setup 'Package.cs'
$cli = $env:ORCA_CLI_COMMAND
if (!$cli) { $cli = (Get-Command orca.exe -CommandType Application).Source }
if (Test-Path -LiteralPath (Join-Path $root "releases\$Version")) { throw 'Already archived. Increase the version.' }
$files = @('orca-plugin.json','main.mjs','providers.mjs','chats.mjs','threads.mjs','runtime.mjs','native\ProviderMenu.exe','native\ProviderAuth.exe')
$utf8 = New-Object Text.UTF8Encoding($false)
$utf8Bom = New-Object Text.UTF8Encoding($true)
$buildText = [IO.File]::ReadAllText($build)
$packageText = [IO.File]::ReadAllText($constants)
if (!$packageText.Contains('const string Release = "' + $Version + '"') -or
    ![IO.File]::ReadAllText((Join-Path $source 'runtime.mjs')).Contains("version:'$Version'") -or
    ![IO.File]::ReadAllText((Join-Path $setup 'SetupWindow.cs')).Contains('AssemblyFileVersion("' + $Version + '.0")') -or
    ![IO.File]::ReadAllText((Join-Path $setup 'setup.manifest')).Contains('assemblyIdentity version="' + $Version + '.0"')) {
    throw 'Set the same version in the plugin and installer sources before packaging.'
}
function Get-ReleaseIdentity([string]$Folder) {
    $inspection = & $cli plugin inspect $Folder --json | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or !$inspection.ok -or !$inspection.result.valid) { throw 'Invalid release directory' }
    $plugin = $inspection.result.plugin
    if ($plugin.pluginKey -cne 'local.codex-providers' -or $plugin.version -cne $Version -or
        $plugin.grants.execution -cne 'trusted-worker' -or $plugin.grants.capabilities.Count -ne 0 -or
        $inspection.result.contentHash -cnotmatch '^[0-9a-f]{64}$') { throw 'Unexpected plugin metadata or grants' }
    return $inspection.result.contentHash
}
$temp = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).ProviderPath
$name = 'OrcaPackage-' + [Guid]::NewGuid().ToString('N')
$scratch = Join-Path $temp $name
$null = New-Item -ItemType Directory -Path $scratch
try {
    $copy = Join-Path $scratch 'plugin'
    $payload = Join-Path $scratch 'package'
    Copy-Item -LiteralPath $source -Destination $copy -Recurse -Force
    $null = New-Item -ItemType Directory -Path (Join-Path $payload 'native') -Force
    & (Join-Path $copy 'build.cmd') test | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Native build or tests failed' }
    foreach ($file in $files) {
        $path = Join-Path $copy $file
        Copy-Item -LiteralPath $path -Destination (Join-Path $payload $file)
        $pattern = "(?m)(^\s*'" + [regex]::Escape($file) + "'\s*=\s*')[0-9A-F]{64}'"
        if ([regex]::Matches($buildText,$pattern).Count -ne 1) { throw "Unexpected build entry for $file" }
        $buildText = [regex]::Replace($buildText,$pattern,('${1}' + (Get-FileHash -LiteralPath $path).Hash + "'"))
    }
    $full = Get-ReleaseIdentity $copy
    $compact = Get-ReleaseIdentity $payload
    foreach ($key in 'Identity','FullIdentity') {
        $hash = if ($key -eq 'Identity') { $compact } else { $full }
        $pattern = '(const string ' + $key + ' = ")[a-f0-9]{64}"'
        if ([regex]::Matches($packageText,$pattern).Count -ne 1) { throw "Unexpected $key" }
        $packageText = [regex]::Replace($packageText,$pattern,('${1}' + $hash + '"'))
    }
    # A previous release may lack newly added modules. Never overwrite an unexpected entry.
    foreach ($dir in $package,(Join-Path $package 'native')) {
        $item = Get-Item -LiteralPath $dir -Force
        if (!$item.PSIsContainer -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe package directory' }
    }
    foreach ($item in Get-ChildItem -LiteralPath $package -Recurse -Force) {
        $relative = $item.FullName.Substring($package.Length + 1)
        if ($item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
            ($item.PSIsContainer -and $relative -cne 'native') -or
            (!$item.PSIsContainer -and $files -cnotcontains $relative)) { throw "Unexpected package entry $relative" }
    }
    foreach ($file in $files) {
        if ($file.EndsWith('.exe')) { Copy-Item -LiteralPath (Join-Path $copy $file) -Destination (Join-Path $source $file) -Force }
        Copy-Item -LiteralPath (Join-Path $payload $file) -Destination (Join-Path $package $file) -Force
    }
    if ((Get-ReleaseIdentity $source) -cne $full -or (Get-ReleaseIdentity $package) -cne $compact) { throw 'Files changed during preparation' }
    [IO.File]::WriteAllText($constants,$packageText,$utf8)
    [IO.File]::WriteAllText($build,$buildText,$utf8Bom)
    Write-Host "Full $full"
    Write-Host "Package $compact"
} finally {
    $item = Get-Item -LiteralPath $scratch -Force
    if ($item.FullName -ne (Join-Path $temp $name) -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected temporary directory. Skipping cleanup.'
    }
    Remove-Item -LiteralPath $item.FullName -Recurse -Force
}
