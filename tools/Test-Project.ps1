# Windows PowerShell 5.1. Test in a scratch copy because build.cmd replaces both EXEs.
[CmdletBinding()]
param([switch]$Release, [string]$InstallerPath)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($InstallerPath) {
    if (!$Release) { throw '-InstallerPath requires -Release' }
    $InstallerPath = (Resolve-Path -LiteralPath $InstallerPath).ProviderPath
}
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'plugin'
$cli = $env:ORCA_CLI_COMMAND
if (!$cli) { $cli = (Get-Command orca.exe -CommandType Application).Source }

function Invoke-PluginCheck([string]$Action, [string]$Folder) {
    & $cli plugin $Action $Folder | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "orca plugin $Action failed ($LASTEXITCODE)" }
}

function Invoke-IntegrationTest([string]$Folder) {
    $test = Join-Path $Folder 'tests\integration.mjs'
    $node = Get-Command node.exe -CommandType Application -ErrorAction SilentlyContinue
    if ($node -and [int](& $node.Source -p 'parseInt(process.versions.node,10)') -ge 20) {
        & $node.Source $test | Out-Host
    } else {
        $desktop = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $cli) '..\..\Orca.exe'))
        if (!(Test-Path -LiteralPath $desktop -PathType Leaf)) { throw 'Install Node 20+ or use the desktop Orca CLI.' }
        $previous = $env:ELECTRON_RUN_AS_NODE
        try {
            $env:ELECTRON_RUN_AS_NODE = '1'
            & $desktop $test | Out-Host
        } finally { $env:ELECTRON_RUN_AS_NODE = $previous }
    }
    if ($LASTEXITCODE -ne 0) { throw "Integration test failed ($LASTEXITCODE)" }
}

function Assert-PluginIdentity([string]$Folder, [string]$Identity, [string]$Version) {
    $reply = & $cli plugin inspect $Folder --json | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or !$reply.ok -or !$reply.result.valid) { throw "Invalid plugin in $Folder" }
    $item = $reply.result.plugin
    if ($item.pluginKey -cne 'local.codex-providers' -or $item.version -cne $Version -or
        $item.grants.execution -cne 'trusted-worker' -or $item.grants.capabilities.Count -ne 0 -or
        $reply.result.contentHash -cne $Identity) { throw "Unexpected release identity or grants in $Folder" }
    Write-Host "Verified $Version  $Identity"
}

function Assert-InstallerResources([string]$Exe, [IO.FileInfo[]]$Files, [string]$Version) {
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo($Exe).FileVersion -ne "$Version.0") { throw 'Wrong EXE version' }
    # Read the managed resources without invoking the installer entry point or locking the EXE.
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($Exe))
    $names = $assembly.GetManifestResourceNames()
    if ($names.Count -ne $Files.Count + 1 -or $names -cnotcontains 'Window.xaml') { throw 'Unexpected resources' }
    $layout = $assembly.GetManifestResourceStream('Window.xaml')
    try {
        if ((Get-FileHash -InputStream $layout).Hash -ne (Get-FileHash -LiteralPath (Join-Path $root 'installer\Window.xaml')).Hash) {
            throw 'Different installer window resource'
        }
    } finally { $layout.Dispose() }
    foreach ($file in $Files) {
        $stream = $assembly.GetManifestResourceStream('payload.' + $file.Name)
        if (!$stream) { throw "Missing installer resource $($file.Name)" }
        try {
            if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
                throw "Different installer resource $($file.Name)"
            }
        } finally { $stream.Dispose() }
    }
}

