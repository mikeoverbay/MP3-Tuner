@echo off
rem Builds tunernative.dll (64-bit) for running the cross-platform app on Windows (for testing).
rem   miniaudio + LAME 3.100 + Rubber Band 4.0.0, C runtime linked statically.
rem Output: native\bin\win-x64\tunernative.dll
setlocal
cd /d "%~dp0"

set VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe
for /f "usebackq delims=" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set VSDIR=%%i
if not defined VSDIR (
  echo Visual Studio with the C++ tools was not found.
  exit /b 1
)
set RB=..\..\native\rubberband
set LAMESRC=lame\libmp3lame
set LAMEFILES=%LAMESRC%\bitstream.c %LAMESRC%\encoder.c %LAMESRC%\fft.c %LAMESRC%\gain_analysis.c %LAMESRC%\id3tag.c %LAMESRC%\lame.c %LAMESRC%\mpglib_interface.c %LAMESRC%\newmdct.c %LAMESRC%\presets.c %LAMESRC%\psymodel.c %LAMESRC%\quantize.c %LAMESRC%\quantize_pvt.c %LAMESRC%\reservoir.c %LAMESRC%\set_get.c %LAMESRC%\tables.c %LAMESRC%\takehiro.c %LAMESRC%\util.c %LAMESRC%\vbrquantize.c %LAMESRC%\VbrTag.c %LAMESRC%\version.c

if not exist bin\win-x64 mkdir bin\win-x64
if not exist obj\win-x64 mkdir obj\win-x64
cmd /c ""%VSDIR%\VC\Auxiliary\Build\vcvarsall.bat" x64 >nul && cl /nologo /O2 /MT /LD /W0 /DHAVE_CONFIG_H /DNOMINMAX /D_USE_MATH_DEFINES /D_CRT_SECURE_NO_WARNINGS /Ilame_config /Ilame\include /I%LAMESRC% tunernative.c %LAMEFILES% /EHsc /std:c++17 /Tp%RB%\single\RubberBandSingle.cpp /Foobj\win-x64\ /Fe:bin\win-x64\tunernative.dll /link /NOLOGO" || exit /b 1
echo Built bin\win-x64\tunernative.dll
