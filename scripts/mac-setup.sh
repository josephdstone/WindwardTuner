#!/usr/bin/env bash
# One-time setup + build for iPhone from a Mac. Run from the repo root: bash scripts/mac-setup.sh
set -euo pipefail
xcodebuild -version >/dev/null || { echo "Install Xcode from the App Store, open it once, accept the licence."; exit 1; }
command -v dotnet >/dev/null || { echo "Install the .NET 8 SDK from https://dotnet.microsoft.com/download/dotnet/8.0"; exit 1; }
dotnet workload install maui-ios maui-maccatalyst
dotnet test tests/WMT.Core.Tests -c Release            # engine, tuning and UI-rendering tests must pass before anything else
dotnet build src/WMT.App -f net8.0-ios -c Debug -p:RuntimeIdentifier=iossimulator-arm64 -p:EnableCodeSigning=false
echo "Compile OK. Now: plug in the iPhone, enable Developer Mode (Settings > Privacy & Security), sign in to Xcode with your Apple ID"
echo "(Xcode > Settings > Accounts), then run:  bash scripts/mac-run-on-iphone.sh"
