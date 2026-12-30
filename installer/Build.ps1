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
    'orca-plugin.json'        = 'E2918B261E876BC7F5FD8F4D12B6CBFAE04E6DF13D8DF62821A7FAF48EA8AC23'
    'main.mjs'                = 'DBAB348A3E9672F5F0D25B6D4947DA31EC55B05D7764ABBC8AB498ED99DCF579'
    'providers.mjs'           = '810349F6863FA6BAA17391F6D8EA862E352F9D8D1A41438F61EE32E29E3C9FB5'
    'runtime.mjs'             = 'B5C3BA9E4E55940BD2FBDFA693A308B1ADE73F61CFF492ADCC91BA8AC4E7C8D7'
    'native\ProviderMenu.exe' = '17896A5D81C4E3211AB82CEEFFC47149B10070111CE41E582D76EC7FEE9433F8'
    'native\ProviderAuth.exe' = '7C669E82D198874A8C737602EF56CEF0868A6546BC86872E8C553375FF83C374'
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
