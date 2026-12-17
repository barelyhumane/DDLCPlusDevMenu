@echo off
setlocal EnableExtensions
title DDLC+ Dev Menu Installer

set "EXE=Doki Doki Literature Club Plus.exe"
set "SRC=%~dp0"
if not exist "%SRC%DDLCPlusDevMenu.dll" if exist "%~dp0bin\DDLCPlusDevMenu.dll" set "SRC=%~dp0bin\"

if not exist "%SRC%DDLCPlusLoader.exe" goto :missing_files
if not exist "%SRC%DDLCPlusBootstrap.dll" goto :missing_files
if not exist "%SRC%DDLCPlusDevMenu.dll" goto :missing_files

tasklist /FI "IMAGENAME eq %EXE%" 2>nul | find /I "%EXE%" >nul
if not errorlevel 1 goto :game_running

set "GAME_DIR=%~1"
if defined GAME_DIR goto :check_dir

call :try_dir "C:\Program Files (x86)\Steam\steamapps\common\Doki Doki Literature Club Plus"
if defined GAME_DIR goto :check_dir

for %%D in (C D E F G H I J K L M N O P Q R S T U V W X Y Z) do (
    if not defined GAME_DIR call :try_dir "%%D:\SteamLibrary\steamapps\common\Doki Doki Literature Club Plus"
    if not defined GAME_DIR call :try_dir "%%D:\Steam\steamapps\common\Doki Doki Literature Club Plus"
    if not defined GAME_DIR call :try_dir "%%D:\Games\Steam\steamapps\common\Doki Doki Literature Club Plus"
)
if defined GAME_DIR goto :check_dir

:ask_dir
echo Could not find Doki Doki Literature Club Plus automatically.
echo Drag your DDLC+ folder into this window (or paste the path) and press Enter:
set /p "GAME_DIR=> "
if not defined GAME_DIR goto :ask_dir
set "GAME_DIR=%GAME_DIR:"=%"

:check_dir
if "%GAME_DIR:~-1%"=="\" set "GAME_DIR=%GAME_DIR:~0,-1%"
set "MANAGED=%GAME_DIR%\Doki Doki Literature Club Plus_Data\Managed"
if not exist "%GAME_DIR%\%EXE%" goto :bad_dir
if not exist "%MANAGED%" goto :bad_dir

copy /y "%SRC%DDLCPlusLoader.exe" "%GAME_DIR%\DDLCPlusLoader.exe" >nul 2>&1
if errorlevel 1 goto :need_admin
copy /y "%SRC%DDLCPlusBootstrap.dll" "%GAME_DIR%\DDLCPlusBootstrap.dll" >nul 2>&1
if errorlevel 1 goto :need_admin
copy /y "%SRC%DDLCPlusDevMenu.dll" "%MANAGED%\DDLCPlusDevMenu.dll" >nul 2>&1
if errorlevel 1 goto :need_admin

echo.
echo Installed DDLC+ Dev Menu into:
echo   %GAME_DIR%
echo.
echo To play:
echo   1. Run DDLCPlusLoader.exe in your DDLC+ folder.
echo   2. Press F8 in-game to open or hide the menu.
echo.
pause
exit /b 0

:try_dir
if exist "%~1\%EXE%" set "GAME_DIR=%~1"
exit /b 0

:need_admin
net session >nul 2>&1
if not errorlevel 1 goto :copy_failed
echo Requesting administrator permission to copy into the Steam folder...
powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -ArgumentList '\"%GAME_DIR%\"' -Verb RunAs"
exit /b 0

:bad_dir
echo.
echo Could not find "%EXE%" in:
echo   %GAME_DIR%
echo.
set "GAME_DIR="
goto :ask_dir

:game_running
echo.
echo Doki Doki Literature Club Plus is currently running.
echo Close the game first, then run install.bat again.
echo.
pause
exit /b 1

:missing_files
echo.
echo Missing one or more required files next to install.bat:
echo   - DDLCPlusLoader.exe
echo   - DDLCPlusBootstrap.dll
echo   - DDLCPlusDevMenu.dll
echo.
pause
exit /b 1

:copy_failed
echo.
echo Failed to copy files into:
echo   %GAME_DIR%
echo Make sure DDLC+ is closed and your antivirus is not blocking the folder.
echo.
pause
exit /b 1
