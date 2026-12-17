@echo off
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
if errorlevel 1 (
  echo.
  echo Installation failed with exit code %errorlevel%.
  pause
  exit /b %errorlevel%
)
echo.
echo Installation complete.
pause
