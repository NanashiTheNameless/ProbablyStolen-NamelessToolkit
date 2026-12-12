#!/usr/bin/env bash
# Uploads Nameless Toolkit and Nameless Toolkit Extras to the Steam Workshop with SteamCMD.
# Run with --help for usage. Never takes or stores a password: SteamCMD asks for it itself.
set -euo pipefail

APPID_DEFAULT=4348910   # Probably Stolen (SteamManager.RestartAppIfNecessary in the game's code)
CORE_ID="dev.namelessnanashi.NamelessToolkit"
EXTRAS_ID="dev.namelessnanashi.NamelessToolkit.Extras"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

usage() {
  cat <<'EOF'
Usage: scripts/workshop-upload.sh --user <steam account name> [options]

Uploads the two mods to the Steam Workshop as two items, the toolkit first, then Extras.
Builds come from out/stage (run scripts/build.sh first) or from a release zip.

Login
  --user NAME           Steam account name. Or set STEAM_USERNAME.
  --steamcmd PATH       SteamCMD to run (steamcmd, steamcmd.sh or steamcmd.exe). Or set STEAMCMD.
                        Default: steamcmd, steamcmd.sh or steamcmd.exe from PATH. The Debian/Ubuntu
                        package's /usr/games/steamcmd works too.
  --steamcmd-dir DIR    The folder SteamCMD keeps its files in, if the script can't tell. For the
                        Debian/Ubuntu package it is ~/.steam/steamcmd.
  --steam-home DIR      Run SteamCMD with this folder as its home, apart from the Steam desktop
                        client. GitHub Actions uses this.
  --no-login-prompt     Never ask for a password. Uses only the login SteamCMD saved earlier.
                        For GitHub Actions.
  Without --no-login-prompt, SteamCMD first signs in on its own, in this terminal, so you type
  your password and Steam Guard code into SteamCMD itself. This script never sees them.

What to upload
  --from-stage DIR      Folder holding NamelessToolkit/ and NamelessToolkitExtras/ (default: out/stage).
  --from-zip FILE       ProbablyStolen-NamelessToolkit.zip from a release instead.
  --only core|extras    Upload one item only.
  --changenote TEXT     Change note shown on the Workshop page. Default: "Version v<ModVersion>",
                        linked to that version's GitHub release.
  --preview-core FILE   Preview image (png, jpg or gif) for the toolkit's item.
  --preview-extras FILE Preview image for the Extras item.
  --set-text            Also replace the title and description of existing items with the ones in
                        the manifests. New items always get them. Off by default, so edits made on
                        the Workshop page stay.
  --visibility V        public, friends, private or unlisted. New items default to private.
  --public              Same as --visibility public.
                        Existing items keep their visibility unless one of these is given.

Workshop items
  --ids-file FILE       Where item IDs are kept (default: workshop/ids). The IDs are public
                        numbers, so commit this file: GitHub Actions needs it to update the items.
  --update-only         Refuse to create new items. For GitHub Actions.
  --appid N             Steam app ID (default: 4348910, Probably Stolen).
  --dry-run             Prepare and check the content and print the VDF files, without SteamCMD.

GitHub Actions secret
  --write-ci-secret FILE
                        Needs Valve's SteamCMD for Linux (steamcmd.sh in a folder of its own), the
                        one GitHub Actions uses. Signs in with a new, empty home folder, so SteamCMD
                        asks for your password and Steam Guard code and can't touch the Steam desktop
                        client's login. Then writes the new saved login, base64 encoded, to FILE with
                        owner-only permissions, and stops. Then:
                          gh secret set STEAM_CONFIG_VDF --env steam-workshop < FILE
                          rm FILE
                        That file lets anyone sign in to this Steam account, so treat it like a
                        password. Example: --write-ci-secret steam-config.b64 (.gitignore skips *.b64).
                        It writes nothing if the login file isn't new, links elsewhere, or holds
                        other accounts.

First upload
  1. scripts/build.sh --game-dir <game folder>
  2. scripts/workshop-upload.sh --user NAME --preview-core core.png --preview-extras extras.png
  3. Agree to the Workshop legal agreement once on Steam, or the items stay hidden:
     https://steamcommunity.com/sharedfiles/workshoplegalagreement
  4. On the Extras item's Workshop page, under Owner Controls, use Add/Remove Required Items
     to add Nameless Toolkit, so Steam subscribes players to both.
  5. Commit workshop/ids.
  6. Make the items public on their pages, or upload again with --public.

Only the mods' own files are uploaded. The script refuses any DLL that is not listed in the mod's
manifest, so the game's and Unity's DLLs can't be uploaded by mistake.
EOF
}

