@echo off
rem Argumentos utiles: -SkipUpload (solo compilar), -SkipTests, -ReleaseType Patch, Minor o Major, -Version 1.2.3
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0publicar_app_mikroadmin.ps1" %*
pause
