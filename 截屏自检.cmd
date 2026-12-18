@echo off
setlocal
rem Shot self-test. Copy this file next to the program and run it on the PC that HAS the watermark.
rem It grabs one screen frame, lists top-level windows, and saves raw vs composited PNGs for diffing.
set "OUT=%~dp0shot-selftest"
set "EXE="
if exist "%~dp0wxd.files.wpf\bin\Debug\net10.0-windows7.0\wxd.files.winforms.exe" set "EXE=%~dp0wxd.files.wpf\bin\Debug\net10.0-windows7.0\wxd.files.winforms.exe"
if not defined EXE if exist "%~dp0publish\wxd.files.winforms.exe" set "EXE=%~dp0publish\wxd.files.winforms.exe"
if not defined EXE if exist "%~dp0bin\Debug\net10.0-windows7.0\wxd.files.winforms.exe" set "EXE=%~dp0bin\Debug\net10.0-windows7.0\wxd.files.winforms.exe"
if not defined EXE if exist "%~dp0wxd.files.winforms.exe" set "EXE=%~dp0wxd.files.winforms.exe"
if not defined EXE (
  echo [shot-selftest] wxd.files.winforms.exe not found next to this script.
  echo Put this file in the program folder ^(or the repo root^) and run again.
  pause
  exit /b 1
)
echo [shot-selftest] exe: %EXE%
echo [shot-selftest] out: %OUT%
start "" /wait "%EXE%" --shot-selftest "%OUT%"
if not exist "%OUT%\report.txt" echo [shot-selftest] report.txt missing - see fatal log.
start "" explorer "%OUT%"
pause