die() { echo "Error: $*" >&2; exit 1; }
note() { echo "$*" >&2; }

USER_NAME="${STEAM_USERNAME:-}"
STEAMCMD_BIN="${STEAMCMD:-}"
NO_PROMPT=0
STAGE=""
FROM_ZIP=""
ONLY="both"
CHANGENOTE=""
PREVIEW_CORE=""
PREVIEW_EXTRAS=""
SET_TEXT=0
VISIBILITY=""
IDS_FILE="$ROOT/workshop/ids"
UPDATE_ONLY=0
APPID="$APPID_DEFAULT"
DRY_RUN=0
CI_SECRET_OUT=""
STEAMCMD_DIR=""
STEAM_HOME=""

need_arg() { [ $# -ge 2 ] && [ -n "$2" ] || die "$1 needs a value."; }
while [ $# -gt 0 ]; do
  case "$1" in
    -h|--help) usage; exit 0 ;;
    --user) need_arg "$@"; USER_NAME="$2"; shift 2 ;;
    --steamcmd) need_arg "$@"; STEAMCMD_BIN="$2"; shift 2 ;;
    --no-login-prompt) NO_PROMPT=1; shift ;;
    --from-stage) need_arg "$@"; STAGE="$2"; shift 2 ;;
    --from-zip) need_arg "$@"; FROM_ZIP="$2"; shift 2 ;;
    --only) need_arg "$@"; ONLY="$2"; shift 2 ;;
    --changenote) need_arg "$@"; CHANGENOTE="$2"; shift 2 ;;
    --preview-core) need_arg "$@"; PREVIEW_CORE="$2"; shift 2 ;;
    --preview-extras) need_arg "$@"; PREVIEW_EXTRAS="$2"; shift 2 ;;
    --set-text) SET_TEXT=1; shift ;;
    --visibility) need_arg "$@"; VISIBILITY="$2"; shift 2 ;;
    --public) VISIBILITY="public"; shift ;;
    --ids-file) need_arg "$@"; IDS_FILE="$2"; shift 2 ;;
    --update-only) UPDATE_ONLY=1; shift ;;
    --appid) need_arg "$@"; APPID="$2"; shift 2 ;;
    --dry-run) DRY_RUN=1; shift ;;
    --write-ci-secret) need_arg "$@"; CI_SECRET_OUT="$2"; shift 2 ;;
    --steamcmd-dir) need_arg "$@"; STEAMCMD_DIR="$2"; shift 2 ;;
    --steam-home) need_arg "$@"; STEAM_HOME="$2"; shift 2 ;;
    --password|-p|--pass) die "This script never takes a password. SteamCMD asks for it when it signs in." ;;
    *) die "Unknown option: $1 (see --help)." ;;
  esac
done

case "$ONLY" in both|core|extras) ;; *) die "--only must be core or extras." ;; esac
[[ "$APPID" =~ ^[0-9]+$ ]] || die "--appid must be a number."
VIS_NUM=""
case "$VISIBILITY" in
  "") ;;
  public) VIS_NUM=0 ;;
  friends) VIS_NUM=1 ;;
  private) VIS_NUM=2 ;;
  unlisted) VIS_NUM=3 ;;
  *) die "--visibility must be public, friends, private or unlisted." ;;
esac
[ -z "$STAGE" ] || [ -z "$FROM_ZIP" ] || die "Use --from-stage or --from-zip, not both."

# ---------- SteamCMD ----------
find_steamcmd() {
  if [ -n "$STEAMCMD_BIN" ]; then
    [ -x "$STEAMCMD_BIN" ] || [ -f "$STEAMCMD_BIN" ] || die "SteamCMD not found at $STEAMCMD_BIN."
    return
  fi
  local c
  for c in steamcmd steamcmd.sh steamcmd.exe; do
    if command -v "$c" >/dev/null 2>&1; then STEAMCMD_BIN="$(command -v "$c")"; return; fi
  done
  die "SteamCMD not found. Install it from Valve (https://developer.valvesoftware.com/wiki/SteamCMD) and pass --steamcmd <path>."
}

# Paths SteamCMD reads. On Windows (Git Bash) it needs C:/... paths; forward slashes avoid VDF escaping.
native_path() {
  if command -v cygpath >/dev/null 2>&1; then cygpath -m "$1"; else printf '%s' "$1"; fi
}

