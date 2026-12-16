@echo off
rem Builds both installers:  installer\out\mp3_tuner-setup-32bit.msi  and  mp3_tuner-setup-64bit.msi
rem (no version in the names, so the README's "latest release" download links always work)
rem Needs: .NET 10 SDK, and the WiX tool:  dotnet tool install -g wix --version 5.0.2
rem                                        wix extension add -g WixToolset.UI.wixext/5.0.2
setlocal
cd /d "%~dp0"
set VERSION=1.0.0

where wix >nul 2>nul
if errorlevel 1 (
    if exist "%USERPROFILE%\.dotnet\tools\wix.exe" (set "PATH=%PATH%;%USERPROFILE%\.dotnet\tools") else (
        echo WiX not found. Install it with:  dotnet tool install -g wix --version 5.0.2
        exit /b 1
    )
)

if not exist ..\native\bin\x64\rubberband.dll (
    echo Building the Rubber Band engine first...
    call ..\native\build_rubberband.bat || exit /b 1
)

for %%A in (x86 x64) do (
    echo.
    echo === Publishing %%A ===
    if exist ..\publish\win-%%A rmdir /s /q ..\publish\win-%%A
    dotnet publish ..\mp3_tuner.vbproj -c Release -r win-%%A --self-contained true -o ..\publish\win-%%A -nologo -v q || exit /b 1
)

if not exist out mkdir out
call :msi x86 32bit || exit /b 1
call :msi x64 64bit || exit /b 1
echo.
echo Done:
dir /b out\*.msi
exit /b 0

:msi
echo.
echo === Building %2 installer ===
wix build mp3_tuner.wxs -arch %1 -ext WixToolset.UI.wixext ^
    -d Version=%VERSION% -d Platform=%1 -d PublishDir=..\publish\win-%1 ^
    -o out\mp3_tuner-setup-%2.msi
exit /b %errorlevel%
