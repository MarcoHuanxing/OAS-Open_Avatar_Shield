@echo off
chcp 65001 >nul
title OpenAvatarShield — VRChat OSC 本地密钥解锁助手
echo ============================================================
echo   OpenAvatarShield 1.0 · VRChat OSC 本地密钥解锁助手
echo ============================================================
python -c "import customtkinter" 2>nul
if errorlevel 1 (
    echo [提示] 正在安装现代桌面 UI 库 (customtkinter)，仅首次需要几秒...
    python -m pip install -q -r "%~dp0requirements.txt" 2>nul
    if errorlevel 1 (
        echo [提示] 离线或未安装 pip，将自动启用本地现代化 Web 桌面窗口模式。
    )
)
echo 正在启动助手界面...
python "%~dp0oas_osc_ui.py" %*
if errorlevel 1 (
    echo.
    echo [错误] 未检测到 Python 3 或程序异常退出。
    pause
)
