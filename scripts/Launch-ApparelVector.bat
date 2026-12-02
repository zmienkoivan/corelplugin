@echo off
setlocal
set "APPAREL_LAUNCH_ROOT=%~dp0"
set "PYTHONPATH=%APPAREL_LAUNCH_ROOT%app;%APPAREL_LAUNCH_ROOT%;%PYTHONPATH%"
if exist "%APPAREL_LAUNCH_ROOT%runtime\pythonw.exe" (
    start "" "%APPAREL_LAUNCH_ROOT%runtime\pythonw.exe" -B -m apparel_vector.launcher
    exit /b 0
)
if exist "%APPAREL_LAUNCH_ROOT%runtime\python.exe" (
    "%APPAREL_LAUNCH_ROOT%runtime\python.exe" -B -m apparel_vector.launcher
    exit /b
)
where py >nul 2>nul
if not errorlevel 1 (
    py -3 -B -m apparel_vector.launcher
    exit /b
)
python -B -m apparel_vector.launcher
if errorlevel 1 pause
endlocal
