@echo off
rem Runs the engine tests (no NuGet needed) and then the window tests (need the Avalonia packages).
setlocal
cd /d "%~dp0"
dotnet run --project tests\NodeEditor.Tests -c Release
if errorlevel 1 ( echo Engine tests failed. & pause & exit /b 1 )
if exist packages-offline (
  dotnet restore tests\NodeEditor.App.Tests --source packages-offline
) else (
  dotnet restore tests\NodeEditor.App.Tests
)
if not exist screenshots mkdir screenshots
dotnet run --project tests\NodeEditor.App.Tests -c Release --no-restore -- screenshots
pause
