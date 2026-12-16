@echo off
rem Builds and publishes a folder you can copy anywhere: dist\NodeEditor.App.exe
rem Needs the .NET 8 SDK. The computer that runs the published folder needs the .NET 8 Desktop Runtime.
setlocal
cd /d "%~dp0"
if exist packages-offline (
  dotnet restore src\NodeEditor.App --source packages-offline
) else (
  dotnet restore src\NodeEditor.App
)
if errorlevel 1 ( echo Restoring the packages failed. & pause & exit /b 1 )
dotnet publish src\NodeEditor.App -c Release --no-restore -o dist
if errorlevel 1 ( echo Build failed. See the messages above. & pause & exit /b 1 )
echo.
echo Done. Start dist\NodeEditor.App.exe
echo Put ffmpeg.exe, ffprobe.exe and ffplay.exe in the dist folder, or choose ffmpeg in Settings, or add FFmpeg to PATH.
pause
