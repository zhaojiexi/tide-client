@echo off
setlocal
chcp 65001 >nul
title 潮汐海斗 - 构建客户端
set "TIDE_VERSION="
set /p "TIDE_VERSION="<"%~dp0VERSION"
echo 正在构建潮汐海斗 v%TIDE_VERSION% ...
if not exist "%~dp0bin" mkdir "%~dp0bin"
if not exist "%~dp0bin" goto failed
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %* >"%~dp0bin\build.log" 2>&1
if errorlevel 1 goto failed
echo.
echo 构建成功  潮汐海斗 v%TIDE_VERSION%
echo 程序位置  "%~dp0bin\潮汐海斗.exe"
echo.
if defined TIDE_BUILD_BATCH exit /b 0
choice /c 123 /n /m "[1] 启动客户端  [2] 打开程序文件夹  [3] 退出  "
if errorlevel 3 exit /b 0
if errorlevel 2 goto folder
if errorlevel 1 start "" "%~dp0bin\潮汐海斗.exe"
exit /b 0
:folder
start "" explorer.exe /select,"%~dp0bin\潮汐海斗.exe"
exit /b 0
:failed
echo.
echo 构建失败。请检查目录写入权限，并确认已关闭 bin 里的旧程序。
if exist "%~dp0bin\build.log" type "%~dp0bin\build.log"
echo 日志位置  "%~dp0bin\build.log"
if not defined TIDE_BUILD_BATCH pause
exit /b 1
