@echo off
setlocal
pushd "%~dp0.." || exit /b 1
set "TIDE_BUILD_BATCH=1"
call scripts\build.cmd
if errorlevel 1 goto failed
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\sign.ps1
if errorlevel 1 goto failed
python scripts\release.py --notes-file RELEASE-NOTES.md --publish
if errorlevel 1 goto failed
popd
echo Release published.
pause
exit /b 0
:failed
popd
echo Publishing stopped. Check the message above.
pause
exit /b 1
