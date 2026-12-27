@echo off
setlocal
set "launcher=py.exe"
if exist "%SystemRoot%\py.exe" set "launcher=%SystemRoot%\py.exe"
"%launcher%" -3 "%~dp0record_window.py" %*
set "record_result=%errorlevel%"
if "%~1"=="" pause
exit /b %record_result%
