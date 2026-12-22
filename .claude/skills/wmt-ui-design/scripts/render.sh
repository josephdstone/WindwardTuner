#!/usr/bin/env bash
# Renders the dashboard to PNGs in ./preview for visual review.
set -euo pipefail
cd "$(dirname "$0")/../../../.."
dotnet run --project tools/WMT.Preview -- "$PWD/preview"
dotnet run --project src/WMT.Cluster -c Release -- --preview "$PWD/preview"
ls -1 preview/*.png
