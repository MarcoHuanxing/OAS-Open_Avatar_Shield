@echo off
chcp 65001 >nul
title OpenAvatarShield v0.3 OSC Companion
echo Starting OpenAvatarShield OSC Companion GUI...
python "%~dp0oas_osc_ui.py" %*
if errorlevel 1 (
    echo.
    echo [Error] Python 3 not found or exited with an error.
    pause
)
