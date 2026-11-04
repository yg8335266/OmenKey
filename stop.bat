@echo off
set "EXE=%ProgramFiles%\OmenKey\OmenKey.exe"
if not exist "%EXE%" set "EXE=%~dp0OmenKey.exe"
"%EXE%" stop
timeout /t 2 >nul
