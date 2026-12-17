@echo off
rem Builds Midad (only if something changed), starts it on its own and closes this window.
cd /d "%~dp0Midad.App"
dotnet build -c Release -v q -nologo > "%TEMP%\midad-build.log" 2>&1
if errorlevel 1 (
  type "%TEMP%\midad-build.log"
  pause
  exit /b 1
)
start "" "%~dp0Midad.App\bin\Release\net11.0\Midad.exe"
exit
