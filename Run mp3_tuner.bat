@echo off
rem Starts mp3_tuner. Build it first in Visual Studio (Release) or with: dotnet build -c Release
set EXE=%~dp0bin\Release\net10.0-windows\mp3_tuner.exe
if not exist "%EXE%" (
  echo mp3_tuner has not been built yet. Building it now...
  dotnet build "%~dp0mp3_tuner.vbproj" -c Release -nologo -v q || (pause & exit /b 1)
)
start "" "%EXE%"
