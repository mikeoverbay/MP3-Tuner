@echo off
rem Accuracy self-test: shifts test songs by every semitone and measures them with an FFT.
rem Playback checks use silent files, so nothing is heard. Takes about a minute.
chcp 65001 >nul
set EXE=%~dp0bin\Release\net10.0-windows\mp3_tuner.exe
if not exist "%EXE%" dotnet build "%~dp0mp3_tuner.vbproj" -c Release -nologo -v q || (pause & exit /b 1)
echo Running mp3_tuner self-test...
"%EXE%" --selftest > "%~dp0selftest_results.txt"
type "%~dp0selftest_results.txt"
echo.
echo (Saved to selftest_results.txt)
pause
