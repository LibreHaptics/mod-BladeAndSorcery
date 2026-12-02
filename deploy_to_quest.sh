#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$ROOT_DIR"

PKG="com.Warpfrog.BladeAndSorcery"
REMOTE_MOD_DIR="/sdcard/Android/data/${PKG}/files/Mods/LibreHaptics"
STAGE_DIR="$ROOT_DIR/dist/staging/LibreHaptics"

if [[ "${1:-}" == "--rebuild" || ! -f "$STAGE_DIR/LibreHapticsBladeAndSorcery.dll" ]]; then
  ./build_bas_lh.sh
fi

echo "=== Checking connected Quest device ==="
if ! adb get-state >/dev/null 2>&1; then
  echo "ERROR: No ADB device connected. Connect Meta Quest via USB with USB Debugging enabled." >&2
  exit 1
fi

if ! adb shell pm path "${PKG}" 2>/dev/null | grep -q "package:"; then
  echo "ERROR: ${PKG} (Blade & Sorcery: Nomad) is not installed on the connected Quest." >&2
  exit 1
fi

echo "=== Pushing LibreHaptics mod to ${REMOTE_MOD_DIR} ==="
adb shell "mkdir -p '${REMOTE_MOD_DIR}'"
adb push "$STAGE_DIR/manifest.json" "${REMOTE_MOD_DIR}/manifest.json"
adb push "$STAGE_DIR/LibreHapticsBladeAndSorcery.dll" "${REMOTE_MOD_DIR}/LibreHapticsBladeAndSorcery.dll"

echo ""
echo "=== Deployed files on Quest ==="
adb shell "ls -lh '${REMOTE_MOD_DIR}'"

echo ""
echo "Next steps to verify on Meta Quest:"
echo "  1. Start LibreHaptics Player Lite and connect your haptic vest/arms."
echo "  2. Launch Blade & Sorcery: Nomad and press Play (ThunderScript loads after Main Menu -> Play)."
echo "  3. Watch Unity logs:"
echo "       adb logcat -s Unity | grep -i LibreHaptics"
echo "  4. Open the VR Book -> Mods -> LibreHaptics -> 'Send Test Pulse' to verify transport & vest response."
