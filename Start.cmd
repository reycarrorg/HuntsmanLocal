@echo off
setlocal EnableExtensions
pushd "%~dp0" || exit /b 1
if /I "%~1"=="--build" goto build
if not exist "build\HuntsmanLocal.exe" goto build
if not exist "build\lib\NAudio.Core.dll" goto build
if not exist "build\lib\NAudio.Wasapi.dll" goto build
if not exist "build\OpenRGB\config\OpenRGB.json" goto build
if exist "build\OpenRGB\OpenRGB.exe" goto launch
:build
echo Preparing Huntsman Local for Windows x64...
if not exist cache mkdir cache
if not exist build\lib mkdir build\lib
if not exist build\OpenRGB\config mkdir build\OpenRGB\config
set "facade="
for /r "%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\netstandard" %%f in (netstandard.dll) do if exist "%%f" set "facade=%%f"
if not defined facade goto fail
call :fetch naudio.core.2.2.1.zip 794645dbfd30e4880663d52d9d9224d55c301fa54228ff623c95d572c7887347 https://api.nuget.org/v3-flatcontainer/naudio.core/2.2.1/naudio.core.2.2.1.nupkg || goto fail
call :fetch naudio.wasapi.2.2.1.zip c8396b8dbab86a2619edfd9158beaf18c21cb86677099b5594950fd8651b9d1a https://api.nuget.org/v3-flatcontainer/naudio.wasapi/2.2.1/naudio.wasapi.2.2.1.nupkg || goto fail
call :fetch OpenRGB_1.0_Windows_64_81bbe18.zip 182a52a3c97c4c4ae52c80286b4260c9666c51c3447dbc416ee8945f66192e90 https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.0/OpenRGB_1.0_Windows_64_81bbe18.zip || goto fail
"%SystemRoot%\System32\tar.exe" -xf cache\naudio.core.2.2.1.zip -C build\lib --strip-components 2 lib/netstandard2.0/NAudio.Core.dll || goto fail
"%SystemRoot%\System32\tar.exe" -xf cache\naudio.wasapi.2.2.1.zip -C build\lib --strip-components 2 lib/netstandard2.0/NAudio.Wasapi.dll || goto fail
"%SystemRoot%\System32\tar.exe" -xf cache\OpenRGB_1.0_Windows_64_81bbe18.zip -C build\OpenRGB --strip-components 1 || goto fail
copy /y OpenRGB.json build\OpenRGB\config\OpenRGB.json >nul || goto fail
for %%f in (LICENSE NAudio-LICENSE.txt HuntsmanLocal.exe.config) do copy /y "%%f" build\ >nul || goto fail
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /target:winexe /optimize+ /codepage:65001 /out:build\HuntsmanLocal.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:"%facade%" /r:build\lib\NAudio.Core.dll /r:build\lib\NAudio.Wasapi.dll src\*.cs || goto fail
echo Build complete.
if /I "%~1"=="--build" goto done
:launch
start "" "%~dp0build\HuntsmanLocal.exe"
:done
popd
exit /b 0
:fetch
if exist "cache\%~1" goto verify
echo Downloading %~1
"%SystemRoot%\System32\curl.exe" --proto "=https" --proto-redir "=https" --fail --location --retry 2 --output "cache\%~1" "%~3" || exit /b 1
:verify
"%SystemRoot%\System32\certutil.exe" -hashfile "cache\%~1" SHA256 | "%SystemRoot%\System32\findstr.exe" /i /x /c:"%~2" >nul
if errorlevel 1 (
    echo Invalid cache file %~1. Move this file out of cache and try again.
    exit /b 1
)
exit /b 0
:fail
echo Build stopped. Check your connection and the Windows requirements in README.md.
if /I not "%~1"=="--build" pause
popd
exit /b 1
