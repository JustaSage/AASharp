@echo off
@rem SPDX-License-Identifier: CC0-1.0
setlocal DisableDelayedExpansion
where.exe py.exe >nul 2>nul
if errorlevel 1 goto python
py -3 -B "%~dp0maa-arknights-assistant\scripts\maa_agent.py" %*
exit /b %errorlevel%
:python
python -B "%~dp0maa-arknights-assistant\scripts\maa_agent.py" %*
exit /b %errorlevel%
