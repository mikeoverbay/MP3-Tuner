@echo off
rem Builds rubberband.dll (Rubber Band Library v4.0.0, GPL) for 32-bit and 64-bit Windows
rem from the single-file source, with Visual Studio's C++ compiler.
rem Output: native\bin\x86\rubberband.dll and native\bin\x64\rubberband.dll
rem The C runtime is linked statically (/MT), so no Visual C++ redistributable is needed.
setlocal
cd /d "%~dp0"

set VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe
for /f "usebackq delims=" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set VSDIR=%%i
if not defined VSDIR (
  echo Visual Studio with the C++ tools was not found.
  exit /b 1
)
set VCVARS=%VSDIR%\VC\Auxiliary\Build\vcvarsall.bat

for %%A in (x86 x64) do (
  if not exist bin\%%A mkdir bin\%%A
  if not exist obj\%%A mkdir obj\%%A
  cmd /c ""%VCVARS%" %%A >nul && cl /nologo /O2 /EHsc /MT /LD /std:c++17 /DNOMINMAX /D_USE_MATH_DEFINES /W0 rubberband\single\RubberBandSingle.cpp /Fo:obj\%%A\ /Fe:bin\%%A\rubberband.dll /link /NOLOGO" || exit /b 1
  echo Built bin\%%A\rubberband.dll
)
