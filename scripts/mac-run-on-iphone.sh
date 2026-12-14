#!/usr/bin/env bash
# Installs on a plugged-in iPhone. Needs an Apple ID signed into Xcode (free is fine; expires after 7 days).
set -euo pipefail
xcrun devicectl list devices
read -rp "Device UDID (from the list above): " UDID
dotnet build src/WMT.App -f net8.0-ios -c Debug -p:RuntimeIdentifier=ios-arm64 \
  -p:ApplicationId="${WMT_BUNDLE_ID:-com.CHANGEME.windwardtuner}" -t:Run -p:_DeviceName="$UDID"
