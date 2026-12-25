@echo off
rem KnA hardware check: double click it, or drop one or more films on it to try them too. The report stays in this folder.
chcp 65001 >nul
title KnA
cd /d "%~dp0"
start "" /wait /b "%~dp0KnA.exe" --check-hardware --report "%~dp0." %*
echo.
pause
