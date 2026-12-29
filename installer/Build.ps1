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
    'orca-plugin.json'        = '6190AF3479B46B87AC8348C1CA0DBD6019A0BDD293ECABF736FEDA589D85F211'
    'main.mjs'                = 'DBAB348A3E9672F5F0D25B6D4947DA31EC55B05D7764ABBC8AB498ED99DCF579'
    'providers.mjs'           = '810349F6863FA6BAA17391F6D8EA862E352F9D8D1A41438F61EE32E29E3C9FB5'
    'runtime.mjs'             = '3A035C4CBAE00557720F345557669E5B913D73AC189B661462161A8505872904'
    'native\ProviderMenu.exe' = '3288A6665241171C7E13C5A108428BC32C76C34C2AC7A3DF838626459F546375'
    'native\ProviderAuth.exe' = '2AE678ED151015DD03D38F7453E5FBDABE54892FC37F54404A39288DA2423F30'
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
