@echo off
set "EXE=%ProgramFiles%\OmenKey\OmenKey.exe"
if not exist "%EXE%" set "EXE=%~dp0OmenKey.exe"
"%EXE%" uninstall
timeout /t 3 >nul
