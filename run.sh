#!/usr/bin/env sh
# Starts FFmpeg Node Editor (Linux / macOS). Needs the .NET 8 SDK.
cd "$(dirname "$0")" || exit 1
if [ -d packages-offline ]; then dotnet restore src/NodeEditor.App --source packages-offline; else dotnet restore src/NodeEditor.App; fi || exit 1
exec dotnet run --project src/NodeEditor.App -c Release --no-restore
