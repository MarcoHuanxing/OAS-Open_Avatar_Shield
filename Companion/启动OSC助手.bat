@echo off
setlocal EnableExtensions
title OpenAvatarShield OSC Companion

set "SCRIPT_DIR=%~dp0"
if exist "%SCRIPT_DIR%dist\OpenAvatarShield_OSC.exe" (
    start "" "%SCRIPT_DIR%dist\OpenAvatarShield_OSC.exe" %*
    exit /b 0
)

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

%PY_CMD% -c "import customtkinter" >nul 2>&1
if not errorlevel 1 goto :run_app

echo [OpenAvatarShield] Installing modern UI package (customtkinter)...
%PY_CMD% -m pip install -q -r "%SCRIPT_DIR%requirements.txt" >nul 2>&1
if errorlevel 1 echo [OpenAvatarShield] Offline mode: falling back to local Web App UI.

:run_app
echo [OpenAvatarShield] Launching OSC Companion...
%PY_CMD% "%SCRIPT_DIR%oas_osc_ui.py" %*
if errorlevel 1 goto :run_error
exit /b 0

:no_python
echo.
echo [Error] Python 3 was not found on this PC.
echo Please install Python 3 from https://www.python.org/downloads/
echo or build/download OpenAvatarShield_OSC.exe.
echo.
pause
exit /b 1

:run_error
echo.
echo [Error] OpenAvatarShield OSC Companion exited with an error.
echo.
pause
exit /b 1
