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
    'orca-plugin.json'        = 'A1D25EAF949D22A70F249889AD238791DA4A64D12A57E59226FB5F08E77E4408'
    'main.mjs'                = '41EEE14F9D79349C773BBEA9660074A92639471ED18E3854ABC835E2B4E42601'
    'providers.mjs'           = '3FD6189DFAD0050128520C72A59B7AA2741652C43C7441C13FFE2885103FA321'
    'runtime.mjs'             = 'F463BBD8C4F2DEE9B4CA78373D2CA018A314D3DD7B02FCC72CD10BD860AFCAFA'
    'native\ProviderMenu.exe' = '4DE1D31FC7358549DC3E8FD128BBDCE0FD17714E5A696F0FAE5DC9D1F742E796'
    'native\ProviderAuth.exe' = '9F71B287F442ADC7828CEF0EB7A91B3F740B61E2E15FC6CFB85E8D1BA85A5E06'
}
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
