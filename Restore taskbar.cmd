@echo off
rem Puts the Windows taskbar back if DeskDock was killed or crashed while it was hidden.
"%~dp0DeskDock.exe" --quit
timeout /t 2 /nobreak >nul
"%~dp0DeskDock.exe" --restore
