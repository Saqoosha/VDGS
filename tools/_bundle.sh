# Shared shader-bundle check. Source it, then: check_bundle <file> [min bytes]
# Default minimum is for D3D12 (about 1.95 MB); the Metal bundle is about 746 KB.
#
# A bundle from another Unity loads nothing in the game, and one baked without the right
# graphics API loads with every shader unsupported. Neither prints an error there.
check_bundle() {
  local unity bytes min="${2:-1000000}"
  unity="$(head -c 64 "$1" | LC_ALL=C grep -aoE '[0-9]{4}\.[0-9]+\.[0-9]+[abf][0-9]+' | head -1 || true)"
  case "$unity" in
    6000.3.*) ;;
    *) echo "ERROR: $1 was baked with Unity ${unity:-unknown}, not 6000.3. Re-bake it." >&2; return 1 ;;
  esac
  bytes=$(wc -c < "$1" | tr -d ' ')
  if [ "$bytes" -lt "$min" ]; then
    echo "ERROR: $1 is only $bytes bytes - it baked as unsupported, or is the Metal bundle. Re-bake it." >&2
    return 1
  fi
  echo "   bundle ok: Unity $unity, $bytes bytes"
}
