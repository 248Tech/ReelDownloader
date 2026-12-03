@echo off
:: Quick launcher — drag a Facebook Reel URL onto this file, or run from terminal:
::   reel "https://www.facebook.com/reel/..." [-r] [-c]
powershell.exe -ExecutionPolicy Bypass -NoProfile -File "%~dp0ReelDownloader.ps1" %*
pause
