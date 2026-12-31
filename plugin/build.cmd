@echo off
setlocal
rem .NET Framework 4.8 is included on Windows 10/11. No NuGet or elevation.
set "FX=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319"
set "CSC=%FX%\csc.exe"
set "COMMON=/nologo /codepage:65001 /optimize+ /warnaserror+ /r:System.Security.dll"
set "UI=/r:System.Web.Extensions.dll /r:System.Net.Http.dll /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:%FX%\WPF\WindowsBase.dll /r:%FX%\WPF\PresentationCore.dll /r:%FX%\WPF\PresentationFramework.dll /resource:Menu.xaml,Menu.xaml /resource:..\orca-plugin.json,plugin.json Protect.cs Rows.cs MenuView.cs ChatView.cs Layout.cs Anchor.cs Releases.cs UpdateView.cs Catalog.cs WindowsCatalog.cs ModelView.cs"
pushd "%~dp0native" || exit /b 1
"%CSC%" %COMMON% /target:exe /out:ProviderAuth.exe /r:System.Management.dll ProviderAuth.cs || goto fail
set "TESTNAME=OrcaProviderTests-%RANDOM%-%RANDOM%"
set "TESTEXE=%TEMP%\%TESTNAME%.exe"
set "FONTS=%TEMP%\%TESTNAME%.g.resources"
if exist "%TESTEXE%" goto fail
powershell.exe -NoProfile -ExecutionPolicy Bypass -File FontResources.ps1 "%FONTS%" || goto fail
"%CSC%" %COMMON% /target:winexe /out:ProviderMenu.exe /resource:"%FONTS%",ProviderMenu.g.resources %UI% Program.cs || goto cleanupfail
if /i not "%~1"=="test" goto success
"%CSC%" %COMMON% /target:exe /out:"%TESTEXE%" /resource:"%FONTS%",%TESTNAME%.g.resources %UI% ..\tests\MenuTests.cs ..\tests\ChatTests.cs ..\tests\CatalogAccessTests.cs || goto cleanupfail
"%TESTEXE%" "%~2"
set "RC=%ERRORLEVEL%"
del /q "%TESTEXE%"
if not "%RC%"=="0" goto cleanupfail
:success
del /q "%FONTS%"
popd
exit /b 0
:cleanupfail
del /q "%FONTS%"
:fail
popd
exit /b 1
