#!/usr/bin/env bash
# Builds a self-contained Benson for Linux into linux/dist/Benson-<rid>/.
#   ./scripts/build.sh [linux-x64|linux-arm64] [--skip-tests]
# The version comes from GITHUB_REF_NAME when it is a v* tag (as in the release workflow),
# otherwise from the project file.
set -euo pipefail

RID="${1:-linux-x64}"
SKIP_TESTS="${2:-}"
case "$RID" in
  linux-x64|linux-arm64) ;;
  *) echo "Unknown runtime: $RID (use linux-x64 or linux-arm64)" >&2; exit 2 ;;
esac

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

if [ "$SKIP_TESTS" != "--skip-tests" ]; then
  dotnet test src/Benson.Linux.Tests/Benson.Linux.Tests.csproj -c Release --nologo
fi

VERSION_ARGS=()
if [[ "${GITHUB_REF_NAME:-}" =~ ^v([0-9]+\.[0-9]+(\.[0-9]+)?)$ ]]; then
  VERSION_ARGS+=("-p:Version=${BASH_REMATCH[1]}")
fi

# TinyASR understands the languages picked in Settings (Benson.Core/Audio/TinySpeech.cs). It is the only part that needs
# Rust: without it Benson is built without that setting, but never released that way.
TINYASR="$ROOT/../third_party/tinyasr"
TINYASR_OUT="$TINYASR/target/benson/$RID"
rm -rf "$TINYASR_OUT"
case "$RID" in
  linux-x64) RUST_TARGET=x86_64-unknown-linux-gnu; RUST_LINKER=x86_64-linux-gnu-gcc ;;
  linux-arm64) RUST_TARGET=aarch64-unknown-linux-gnu; RUST_LINKER=aarch64-linux-gnu-gcc ;;
esac
[ "$(uname -m)" = "${RUST_TARGET%%-*}" ] && RUST_LINKER=cc
if command -v cargo >/dev/null && command -v "$RUST_LINKER" >/dev/null; then
  command -v rustup >/dev/null && rustup target add "$RUST_TARGET" >/dev/null 2>&1 || true
  (cd "$TINYASR" && RUSTFLAGS="--remap-path-prefix=$(cd "$ROOT/.." && pwd)=benson --remap-path-prefix=$HOME=home -C strip=symbols -C linker=$RUST_LINKER" \
    cargo rustc --release --locked --features c-api --lib --crate-type cdylib --target "$RUST_TARGET")
  mkdir -p "$TINYASR_OUT"
  cp "$TINYASR/target/$RUST_TARGET/release/libtinyasr.so" "$TINYASR_OUT/"
elif [[ "${GITHUB_REF_NAME:-}" == v[0-9]* ]]; then
  echo "A release needs Rust and $RUST_LINKER for third_party/tinyasr." >&2
  exit 1
else
  echo "No Rust or no $RUST_LINKER here, so the setting \"Language you speak\" is left out." >&2
fi

OUT="$ROOT/dist/Benson-$RID"
rm -rf "$OUT"
dotnet publish src/Benson.Linux/Benson.Linux.csproj \
  -c Release \
  -r "$RID" \
  --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=false \
  -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none \
  -p:DebugSymbols=false \
  ${VERSION_ARGS[@]+"${VERSION_ARGS[@]}"} \
  -o "$OUT" \
  --nologo

cp "$ROOT/scripts/install.sh" "$OUT/install.sh"
chmod +x "$OUT/Benson" "$OUT/install.sh"
echo "Built: $OUT/Benson"
du -sh "$OUT"
