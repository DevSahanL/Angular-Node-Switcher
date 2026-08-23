@echo off
rem Puts an Angular / Node Switcher shortcut on the desktop. No admin rights needed.

set "TARGET=%~dp0AngularNodeSwitcher.exe"
set "LINK=%USERPROFILE%\Desktop\Angular Node Switcher.lnk"

if not exist "%TARGET%" (
    echo Could not find AngularNodeSwitcher.exe next to this script.
    pause
    exit /b 1
)

powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$s = (New-Object -ComObject WScript.Shell).CreateShortcut('%LINK%');" ^
  "$s.TargetPath = '%TARGET%';" ^
  "$s.WorkingDirectory = '%~dp0';" ^
  "$s.Description = 'Run each Angular project with its own Node version';" ^
  "$s.Save()"

if exist "%LINK%" (
    echo Done - "Angular Node Switcher" is on your desktop.
) else (
    echo Could not create the shortcut.
)
pause