run_timeout() {
  if command -v timeout >/dev/null 2>&1; then timeout "$@"; else shift; "$@"; fi
}

# SteamCMD, run with HOME set to --steam-home when given, so it can't see the Steam desktop client's files
# (~/.steam, ~/.local/share/Steam), which it otherwise uses for its login.
steamcmd_cmd() {
  if [ -n "$STEAM_HOME" ]; then
    SC_CMD=(env HOME="$STEAM_HOME" XDG_DATA_HOME="$STEAM_HOME/.local/share" XDG_CONFIG_HOME="$STEAM_HOME/.config"
            XDG_CACHE_HOME="$STEAM_HOME/.cache" "$STEAMCMD_BIN")
  else
    SC_CMD=("$STEAMCMD_BIN")
  fi
}

login_interactive() {
  note "Signing in to Steam as $USER_NAME. SteamCMD asks for the password and Steam Guard code itself."
  steamcmd_cmd
  "${SC_CMD[@]}" +login "$USER_NAME" +quit || die "SteamCMD could not sign in."
}

real_path() {
  if command -v realpath >/dev/null 2>&1; then realpath "$1" 2>/dev/null && return 0; fi
  if readlink -f / >/dev/null 2>&1; then readlink -f "$1" 2>/dev/null && return 0; fi
  (cd "$(dirname "$1")" 2>/dev/null && printf '%s/%s\n' "$(pwd -P)" "$(basename "$1")")
}

# The folder where the SteamCMD being run keeps its files, including its saved login.
#  - steamcmd.sh, steamcmd.exe, or Valve's linux32/steamcmd: the folder it is in.
#  - The Debian/Ubuntu package's /usr/games/steamcmd: a wrapper that copies SteamCMD into ~/.steam/steamcmd
#    on first run (its man page: "A copy is made in ~/.steam/steamcmd the first time steamcmd is ran").
#  - --steamcmd-dir overrides both.
steamcmd_root() {
  if [ -n "$STEAMCMD_DIR" ]; then real_path "$STEAMCMD_DIR"; return; fi
  local real base dir
  real="$(real_path "$STEAMCMD_BIN")"; base="$(basename "$real")"; dir="$(dirname "$real")"
  case "$base" in
    steamcmd.sh|steamcmd.exe) printf '%s\n' "$dir"; return ;;
  esac
  if [ "$(basename "$dir")" = linux32 ] && [ -f "$dir/../steamcmd.sh" ]; then real_path "$dir/.."; return; fi
  if [ "$real" = /usr/games/steamcmd ] || grep -qs '\.steam/steamcmd' "$real"; then
    real_path "$HOME/.steam/steamcmd"; return
  fi
  return 1
}

# True for a SteamCMD folder, false for anything else, above all the Steam desktop client's folder, whose
# saved logins must never end up in a GitHub secret.
is_steamcmd_root() {
  local r="$1"
  [ -d "$r" ] || return 1
  if [ -e "$r/steam.sh" ] || [ -e "$r/steam.exe" ] || [ -e "$r/Steam.exe" ] || [ -e "$r/ubuntu12_32/steam" ]; then return 1; fi
  [ -e "$r/steamcmd.sh" ] || [ -e "$r/steamcmd.exe" ] || [ -e "$r/linux32/steamcmd" ]
}

# Account names saved under "Accounts" in a config.vdf, one per line. Empty if it can't be read this way.
saved_accounts() {
  command -v python3 >/dev/null 2>&1 || return 0
  python3 -I - "$1" <<'PY' 2>/dev/null || true
import re, sys
text = open(sys.argv[1], encoding="utf-8", errors="replace").read()
stack, key, accounts = [], None, []
for quoted, brace in re.findall(r'"((?:[^"\\]|\\.)*)"|([{}])', text):
    if brace == "{":
        stack.append(key or "")
        key = None
        if len(stack) >= 2 and stack[-2].lower() == "accounts":
            accounts.append(stack[-1])
    elif brace == "}":
        if stack:
            stack.pop()
        key = None
    elif key is None:
        key = quoted
    else:
        key = None
print("\n".join(accounts))
PY
}

