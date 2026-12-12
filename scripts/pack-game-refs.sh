#!/usr/bin/env bash
# Packs the game and Unity DLLs the build needs into one password-encrypted file, for a CI runner that does not
# have the game installed. The DLLs belong to the game's developer and to Unity, so never commit them or the
# unencrypted archive; keep the encrypted file somewhere private and the password in a CI secret.
#
# Usage: scripts/pack-game-refs.sh [--game-dir <folder holding Probably Stolen.exe>] [--out <file>]
#   The password is read from $GAME_REFS_PASSWORD, or asked for when that is empty.
#   Default output: game-refs.tar.gz.enc in the current folder.
# Needs bash, tar and openssl (all three come with Git for Windows, so Git Bash works on Windows).
set -euo pipefail

GAME_DIR="${GAME_DIR:-$HOME/.steam/steam/steamapps/common/Probably Stolen}"
OUT_FILE="game-refs.tar.gz.enc"
while [ $# -gt 0 ]; do
  case "$1" in
    --game-dir) GAME_DIR="$2"; shift 2 ;;
    --out) OUT_FILE="$2"; shift 2 ;;
    -h|--help) sed -n '2,9p' "$0"; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 64 ;;
  esac
done

MANAGED="$GAME_DIR/Probably Stolen_Data/Managed"
[ -f "$MANAGED/Assembly-CSharp.dll" ] || { echo "Cannot find the game's DLLs in: $MANAGED" >&2; exit 1; }

# Everything the two mods and tools/ScanCheck reference, plus what the scanner loads when it runs.
DLLS=(
  Assembly-CSharp Assembly-CSharp-firstpass 0Harmony Newtonsoft.Json DseCecil
  UnityEngine UnityEngine.CoreModule UnityEngine.TextRenderingModule UnityEngine.InputLegacyModule
  UnityEngine.UnityWebRequestModule UnityEngine.UI UnityEngine.UIModule Unity.TextMeshPro
)

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
mkdir -p "$TMP/Probably Stolen_Data/Managed"
for d in "${DLLS[@]}"; do
  [ -f "$MANAGED/$d.dll" ] || { echo "Missing $d.dll in $MANAGED" >&2; exit 1; }
  cp "$MANAGED/$d.dll" "$TMP/Probably Stolen_Data/Managed/"
done
# The scanner checks references against the names of every DLL the game ships, so keep the full name list.
(cd "$MANAGED" && ls -1 ./*.dll | sed 's:^\./::') > "$TMP/managed_names.txt"

if [ -z "${GAME_REFS_PASSWORD:-}" ]; then
  read -r -s -p "Password for the archive: " GAME_REFS_PASSWORD; echo
  read -r -s -p "Same password again: " again; echo
  [ "$GAME_REFS_PASSWORD" = "$again" ] || { echo "The passwords differ." >&2; exit 1; }
fi
[ ${#GAME_REFS_PASSWORD} -ge 16 ] || { echo "Use a password of at least 16 characters." >&2; exit 1; }

tar -C "$TMP" -czf "$TMP/refs.tar.gz" "Probably Stolen_Data" managed_names.txt
GAME_REFS_PASSWORD="$GAME_REFS_PASSWORD" openssl enc -aes-256-cbc -pbkdf2 -iter 200000 -salt \
  -in "$TMP/refs.tar.gz" -out "$OUT_FILE" -pass env:GAME_REFS_PASSWORD
echo "Wrote $OUT_FILE ($(wc -c < "$OUT_FILE") bytes) from game version in $GAME_DIR."
echo "Next: upload it somewhere private and set the GAME_REFS_URL and GAME_REFS_PASSWORD secrets (see README.md)."
