@echo off
setlocal
chcp 65001 >nul
title 潮汐海斗 - 构建客户端
set "TIDE_VERSION="
set /p "TIDE_VERSION="<"%~dp0VERSION"
echo 正在构建潮汐海斗 v%TIDE_VERSION% ...
if not exist "%~dp0bin" mkdir "%~dp0bin"
if not exist "%~dp0bin" goto failed
set "TIDE_LAUNCH="
if not defined TIDE_BUILD_BATCH if "%~1"=="" set "TIDE_LAUNCH=-Launch"
set "TIDE_LOG=%~dp0bin\build-%RANDOM%-%RANDOM%.log"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %TIDE_LAUNCH% %* >"%TIDE_LOG%" 2>&1
set "TIDE_RESULT=%ERRORLEVEL%"
move /y "%TIDE_LOG%" "%~dp0bin\build.log" >nul
if not "%TIDE_RESULT%"=="0" goto failed
echo 构建成功  潮汐海斗 v%TIDE_VERSION%
echo 程序位置  "%~dp0bin\潮汐海斗.exe"
exit /b 0
:failed
echo.
echo 构建未完成。详细原因如下：
if exist "%~dp0bin\build.log" type "%~dp0bin\build.log"
echo 日志位置  "%~dp0bin\build.log"
if not defined TIDE_BUILD_BATCH pause
exit /b 1
