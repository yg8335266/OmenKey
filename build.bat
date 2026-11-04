@echo off
setlocal
set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [ERROR] csc.exe not found: %CSC%
  pause
  exit /b 1
)
"%CSC%" /nologo /target:exe /optimize+ /codepage:65001 /r:System.Management.dll /out:"%~dp0OmenKey.exe" "%~dp0OmenKey.cs"
if errorlevel 1 (
  echo.
  echo [FAILED] compile error, see messages above.
  echo Tip: if it says the file is in use, run stop.bat first.
  pause
  exit /b 1
)
echo.
echo [OK] built: %~dp0OmenKey.exe
echo.
echo Now double-click OmenKey.exe to start (UAC prompt appears, it installs to Program Files and registers autostart).
pause
