#!/usr/bin/env bash
# Launch Windward Cluster on a Raspberry Pi (or any Linux box).
# Usage:
#   bash scripts/pi-run.sh              # X11 / Wayland desktop if DISPLAY/WAYLAND_DISPLAY is set, else DRM
#   bash scripts/pi-run.sh --drm        # force DRM/KMS kiosk (/dev/dri/card0)
#   bash scripts/pi-run.sh --fbdev      # legacy framebuffer
#   bash scripts/pi-run.sh --desktop    # force windowed desktop
set -euo pipefail
cd "$(dirname "$0")/.."

MODE="auto"
CARD=""
for a in "$@"; do
  case "$a" in
    --drm) MODE="drm" ;;
    --fbdev) MODE="fbdev" ;;
    --desktop) MODE="desktop" ;;
    --card=*) CARD="${a#--card=}" ;;
  esac
done

if [[ "$MODE" == "auto" ]]; then
  if [[ -n "${DISPLAY:-}" || -n "${WAYLAND_DISPLAY:-}" ]]; then MODE="desktop"; else MODE="drm"; fi
fi

APP=(dotnet run --project src/WMT.Cluster -c Release --)
if [[ -x ./WMT.Cluster ]]; then APP=(./WMT.Cluster); fi
if [[ -x ./publish/pi-linux-arm64/WMT.Cluster ]]; then APP=(./publish/pi-linux-arm64/WMT.Cluster); fi

case "$MODE" in
  drm)
    echo "Starting DRM/KMS kiosk${CARD:+ on $CARD}"
    if [[ -n "$CARD" ]]; then exec "${APP[@]}" --drm --card "$CARD"; else exec "${APP[@]}" --drm; fi
    ;;
  fbdev)
    echo "Starting legacy framebuffer"
    exec "${APP[@]}" --fbdev
    ;;
  *)
    echo "Starting desktop window (X11/Wayland)"
    exec "${APP[@]}"
    ;;
esac
