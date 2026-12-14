@echo off
chcp 65001 >nul
rem Strikes and weapons page of SwordShield: http://127.0.0.1:8765 . Close this window to stop it.
python "%~dp0serve.py" --open
pause
