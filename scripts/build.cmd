@echo off
setlocal DisableDelayedExpansion
chcp 65001 >nul
title 潮汐海斗 - 构建客户端
for %%I in ("%~dp0..") do set "TIDE_ROOT=%%~fI"
set "TIDE_VERSION="
set /p "TIDE_VERSION="<"%TIDE_ROOT%\VERSION"
echo 正在构建潮汐海斗 v%TIDE_VERSION% ...
if not exist "%TIDE_ROOT%\bin" mkdir "%TIDE_ROOT%\bin"
if not exist "%TIDE_ROOT%\bin" goto failed
set "TIDE_LAUNCH="
if not defined TIDE_BUILD_BATCH if "%~1"=="" set "TIDE_LAUNCH=-Desktop -Launch"
set "TIDE_LOG=%TIDE_ROOT%\bin\build-%RANDOM%-%RANDOM%.log"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %TIDE_LAUNCH% %* >"%TIDE_LOG%" 2>&1
set "TIDE_RESULT=%ERRORLEVEL%"
move /y "%TIDE_LOG%" "%TIDE_ROOT%\bin\build.log" >nul
if not "%TIDE_RESULT%"=="0" goto failed
echo 构建成功  潮汐海斗 v%TIDE_VERSION%
type "%TIDE_ROOT%\bin\build.log"
exit /b 0
:failed
echo.
echo 构建未完成。详细原因如下：
if exist "%TIDE_ROOT%\bin\build.log" type "%TIDE_ROOT%\bin\build.log"
echo 日志位置  "%TIDE_ROOT%\bin\build.log"
if not defined TIDE_BUILD_BATCH pause
exit /b 1
