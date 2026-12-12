#!/usr/bin/env bash
# For CI: puts the game DLLs the build needs into a folder laid out like the game install, and prints that
# folder's path on the last line. Sources, first match wins:
#   1. $GAME_DIR, when it already holds the game (a self-hosted runner with the game installed).
#   2. $GAME_REFS_URL: a file made by scripts/pack-game-refs.sh, downloaded and decrypted with $GAME_REFS_PASSWORD.
#      $GAME_REFS_AUTH, when set, is sent as the Authorization header ("token <t>", "Bearer <t>" or a bare token).
#      For a file in a private GitHub repo use https://api.github.com/repos/OWNER/REPO/contents/PATH.
#   3. $GAME_REFS_FILE: the same encrypted file at a local path.
# Usage: scripts/fetch-game-refs.sh [<target folder>]   (default: .gameref in the current folder)
set -euo pipefail

TARGET="${1:-$PWD/.gameref}"

if [ -n "${GAME_DIR:-}" ]; then
  if [ -f "$GAME_DIR/Probably Stolen_Data/Managed/Assembly-CSharp.dll" ]; then
    echo "Using the installed game at $GAME_DIR" >&2
    echo "$GAME_DIR"
    exit 0
  fi
  echo "GAME_DIR is set to '$GAME_DIR', but that folder has no Probably Stolen_Data/Managed/Assembly-CSharp.dll. Trying the encrypted file instead." >&2
fi

missing=()
[ -n "${GAME_REFS_URL:-}" ] || [ -n "${GAME_REFS_FILE:-}" ] || missing+=("GAME_REFS_URL")
[ -n "${GAME_REFS_PASSWORD:-}" ] || missing+=("GAME_REFS_PASSWORD")
if [ ${#missing[@]} -gt 0 ]; then
  echo "No game DLLs. Missing secret(s): ${missing[*]}." >&2
  echo "Add them under Settings > Secrets and variables > Actions (GAME_REFS_AUTH too if the file needs a token), then re-run the job. See README.md." >&2
  exit 1
fi

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
ENC="$TMP/refs.enc"
if [ -n "${GAME_REFS_URL:-}" ]; then
  headers=()
  if [ -n "${GAME_REFS_AUTH:-}" ]; then
    # Accepts "token <t>", "Bearer <t>" or a bare token.
    case "$GAME_REFS_AUTH" in
      *" "*) headers+=(-H "Authorization: $GAME_REFS_AUTH") ;;
      *) headers+=(-H "Authorization: Bearer $GAME_REFS_AUTH") ;;
    esac
  fi
  case "$GAME_REFS_URL" in
    https://api.github.com/*)
      # GitHub contents API: returns the file itself instead of JSON. Works for private repos with a
      # fine-grained token that has Contents: Read on that repo.
      headers+=(-H "Accept: application/vnd.github.raw+json" -H "X-GitHub-Api-Version: 2022-11-28") ;;
  esac
  code="$(curl -sSL --retry 3 "${headers[@]}" -o "$ENC" -w '%{http_code}' "$GAME_REFS_URL")" || code="${code:-000}"
  if [ "$code" != "200" ]; then
    echo "Could not download GAME_REFS_URL (HTTP $code)." >&2
    case "$code" in
      401) echo "The GAME_REFS_AUTH token was refused. Check that it is valid and not expired." >&2 ;;
      403|404) echo "Wrong address, or the GAME_REFS_AUTH token cannot read that repo (GitHub answers 404 for private repos it cannot see). Use https://api.github.com/repos/OWNER/REPO/contents/game-refs.tar.gz.enc and a token with Contents: Read on that repo." >&2 ;;
      000) echo "No connection to the server." >&2 ;;
    esac
    [ -n "${GAME_REFS_AUTH:-}" ] || echo "GAME_REFS_AUTH is not set; a private repo needs it." >&2
    exit 1
  fi
else
  cp "$GAME_REFS_FILE" "$ENC"
fi

openssl enc -d -aes-256-cbc -pbkdf2 -iter 200000 -in "$ENC" -out "$TMP/refs.tar.gz" -pass env:GAME_REFS_PASSWORD \
  || { echo "Could not decrypt the game DLLs: wrong GAME_REFS_PASSWORD or a damaged file." >&2; exit 1; }
rm -rf "$TARGET"
mkdir -p "$TARGET"
tar -C "$TARGET" -xzf "$TMP/refs.tar.gz"
[ -f "$TARGET/Probably Stolen_Data/Managed/Assembly-CSharp.dll" ] || { echo "The archive has no Assembly-CSharp.dll." >&2; exit 1; }
echo "Game DLLs ready in $TARGET" >&2
echo "$TARGET"
