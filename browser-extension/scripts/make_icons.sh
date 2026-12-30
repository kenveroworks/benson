#!/bin/zsh
# Makes the extension's toolbar and store icons from Benson's app icon (Resources/AppIcon.icns).
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="${ROOT}/browser-extension/extension/icons"
SOURCE="${ROOT}/Resources/AppIcon.icns"
mkdir -p "${OUT}"

WORK="$(mktemp -d "${TMPDIR:-/tmp}/benson-icons.XXXXXX")"
trap 'rm -rf "${WORK}"' EXIT
iconutil -c iconset "${SOURCE}" -o "${WORK}/app.iconset"

cp "${WORK}/app.iconset/icon_128x128.png" "${OUT}/icon128.png"
sips -z 48 48 "${WORK}/app.iconset/icon_256x256.png" --out "${OUT}/icon48.png" > /dev/null
cp "${WORK}/app.iconset/icon_16x16@2x.png" "${OUT}/icon32.png"
sips -z 16 16 "${OUT}/icon32.png" --out "${OUT}/icon16.png" > /dev/null
echo "Icons written to ${OUT}"