function Test-InstallerPackage([string]$Folder) {
    $package = Join-Path $Folder 'package'
    $manifest = Get-Content -LiteralPath (Join-Path $source 'orca-plugin.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $constants = Get-Content -LiteralPath (Join-Path $Folder 'Package.cs') -Raw -Encoding UTF8
    $version = $manifest.version
    if (!$constants.Contains('const string Release = "' + $version + '"')) { throw 'Installer version differs from plugin' }
    $fullHash = [regex]::Match($constants, 'const string FullIdentity = "([a-f0-9]{64})"').Groups[1].Value
    $packageHash = [regex]::Match($constants, 'const string Identity = "([a-f0-9]{64})"').Groups[1].Value
    Assert-PluginIdentity $source $fullHash $version
    Assert-PluginIdentity $package $packageHash $version
    $files = @(Get-ChildItem -LiteralPath $package -Recurse -File -Force)
    $expectedFiles = @('orca-plugin.json','main.mjs','runtime.mjs','providers.mjs','chats.mjs','threads.mjs',
        'native\ProviderAuth.exe','native\ProviderMenu.exe')
    $relativeFiles = @($files | ForEach-Object { $_.FullName.Substring($package.Length + 1) })
    if (Compare-Object $expectedFiles $relativeFiles -CaseSensitive) { throw 'Unexpected plugin package contents' }
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($package.Length + 1)
        if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath (Join-Path $source $relative)).Hash) {
            throw "Plugin and installer differ in $relative"
        }
    }
    $fileName = 'Orca-Codex-Providers-Setup.exe'
    $releaseDir = Join-Path $root "releases\$version"
    if (Test-Path -LiteralPath $releaseDir -PathType Container) {
        $published = Join-Path $releaseDir $fileName
        $expected = (Get-Content -LiteralPath (Join-Path $releaseDir 'SHA256SUMS') -Raw).Trim()
        if ($expected -ne ((Get-FileHash -LiteralPath $published).Hash + '  ' + $fileName)) { throw 'Archived EXE checksum mismatch' }
        Assert-InstallerResources $published $files $version
        Write-Host 'Archived EXE checksum and embedded plugin files verified.'
    }
    if ($InstallerPath) {
        Assert-InstallerResources $InstallerPath $files $version
        Write-Host "Verified installer $version, $($files.Count) plugin files and Window.xaml, SHA-256 $((Get-FileHash -LiteralPath $InstallerPath).Hash)"
    }
    & (Join-Path $Folder 'Build.ps1') | Out-Null
    Assert-InstallerResources (Join-Path $Folder "bin\$fileName") $files $version
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $safety = Join-Path $Folder 'bin\Safety.exe'
    $resources = foreach ($file in $files) { '/resource:' + $file.FullName + ',payload.' + $file.Name }
    & $compiler /nologo /codepage:65001 /warnaserror+ /target:exe /r:System.Web.Extensions.dll "/out:$safety" @resources `
        (Join-Path $Folder 'OrcaHost.cs') (Join-Path $Folder 'Package.cs') (Join-Path $Folder 'qa\Safety.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Installer decision tests failed to compile' }
    & $safety (Join-Path $Folder 'bin\fixture')
    if ($LASTEXITCODE -ne 0) { throw 'Installer decision tests failed' }
    Write-Host 'Temporary installer compiled and verified. No installation was performed.'
}

$tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).ProviderPath
$name = 'OrcaProviders-' + [Guid]::NewGuid().ToString('N')
$scratch = Join-Path $tempRoot $name
$null = New-Item -ItemType Directory -Path $scratch
try {
    $plugin = Join-Path $scratch 'plugin'
    Copy-Item -LiteralPath $source -Destination $plugin -Recurse -Force
    & (Join-Path $plugin 'build.cmd') test | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Native build or tests failed ($LASTEXITCODE)" }
    Invoke-PluginCheck validate $plugin
    Invoke-PluginCheck check $plugin
    Invoke-PluginCheck test $plugin
    if ($Release) {
        $installer = Join-Path $scratch 'installer'
        Copy-Item -LiteralPath (Join-Path $root 'installer') -Destination $installer -Recurse -Force
        Test-InstallerPackage $installer
        # Run the integration suite with only the modules and binaries delivered in the EXE.
        $compact = Join-Path $scratch 'compact'
        Copy-Item -LiteralPath (Join-Path $installer 'package') -Destination $compact -Recurse -Force
        Copy-Item -LiteralPath (Join-Path $plugin 'tests') -Destination (Join-Path $compact 'tests') -Recurse -Force
        Invoke-IntegrationTest $compact
    } else { Invoke-IntegrationTest $plugin }
} finally {
    $item = Get-Item -LiteralPath $scratch -Force
    if ($item.FullName -ne (Join-Path $tempRoot $name) -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'Unsafe temporary directory. Skipping cleanup.'
    }
    Remove-Item -LiteralPath $item.FullName -Recurse -Force
}
