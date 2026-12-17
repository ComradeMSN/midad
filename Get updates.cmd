@echo off
rem Gets the changes made in the cloud (GitHub) into this folder.
cd /d "%~dp0"
git pull --ff-only
pause
