#!/usr/bin/env bash
# Package the shader project, ship it to the Windows box, and bake the AssetBundle there.
#
# Shaders cannot be compiled at runtime and must come from a bundle built with the game's
# own Unity version, so any change under unity/VDGSBundler/Assets/VDGS/Shaders/ needs this
# before the game sees it. Skipping it leaves the game running old shaders against new C#,
# which fails in whatever way the mismatch happens to produce.
#
# macOS cannot do this: "DXC: can only use DXC to target D3D from the Windows Editor".
#
#   bash tools/bake-shaders.sh
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# shellcheck disable=SC1091
. "$ROOT/tools/_remote.sh"

quiet() { grep -vE "WARNING: |store now, decrypt later|may need to be upgraded|openssh.com/pq" || true; }

REMOTE_GAME=""
if [ -n "${VDGS_GAME:-}" ]; then
  REMOTE_GAME="\$env:VDGS_GAME = '$(printf '%s' "$VDGS_GAME" | sed "s/'/''/g")'; "
fi

echo "== stopping the game (it holds the bundle file) =="
ssh -o BatchMode=yes "$HOST" \
  'if (Get-Process velocidrone -EA SilentlyContinue) { Stop-Process -Name velocidrone -Force; "stopped" } else { "not running" }' \
  2>&1 | quiet

remote_root_mkdir

echo "== packaging =="
TAR="$(mktemp -t vdgs-bundler).tgz"
# build-shaders-win.ps1 untars into %USERPROFILE%\VDGS, so the archive has to carry the project
# directory itself. Packing its *contents* instead fails with "unpack failed: VDGSBundler
# missing" - which reads like a transfer problem rather than a layout one.
tar -czf "$TAR" -C "$ROOT/unity" \
    --exclude='Library' --exclude='Temp' --exclude='Logs' --exclude='obj' \
    VDGSBundler/Assets VDGSBundler/Packages VDGSBundler/ProjectSettings
echo "   $(du -h "$TAR" | cut -f1)"

scp -o BatchMode=yes -q "$TAR" "$HOST:$REMOTE_ROOT/vdgs-bundler.tgz" 2>&1 | quiet
scp -o BatchMode=yes -q "$ROOT/tools/build-shaders-win.ps1" "$HOST:$REMOTE_ROOT/build-shaders-win.ps1" 2>&1 | quiet
rm -f "$TAR"

echo "== baking =="
ssh -o BatchMode=yes "$HOST" \
  "${REMOTE_GAME}powershell -ExecutionPolicy Bypass -File (Join-Path $REMOTE_ROOT_PS 'build-shaders-win.ps1')" \
  2>&1 | quiet | grep -E "\[VDGS\] (built|building)|Shader error|error CS|installed ->|BUNDLE NOT PRODUCED|not found at|unpack failed"

# A bundle under a megabyte means the shaders were baked unsupported: they declare
# #pragma require wavebasic/waveballot and get silently dropped unless the project's
# graphics API is D3D12. The bundle still loads; only shader.isSupported goes false.
echo "== size check =="
ssh -o BatchMode=yes "$HOST" "
  ${REMOTE_GAME}\$game = if (\$env:VDGS_GAME) { \$env:VDGS_GAME } else { Join-Path \$env:USERPROFILE 'Downloads\\Velocidrone Windows Launcher\\app' }
  \$b = Join-Path \$game 'vdgs\\vdgs-shaders'
  if (-not (Test-Path \$b)) { 'MISSING'; exit 1 }
  \$n = (Get-Item \$b).Length
  if (\$n -lt 1000000) { \"SUSPICIOUS: \$n bytes - shaders were probably baked unsupported\" }
  else { \"ok: \$n bytes\" }
" 2>&1 | quiet
