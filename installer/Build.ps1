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
    'orca-plugin.json'        = 'B15DCFC57E85FF52BE5C2C7B9BEA2D22EF1EE5E593D189D8285A93E7F8BE44B3'
    'main.mjs'                = '2C2DA964EA6D5872FABC80C363E005F724117A78A93A42E8EAC65304F35D2022'
    'providers.mjs'           = '35481A53B85055AFBE109698845C481BBA9B7E6750999EF8497CD81C21158985'
    'runtime.mjs'             = 'F1BA80A049A693910DB6C4A7398BAF43EBEF1FC3DD1FC5135AE2D1ED7209D07C'
    'native\ProviderMenu.exe' = 'B55B8FDDFA9FBA75F859E09D111FB9C3755C26DAC3D58FF11304C2B6B26F21AD'
    'native\ProviderAuth.exe' = '7BC5ECF71D681BB9ACEE156427526AEAF22CD6C739F92D3528936A2051547F2A'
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
