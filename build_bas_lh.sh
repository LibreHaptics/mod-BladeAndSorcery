#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$ROOT_DIR"

echo "=== [1/5] Validating manifest.json and librehaptics-mod.json ==="
VERSION="$(python3 - <<'PY'
import json, sys

with open("manifest.json", "r", encoding="utf-8") as f:
    manifest = json.load(f)

for key in ("Name", "Description", "Author", "ModVersion", "GameVersion"):
    if not manifest.get(key):
        sys.exit(f"ERROR: manifest.json missing required field '{key}'")

if manifest["GameVersion"] != "1.0.0.0":
    sys.exit(f"ERROR: manifest.json GameVersion MUST be exactly '1.0.0.0' (got '{manifest['GameVersion']}')")

with open("librehaptics-mod.json", "r", encoding="utf-8") as f:
    cat = json.load(f)

if cat.get("schemaVersion") != 3:
    sys.exit("ERROR: librehaptics-mod.json schemaVersion must be 3")

standalone = cat.get("targets", {}).get("standalone", {})
if standalone.get("androidPackageName") != "com.Warpfrog.BladeAndSorcery":
    sys.exit("ERROR: standalone androidPackageName mismatch")
if standalone.get("install", {}).get("mode") != "in_game_mod_manager":
    sys.exit("ERROR: standalone install.mode must be 'in_game_mod_manager'")
if not standalone.get("install", {}).get("instructions"):
    sys.exit("ERROR: standalone install.instructions must be non-empty")
if standalone.get("uninstall", {}).get("uninstallApk") is not False:
    sys.exit("ERROR: standalone uninstall.uninstallApk MUST be false for commercial game!")

pcvr = cat.get("targets", {}).get("pcvr", {})
if pcvr.get("detection", {}).get("versionSource") != "version_file":
    sys.exit("ERROR: pcvr detection.versionSource must be 'version_file'")

if cat.get("version") != manifest["ModVersion"]:
    sys.exit(f"ERROR: Version mismatch: manifest.json={manifest['ModVersion']} vs librehaptics-mod.json={cat.get('version')}")

print(manifest["ModVersion"])
PY
)"
echo "Validated metadata for version $VERSION (GameVersion=1.0.0.0, Schema v3 OK)"

echo "=== [2/5] Running unit & UDP loopback tests (no Unity/ThunderRoad required) ==="
dotnet test tests/LibreHapticsBladeAndSorcery.Tests/LibreHapticsBladeAndSorcery.Tests.csproj -c Release -nologo

echo "=== [3/5] Checking local game references in refs/ ==="
if [[ ! -f "refs/ThunderRoad.dll" ]]; then
  echo "ERROR: refs/ThunderRoad.dll not found." >&2
  echo "Place BladeAndSorcery_Data/Managed/*.dll (or generated Nomad stub DLLs) into refs/ and re-run." >&2
  exit 1
fi

echo "=== [4/5] Building Release LibreHapticsBladeAndSorcery.dll ==="
dotnet build src/LibreHapticsBladeAndSorcery/LibreHapticsBladeAndSorcery.csproj -c Release -nologo

BUILT_DLL="src/LibreHapticsBladeAndSorcery/bin/Release/LibreHapticsBladeAndSorcery.dll"
if [[ ! -f "$BUILT_DLL" ]]; then
  echo "ERROR: Built DLL not found at $BUILT_DLL" >&2
  exit 1
fi

echo "=== [5/5] Packaging LibreHaptics-BladeAndSorcery-${VERSION}.zip + .sha256 ==="
DIST_DIR="$ROOT_DIR/dist"
STAGE_DIR="$DIST_DIR/staging/LibreHaptics"
ZIP_NAME="LibreHaptics-BladeAndSorcery-${VERSION}.zip"
ZIP_PATH="$DIST_DIR/$ZIP_NAME"

rm -rf "$DIST_DIR/staging" "$ZIP_PATH" "${ZIP_PATH}.sha256"
mkdir -p "$STAGE_DIR"

cp "$ROOT_DIR/manifest.json" "$STAGE_DIR/manifest.json"
cp "$BUILT_DLL" "$STAGE_DIR/LibreHapticsBladeAndSorcery.dll"

(
  cd "$DIST_DIR/staging"
  zip -q -r "$ZIP_PATH" "LibreHaptics"
)

(
  cd "$DIST_DIR"
  sha256sum "$ZIP_NAME" > "${ZIP_NAME}.sha256"
)

# Strictly verify ZIP contents: ONLY LibreHaptics/manifest.json and LibreHaptics/LibreHapticsBladeAndSorcery.dll
python3 - "$ZIP_PATH" <<'PY'
import sys, zipfile

zip_path = sys.argv[1]
expected = {
    "LibreHaptics/manifest.json",
    "LibreHaptics/LibreHapticsBladeAndSorcery.dll",
}
with zipfile.ZipFile(zip_path, "r") as z:
    files = {n for n in z.namelist() if not n.endswith("/")}
    if files != expected:
        sys.exit(f"ERROR: Unexpected ZIP contents! Expected={sorted(expected)}, Actual={sorted(files)}")
print("Verified ZIP contents:", sorted(files))
PY

echo ""
echo "Build & package complete:"
ls -lh "$ZIP_PATH" "${ZIP_PATH}.sha256"
cat "${ZIP_PATH}.sha256"
