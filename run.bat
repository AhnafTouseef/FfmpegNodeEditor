@echo off
rem Starts FFmpeg Node Editor. Needs the .NET 8 SDK (https://dotnet.microsoft.com/download/dotnet/8.0).
rem The first run downloads the Avalonia packages. If you have them in a folder, put it next to this file as "packages-offline".
setlocal
cd /d "%~dp0"
if exist packages-offline (
  dotnet restore src\NodeEditor.App --source packages-offline
) else (
  dotnet restore src\NodeEditor.App
)
if errorlevel 1 ( echo Restoring the packages failed. & pause & exit /b 1 )
dotnet run --project src\NodeEditor.App -c Release --no-restore
if errorlevel 1 pause
