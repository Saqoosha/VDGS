#!/usr/bin/env bash
# Build the distributable zip.
#
# The shader bundle can only be produced by Unity 6000.3.26f1 on Windows, so it
# is shipped prebuilt - requiring every user to install Unity would be absurd.
# It is fetched from the Windows box unless one is already staged locally.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# shellcheck disable=SC1091
. "$ROOT/tools/_remote.sh"
# shellcheck disable=SC1091
. "$ROOT/tools/_bundle.sh"

VERSION="$(grep -oE '<Version>[^<]+' "$ROOT/src/VDGS/VDGS.csproj" | head -1 | cut -d'>' -f2)"
OUT="$ROOT/build/dist/VDGS-$VERSION"
ZIP="$ROOT/build/dist/VDGS-$VERSION.zip"

echo "== building plugin =="
dotnet build "$ROOT/src/VDGS/VDGS.csproj" -c Release | tail -3

echo "== staging shader bundle =="
BUNDLE="$ROOT/dist/payload/vdgs/vdgs-shaders"
if [ ! -f "$BUNDLE" ]; then
  echo "   not staged locally, pulling from $HOST"
  mkdir -p "$(dirname "$BUNDLE")"
  # Home-relative: OpenSSH on Windows maps this under %USERPROFILE%.
  scp -o BatchMode=yes -q "$HOST:$REMOTE_ROOT/vdgs-bundles/vdgs-shaders" "$BUNDLE" 2>/dev/null || \
    scp -o BatchMode=yes -q "$HOST:$REMOTE_ROOT/vdgs-shaders" "$BUNDLE" 2>/dev/null || true
  if [ ! -f "$BUNDLE" ]; then
    echo "ERROR: could not pull vdgs-shaders from $HOST (tried ~/$REMOTE_ROOT/vdgs-shaders and ~/$REMOTE_ROOT/vdgs-bundles/vdgs-shaders)." >&2
    echo "       Bake it first (bash tools/bake-shaders.sh) or copy it into dist/payload/vdgs/." >&2
    exit 1
  fi
fi

check_bundle "$BUNDLE" || { rm -f "$BUNDLE"; echo "       Dropped the staged copy; the next run pulls a new one." >&2; exit 1; }

echo "== assembling =="
rm -rf "$OUT" "$ZIP"
mkdir -p "$OUT/plugins" "$OUT/vdgs"

cp "$ROOT/src/VDGS/bin/Release/VDGS.dll" "$OUT/plugins/"
cp "$BUNDLE"                             "$OUT/vdgs/"
cp "$ROOT/dist/install.ps1"              "$OUT/"
cp "$ROOT/dist/README.txt"               "$OUT/"
cp "$ROOT/dist/THIRD-PARTY-NOTICES.md"   "$OUT/"

echo "== zipping =="
(cd "$(dirname "$OUT")" && zip -qr "$(basename "$ZIP")" "$(basename "$OUT")")

echo
echo "$ZIP"
ls -la "$ZIP"
echo
unzip -l "$ZIP"
