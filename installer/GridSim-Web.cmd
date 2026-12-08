@echo off
rem GridSim Web, started on demand from the Start menu. Not a service, not started at sign-in, no firewall rule.
rem It listens on this computer only (127.0.0.1) and opens the browser. Close this window to stop it.
rem Set GRIDSIM_WEB_PORT before starting to use another port (default 5180, the same as the development profile).
setlocal
title GridSim Web (127.0.0.1 only)

if not defined GRIDSIM_WEB_PORT set "GRIDSIM_WEB_PORT=5180"
rem Always loopback: any ASPNETCORE_URLS already set in the user's environment is replaced for this run.
set "ASPNETCORE_URLS=http://127.0.0.1:%GRIDSIM_WEB_PORT%"
rem The web app's own defaults apply (the installer does not change its replay-only setting).

cd /d "%~dp0web"
if errorlevel 1 goto nofolder

echo GridSim Web is starting at http://127.0.0.1:%GRIDSIM_WEB_PORT%/  (this computer only)
echo Close this window to stop it.
start "" /b cmd /c "ping -n 5 127.0.0.1 >nul & start http://127.0.0.1:%GRIDSIM_WEB_PORT%/"

"%~dp0web\GridSim.Web.exe"
echo.
echo GridSim Web stopped (exit code %errorlevel%).
pause
exit /b 0

:nofolder
echo GridSim Web folder not found next to this file.
pause
exit /b 1