if [ -n "$CI_SECRET_OUT" ]; then
  [ -n "$USER_NAME" ] || die "--user is needed."
  [ -z "$STEAM_HOME" ] || die "--steam-home can't be used with --write-ci-secret, which makes its own."
  find_steamcmd
  sc_real="$(real_path "$STEAMCMD_BIN")"
  [ "$(basename "$sc_real")" = steamcmd.sh ] || die "--write-ci-secret needs Valve's SteamCMD for Linux (steamcmd.sh), the one GitHub Actions uses. Unpack https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz into a new folder and pass --steamcmd <that folder>/steamcmd.sh."
  root="$(dirname "$sc_real")"
  is_steamcmd_root "$root" || die "$root is not a SteamCMD folder, or is the Steam desktop client's. Nothing was written."
  # Sign in with a new, empty home folder, so SteamCMD can't reuse the Steam desktop client's login and asks for
  # the password and Steam Guard code. The folder is deleted at the end.
  iso="$(mktemp -d "${TMPDIR:-/tmp}/workshop-steamhome.XXXXXX")"
  chmod 700 "$iso"
  trap 'case "$iso" in */workshop-steamhome.*) rm -rf "$iso" ;; esac' EXIT
  STEAM_HOME="$iso"
  marker="$iso/.started"
  touch "$marker"
  sleep 1
  note "SteamCMD runs with an empty home folder for this, so it can't use the Steam desktop client's login."
  login_interactive
  # Where SteamCMD saved this login: a config.vdf written during this sign-in, in its own folder or the new home.
  found=()
  while IFS= read -r -d '' f; do found+=("$f"); done \
    < <(find "$root" "$iso" -name config.vdf -type f -newer "$marker" -print0 2>/dev/null)
  [ ${#found[@]} -gt 0 ] || die "SteamCMD signed in but saved no login. Check that it asked for the password and Steam Guard code. Nothing was written."
  if [ ${#found[@]} -gt 1 ]; then
    note "SteamCMD wrote more than one config.vdf:"; printf '  %s\n' "${found[@]}" >&2
    die "Can't tell which one holds the login. Nothing was written."
  fi
  file="${found[0]}"
  real_file="$(real_path "$file")"
  case "$real_file" in
    "$root"/*) where=steamcmd; rel="${real_file#"$root"/}" ;;
    "$(real_path "$iso")"/*) where=home; rel="${real_file#"$(real_path "$iso")"/}" ;;
    *) die "$file links to $real_file, outside SteamCMD's folder and the new home. Nothing was written." ;;
  esac
  accounts="$(saved_accounts "$real_file")"
  if [ -n "$accounts" ]; then
    others="$(printf '%s\n' "$accounts" | grep -vixF -- "$USER_NAME" || true)"
    [ -z "$others" ] || die "$file also holds saved logins for other accounts. Nothing was written."
  else
    note "Warning: could not read the account list in $file to check that it holds only $USER_NAME."
  fi
  # The secret is a small gzipped tar holding just this file, under steamcmd/ (SteamCMD's folder) or home/,
  # so GitHub Actions can put it back in the same place.
  mkdir -p "$iso/.pack/$where/$(dirname "$rel")"
  cp "$real_file" "$iso/.pack/$where/$rel"
  (umask 077; tar -C "$iso/.pack" -czf - "./$where" | base64 | tr -d '\n' > "$CI_SECRET_OUT")
  note "Wrote the login saved at $file (as $where/$rel) to $CI_SECRET_OUT (base64, readable only by you)."
  [ "$where" = home ] || note "SteamCMD also keeps this login in $file. Delete $root when you no longer need it."
  note "Next: gh secret set STEAM_CONFIG_VDF --env steam-workshop < \"$CI_SECRET_OUT\" && rm \"$CI_SECRET_OUT\""
  exit 0
fi

# ---------- Content ----------
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

if [ -n "$FROM_ZIP" ]; then
  [ -f "$FROM_ZIP" ] || die "Zip not found: $FROM_ZIP"
  mkdir -p "$WORK/unzip"
  if command -v unzip >/dev/null 2>&1; then
    unzip -q "$FROM_ZIP" -d "$WORK/unzip"
  else
    python3 -c 'import sys, zipfile; zipfile.ZipFile(sys.argv[1]).extractall(sys.argv[2])' "$FROM_ZIP" "$WORK/unzip"
  fi
  STAGE="$WORK/unzip"
fi
[ -n "$STAGE" ] || STAGE="$ROOT/out/stage"
[ -d "$STAGE" ] || die "No build at $STAGE. Run scripts/build.sh first, or pass --from-zip."

xml_value() { sed -n "s:.*<$2>\(.*\)</$2>.*:\1:p" "$1" | head -n 1; }
xml_unescape() { sed -e 's/&lt;/</g' -e 's/&gt;/>/g' -e 's/&quot;/"/g' -e "s/&apos;/'/g" -e 's/&amp;/\&/g'; }

# Copies one mod into its own content folder and checks it. Prints the content folder.
prepare() {
  local folder="$1" want_id="$2" src="$STAGE/$1" dst="$WORK/content/$1"
  [ -d "$src" ] || die "$folder is missing from $STAGE."
  [ -f "$src/manifest.xml" ] || die "$folder has no manifest.xml at its top, which the game needs."
  local id; id="$(xml_value "$src/manifest.xml" ID)"
  [ "$id" = "$want_id" ] || die "$folder/manifest.xml has ID '$id', expected '$want_id'."
  mkdir -p "$dst"
  cp -R "$src/." "$dst/"
  local allowed; allowed="$(sed -n 's:.*<Assembly>\(.*\)</Assembly>.*:\1:p' "$dst/manifest.xml")"
  local f rel base ext bad=0
  while IFS= read -r -d '' f; do
    rel="${f#"$dst"/}"; base="$(basename "$f")"; ext="${base##*.}"; ext="$(printf '%s' "$ext" | tr '[:upper:]' '[:lower:]')"
    case "$ext" in
      dll)
        if ! printf '%s\n' "$allowed" | grep -qxF "$rel"; then
          note "Refusing $folder/$rel: a DLL not listed in the manifest (game and Unity DLLs must never be uploaded)."; bad=1
        fi ;;
      pdb|xml|json|txt|md|png|jpg|jpeg|gif) ;;
      *) note "Refusing $folder/$rel: not a file type the mod ships."; bad=1 ;;
    esac
  done < <(find "$dst" -type f -print0)
  [ "$bad" = 0 ] || die "$folder has files that must not be uploaded. Nothing was uploaded."
  if [ "$want_id" = "$EXTRAS_ID" ]; then
    grep -q "<Mod>$CORE_ID</Mod>" "$dst/manifest.xml" || die "Extras' manifest does not list $CORE_ID under Prerequisites."
  fi
  printf '%s' "$dst"
}

check_preview() {
  local p="$1" ext size
  [ -n "$p" ] || return 0
  [ -f "$p" ] || die "Preview image not found: $p"
  ext="$(printf '%s' "${p##*.}" | tr '[:upper:]' '[:lower:]')"
  case "$ext" in png|jpg|jpeg|gif) ;; *) die "Preview image must be png, jpg or gif: $p" ;; esac
  size="$(wc -c < "$p" | tr -d ' ')"
  [ "$size" -le 1048576 ] || note "Warning: $p is over 1 MB. Steam may refuse or not show large previews."
}
check_preview "$PREVIEW_CORE"
check_preview "$PREVIEW_EXTRAS"

# ---------- IDs ----------
get_id() { [ -f "$IDS_FILE" ] && sed -n "s/^$1=\([0-9]*\)\$/\1/p" "$IDS_FILE" | head -n 1 || true; }
set_id() {
  local key="$1" val="$2" core extras
  core="$(get_id core)"; extras="$(get_id extras)"
  [ "$key" = core ] && core="$val"
  [ "$key" = extras ] && extras="$val"
  mkdir -p "$(dirname "$IDS_FILE")"
  printf '# Steam Workshop item IDs, written by scripts/workshop-upload.sh. Public numbers, safe to commit.\ncore=%s\nextras=%s\n' \
    "${core:-0}" "${extras:-0}" > "$IDS_FILE"
}

RELEASES_URL="https://github.com/NanashiTheNameless/ProbablyStolen-NamelessToolkit/releases/tag"

vdf_escape() { printf '%s' "$1" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g'; }

# ---------- Upload ----------
LOGGED_IN=0
upload() {
  local key="$1" folder="$2" mod_id="$3" preview="$4"
  local content manifest version title desc note url pid new=0 vdf log rc
  content="$(prepare "$folder" "$mod_id")"
  manifest="$content/manifest.xml"
  version="$(xml_value "$manifest" ModVersion)"
  title="$(xml_value "$manifest" Name | xml_unescape)"
  desc="$(xml_value "$manifest" Description | xml_unescape)"
  url="$RELEASES_URL/v$version"
  note="${CHANGENOTE:-[url=$url]Version v$version[/url]}"
  pid="$(get_id "$key")"; pid="${pid:-0}"
  if [ "$pid" = 0 ]; then
    new=1
    [ "$UPDATE_ONLY" = 0 ] || die "No Workshop ID for $folder in $IDS_FILE. Upload it once by hand, then commit $IDS_FILE."
    [ -n "$preview" ] || note "Warning: no preview image for the new $folder item. Add one later with --preview-$key."
  fi

  vdf="$WORK/$key.vdf"
  {
    echo '"workshopitem"'
    echo '{'
    printf '\t"appid"\t\t"%s"\n' "$APPID"
    printf '\t"publishedfileid"\t"%s"\n' "$pid"
    printf '\t"contentfolder"\t"%s"\n' "$(vdf_escape "$(native_path "$content")")"
    [ -z "$preview" ] || printf '\t"previewfile"\t"%s"\n' "$(vdf_escape "$(native_path "$(cd "$(dirname "$preview")" && pwd)/$(basename "$preview")")")"
    if [ "$new" = 1 ] || [ "$SET_TEXT" = 1 ]; then
      printf '\t"title"\t\t"%s"\n' "$(vdf_escape "$title")"
      printf '\t"description"\t"%s"\n' "$(vdf_escape "$desc")"
    fi
    if [ -n "$VIS_NUM" ]; then printf '\t"visibility"\t"%s"\n' "$VIS_NUM"
    elif [ "$new" = 1 ]; then printf '\t"visibility"\t"2"\n'
    fi
    printf '\t"changenote"\t"%s"\n' "$(vdf_escape "$note")"
    echo '}'
  } > "$vdf"

  note ""
  note "== $title ($version), $([ "$new" = 1 ] && echo "new item" || echo "item $pid")"
  if [ "$DRY_RUN" = 1 ]; then
    cat "$vdf" >&2
    note "Files:"; (cd "$content" && find . -type f | sort) >&2
    return
  fi

  if [ "$LOGGED_IN" = 0 ] && [ "$NO_PROMPT" = 0 ]; then login_interactive; fi
  LOGGED_IN=1
  log="$WORK/$key.log"
  set +e
  # stdin from /dev/null: with a saved login SteamCMD needs no input, and without one it must fail, not wait.
  steamcmd_cmd
  run_timeout 1800 "${SC_CMD[@]}" +login "$USER_NAME" +workshop_build_item "$(native_path "$vdf")" +quit \
    < /dev/null 2>&1 | tee "$log"
  rc="${PIPESTATUS[0]}"
  set -e
  # Failure lines SteamCMD prints, as seen in other projects' logs (not documented by Valve).
  if grep -qE 'FAILED|ERROR!|Login Failure|License expired' "$log" \
     || { [ "$NO_PROMPT" = 1 ] && grep -qiE 'password:|steam guard code' "$log"; }; then
    die "SteamCMD reported a problem uploading $folder (see above). If it is a login problem, sign in again; for GitHub Actions, make a new STEAM_CONFIG_VDF secret."
  fi
  [ "$rc" = 0 ] || die "SteamCMD exited with code $rc while uploading $folder."
  local got; got="$(sed -n 's/^[[:space:]]*"publishedfileid"[[:space:]]*"\([0-9]*\)".*/\1/p' "$vdf" | head -n 1)"
  if [ "$new" = 1 ]; then
    [ -n "$got" ] && [ "$got" != 0 ] || die "SteamCMD finished, but did not report a Workshop ID for $folder."
    set_id "$key" "$got"
    note "Saved the new ID $got for $folder in $IDS_FILE. Commit that file."
  fi
  pid="${got:-$pid}"
  note "$title: https://steamcommunity.com/sharedfiles/filedetails/?id=$pid"
}

[ "$DRY_RUN" = 1 ] || { [ -n "$USER_NAME" ] || die "--user is needed (or set STEAM_USERNAME)."; find_steamcmd; }

[ "$ONLY" = extras ] || upload core NamelessToolkit "$CORE_ID" "$PREVIEW_CORE"
[ "$ONLY" = core ] || upload extras NamelessToolkitExtras "$EXTRAS_ID" "$PREVIEW_EXTRAS"

if [ "$DRY_RUN" = 0 ]; then
  note ""
  note "Done. If an item is new: agree to the Workshop legal agreement once, or it stays hidden:"
  note "  https://steamcommunity.com/sharedfiles/workshoplegalagreement"
  if [ "$ONLY" != core ]; then
    note "On the Extras page, Owner Controls, Add/Remove Required Items: add Nameless Toolkit, if it isn't there yet."
  fi
fi
