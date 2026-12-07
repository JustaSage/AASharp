@echo off
@rem SPDX-License-Identifier: CC0-1.0
setlocal DisableDelayedExpansion
if not exist "%~dp0dist\win-x64\aa#.exe" (
    echo Build the Windows AA# executable first. See README.md. 1>&2
    exit /b 1
)
"%~dp0dist\win-x64\aa#.exe" %*
exit /b %errorlevel%
