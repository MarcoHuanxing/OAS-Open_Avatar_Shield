@echo off
setlocal EnableExtensions
title Build OpenAvatarShield_OSC.exe

set "SCRIPT_DIR=%~dp0"
set "PY_CMD="

py -3 -c "import sys" >nul 2>&1
if not errorlevel 1 set "PY_CMD=py -3"

if not defined PY_CMD (
    python -c "import sys" >nul 2>&1
    if not errorlevel 1 set "PY_CMD=python"
)

if not defined PY_CMD (
    python3 -c "import sys" >nul 2>&1
    if not errorlevel 1 set "PY_CMD=python3"
)

if not defined PY_CMD goto :no_python

echo [OpenAvatarShield] Packaging standalone Windows EXE (OpenAvatarShield_OSC.exe)...
%PY_CMD% "%SCRIPT_DIR%build_exe.py"
if errorlevel 1 goto :build_fail

echo.
echo [Done] Output: "%SCRIPT_DIR%dist\OpenAvatarShield_OSC.exe"
if exist "%SCRIPT_DIR%dist" explorer "%SCRIPT_DIR%dist"
pause
exit /b 0

:no_python
echo [Error] Python 3 is required to package the EXE.
pause
exit /b 1

:build_fail
echo [Error] Packaging failed. Check the messages above.
pause
exit /b 1
