@echo off
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\build.ps1" %*
set "EXITCODE=%ERRORLEVEL%"
if "%~1"=="" (
    set "CMDLINE=%CMDCMDLINE%"
    setlocal EnableDelayedExpansion
    set "CMDLINE=!CMDLINE:"=#!"
    if /i not "!CMDLINE!"=="!CMDLINE:/c ##%~f0# #=!" (
        echo.
        pause
    )
    endlocal
)
exit /b %EXITCODE%
