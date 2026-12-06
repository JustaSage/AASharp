@echo off
setlocal
set "GUI=%~f1"
if not defined GUI set "GUI=%~dp0MAA.exe"
if not exist "%GUI%" set "GUI=%~dp0..\..\..\MAA.exe"
if not exist "%GUI%" (
 echo Drag the official MAA.exe onto this script, or pass its full path.
 pause
 exit /b 1
)
for %%F in ("%GUI%") do (
 if /I not "%%~nxF"=="MAA.exe" exit /b 2
 set "GUI_DIR=%%~dpF"
)
if not exist "%GUI_DIR%MAA.dll" exit /b 3
if not exist "%~dp0MaaGuiBridge.dll" exit /b 4
set "MAA_GUI_BRIDGE=1"
set "MAA_OLD_HOOKS=%DOTNET_STARTUP_HOOKS%"
set "DOTNET_STARTUP_HOOKS=%~dp0MaaGuiBridge.dll"
if defined MAA_OLD_HOOKS set "DOTNET_STARTUP_HOOKS=%DOTNET_STARTUP_HOOKS%;%MAA_OLD_HOOKS%"
start "" /D "%GUI_DIR%" "%GUI%"
