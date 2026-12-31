[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path -LiteralPath "$framework\csc.exe")) { $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$compiler = Join-Path $framework 'csc.exe'
$bin = Join-Path $PSScriptRoot 'bin'
[void][IO.Directory]::CreateDirectory($bin)
$exe = Join-Path $bin 'Orca-Codex-Providers-Setup.exe'
$files = [ordered]@{
    'orca-plugin.json'        = '2E39E2CC65BC14CFF831A5EE793961440C4332F3959B2190FE60C21FBA9F4E0E'
    'main.mjs'                = '5F7A7EEB864BB605B4860279CB762E79E49F8B4522774BB9559BC7662EC4E6A9'
    'providers.mjs'           = '7DF67C3B219A39BB337D9F9B4D6A5D681920D60FFA6D31C8AE96D1D8F623FC20'
    'chats.mjs'               = 'AB08535EEBF2255F8ED1815B8430CF5D350E5065F84AFBD476170A74F149A750'
    'threads.mjs'             = '6669A7F2D12622E3C3C8BF9AB62831E36B3EA1C539570288E4201FFA30557366'
    'runtime.mjs'             = '2CD1B0420D2FC3AFFB20AB97848B6C1B8443384B5B00552399C9276F24571ADE'
    'native\ProviderMenu.exe' = 'F3850056400341F6DEE6386F384FD3D0DE8A8FB88E8AC6E4048ED3CC34151326'
    'native\ProviderAuth.exe' = '6DD45EC84E3B6B5B5D60D8D40A8DD5FDDD620E50EB348F8BD6A75772F4A7D59E'
}
$package = Join-Path $PSScriptRoot 'package'
if (@(Get-ChildItem -LiteralPath $package -Recurse -Force -File).Count -ne $files.Count) { throw 'Unexpected package layout' }
$resources = foreach ($name in $files.Keys) {
    $file = Get-Item -LiteralPath (Join-Path "$PSScriptRoot\package" $name)
    if ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $files[$name]) { throw "Package mismatch in $name" }
    '/resource:package\' + $name + ',payload.' + $file.Name
}
$opts = @('/nologo','/target:winexe','/platform:anycpu','/optimize+','/debug-','/warnaserror+',
    '/codepage:65001','/win32icon:setup.ico','/win32manifest:setup.manifest','/resource:Window.xaml,Window.xaml',
    '/r:System.Web.Extensions.dll','/r:System.Xaml.dll',"/r:$framework\WPF\WindowsBase.dll",
    "/r:$framework\WPF\PresentationCore.dll","/r:$framework\WPF\PresentationFramework.dll", "/out:$exe")
Push-Location -LiteralPath $PSScriptRoot
try {
    & $compiler @opts @resources OrcaHost.cs Package.cs SetupWindow.cs
    if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
    Get-Item -LiteralPath $exe | Select-Object FullName,Length,LastWriteTime
    Get-FileHash -LiteralPath $exe -Algorithm SHA256 | Select-Object -ExpandProperty Hash
} finally { Pop-Location }
