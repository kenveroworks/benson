#!/bin/bash
set -euo pipefail
umask 077

: "${BENSON_SIGN_IDENTITY:?Set BENSON_SIGN_IDENTITY to your Apple Development or Developer ID signing identity}"
source_app=/Applications/Helium.app
support="$HOME/Library/Application Support/Benson"
destination="$support/Benson Browser.app"
worker_id=com.kenveroworks.benson.browser

/usr/bin/codesign --verify --deep --strict \
    -R '=identifier "net.imput.helium" and anchor apple generic and certificate leaf[subject.OU] = "S4Q33XPHB4"' \
    "$source_app"
if /usr/bin/pgrep -f -q '/Benson Browser\.app/Contents/MacOS/Helium --headless'; then
    echo "Quit Benson before updating its background browser." >&2
    exit 1
fi

mkdir -p "$support"
scratch=$(mktemp -d "$support/.browser-XXXXXXXX")
trap 'rm -rf "$scratch"' EXIT
app="$scratch/Benson Browser.app"
plist="$app/Contents/Info.plist"
ditto "$source_app" "$app"

plutil -replace CFBundleIdentifier -string "$worker_id" "$plist"
plutil -replace CFBundleName -string "Benson Browser" "$plist"
plutil -replace CFBundleDisplayName -string "Benson Browser" "$plist"
/usr/libexec/PlistBuddy -c 'Add :LSBackgroundOnly bool true' "$plist"
plutil -replace SUEnableAutomaticChecks -bool NO "$plist"
plutil -replace SUAutomaticallyUpdate -bool NO "$plist"
for key in CFBundleDocumentTypes CFBundleURLTypes LSHasLocalizedDisplayName; do
    if plutil -extract "$key" xml1 -o /dev/null "$plist" 2>/dev/null; then
        plutil -remove "$key" "$plist"
    fi
done

# Helium uses a fixed Keychain service name regardless of the bundle ID and profile.
# Give the worker its own Keychain item before signing the copy. Never authorize the
# worker to read regular Helium's encryption key.
framework="$app/Contents/Frameworks/Helium Framework.framework/Versions/Current/Helium Framework"
python3 - "$framework" <<'PY'
import mmap
import sys

original = b"Helium Storage Key\0"
isolated = b"Benson Storage Key\0"
with open(sys.argv[1], "r+b") as executable, mmap.mmap(executable.fileno(), 0) as binary:
    offset = binary.find(original)
    if offset < 0 or binary.find(original, offset + 1) >= 0:
        sys.exit("This Helium build does not have a supported Keychain service name.")
    binary[offset:offset + len(original)] = isolated
PY

# Preserve JIT where the signed original used it. Leave library validation and Hardened Runtime on.
sign=(/usr/bin/codesign --force --options runtime --sign "$BENSON_SIGN_IDENTITY")
printf '%s\n' '<?xml version="1.0" encoding="UTF-8"?><plist version="1.0"><dict><key>com.apple.security.cs.allow-jit</key><true/></dict></plist>' > "$scratch/jit.plist"
find "$app/Contents/Frameworks" -depth \( \
    -type f \( -name '*.dylib' -o -name '*.so' \) -o \
    -type d \( -name '*.app' -o -name '*.xpc' -o -name '*.framework' \) \
    \) -print0 | while IFS= read -r -d '' item; do
        original="$source_app${item#"$app"}"
        /usr/bin/codesign -d --entitlements :- "$original" > "$scratch/original.plist" 2>/dev/null
        if [[ $(plutil -extract 'com\.apple\.security\.cs\.allow-jit' raw -o - "$scratch/original.plist" 2>/dev/null || true) = true ]]; then
            "${sign[@]}" --entitlements "$scratch/jit.plist" "$item"
        else
            "${sign[@]}" "$item"
        fi
    done
"${sign[@]}" "$app"
/usr/bin/codesign --verify --deep --strict "$app"

if [[ -e "$destination" ]]; then
    [[ $(plutil -extract CFBundleIdentifier raw "$destination/Contents/Info.plist") = "$worker_id" ]]
    mv "$destination" "$scratch/previous.app"
fi
if ! mv "$app" "$destination"; then
    if [[ -d "$scratch/previous.app" ]]; then
        mv "$scratch/previous.app" "$destination" || trap - EXIT
    fi
    exit 1
fi
printf 'Prepared %s\n' "$destination"
