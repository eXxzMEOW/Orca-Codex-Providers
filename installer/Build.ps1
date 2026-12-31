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
    'orca-plugin.json'        = 'AEF610BE256BEF159C2BDACE3A6C1749562E6AED4C4EFCFD158EDF0BFBB64B3C'
    'main.mjs'                = '07CCB7E20B6058FA44712268693DFEBC0579BE3A13E6CF2A7A2A30012FA910E4'
    'providers.mjs'           = '7DF67C3B219A39BB337D9F9B4D6A5D681920D60FFA6D31C8AE96D1D8F623FC20'
    'chats.mjs'               = 'AB08535EEBF2255F8ED1815B8430CF5D350E5065F84AFBD476170A74F149A750'
    'threads.mjs'             = '6669A7F2D12622E3C3C8BF9AB62831E36B3EA1C539570288E4201FFA30557366'
    'runtime.mjs'             = 'F372521BE99E277277A58C1B50FCEEFA4BBB2B3366A232735E0C8BF085B43958'
    'native\ProviderMenu.exe' = '07565045670CD8D760228881897C9D538E5446639AD3C1EECA8F820656E8BD86'
    'native\ProviderAuth.exe' = 'E1A16A5CE8CB2E947F1B2FF5B4F4A6F263FAE670711590BCFD2927DA8AF7983B'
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
