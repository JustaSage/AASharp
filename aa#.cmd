@echo off
@rem SPDX-License-Identifier: CC0-1.0
setlocal DisableDelayedExpansion
set "arch=win-x64"
if /I "%PROCESSOR_ARCHITECTURE%"=="ARM64" set "arch=win-arm64"
if /I "%PROCESSOR_ARCHITEW6432%"=="ARM64" set "arch=win-arm64"
if not exist "%~dp0dist\%arch%\aa#.exe" (
    echo Build the Windows AA# executable first. See BUILDING.md. 1>&2
    exit /b 1
)
"%~dp0dist\%arch%\aa#.exe" %*
exit /b %errorlevel%
