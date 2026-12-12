#!/usr/bin/env bash
# Builds Nameless Toolkit and the Extras add-on, runs the game's own mod scanner on both (unless --no-scan),
# and packs both mods into out/NamelessToolkit-<version>.zip, ready to unzip into the game's Mods folder.
# Also writes unversioned zips to out/release/ (both mods, and each on its own) for the Nightly-Rolling release.
#
# Usage: scripts/build.sh [--game-dir <folder holding Probably Stolen.exe>] [--no-scan] [--install]
#   --game-dir  Also read from $GAME_DIR. Defaults to the usual Steam folder on Linux.
#   --no-scan   Skip the scanner (it needs the game's DseCecil.dll and runs the game's own scanner code).
#   --install   Also copy the built mods into <game-dir>/Mods, as a plain `dotnet build` does.
# Needs the .NET SDK 8 or later. Works on Linux and in Git Bash on Windows.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
GAME_DIR="${GAME_DIR:-$HOME/.steam/steam/steamapps/common/Probably Stolen}"
SCAN=1
INSTALL=false
while [ $# -gt 0 ]; do
  case "$1" in
    --game-dir) GAME_DIR="$2"; shift 2 ;;
    --no-scan) SCAN=0; shift ;;
    --install) INSTALL=true; shift ;;
    -h|--help) sed -n '2,10p' "$0"; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 64 ;;
  esac
done

MANAGED="$GAME_DIR/Probably Stolen_Data/Managed"
if [ ! -f "$MANAGED/Assembly-CSharp.dll" ]; then
  echo "Cannot find the game's DLLs in: $MANAGED" >&2
  echo "Pass --game-dir with the folder that holds Probably Stolen.exe (or the folder scripts/fetch-game-refs.sh made)." >&2
  exit 1
fi

NO_INSTALL=true
[ "$INSTALL" = true ] && NO_INSTALL=false

VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/src/NamelessToolkit/NamelessToolkit.csproj" | head -n1)"
OUT="$ROOT/out"
STAGE="$OUT/stage"
ZIP="$OUT/NamelessToolkit-$VERSION.zip"
CORE_BIN="$ROOT/src/NamelessToolkit/bin/Release/netstandard2.1"
EXTRAS_BIN="$ROOT/src/NamelessToolkit.Extras/bin/Release/netstandard2.1"

rm -rf "$OUT"
mkdir -p "$STAGE/NamelessToolkit/Data" "$STAGE/NamelessToolkitExtras"

echo "== Building Nameless Toolkit $VERSION"
dotnet build "$ROOT/src/NamelessToolkit/NamelessToolkit.csproj" -c Release -nologo \
  -p:GameDir="$GAME_DIR" -p:NoInstall="$NO_INSTALL"

echo "== Building Nameless Toolkit Extras $VERSION"
dotnet build "$ROOT/src/NamelessToolkit.Extras/NamelessToolkit.Extras.csproj" -c Release -nologo \
  -p:GameDir="$GAME_DIR" -p:NoInstall="$NO_INSTALL" -p:CoreDll="$CORE_BIN/NamelessToolkit.dll"

cp "$ROOT/src/NamelessToolkit/manifest.xml" "$CORE_BIN/NamelessToolkit.dll" "$CORE_BIN/NamelessToolkit.pdb" "$STAGE/NamelessToolkit/"
cp "$ROOT/src/NamelessToolkit/Data/fields.json" "$STAGE/NamelessToolkit/Data/"
cp "$ROOT/src/NamelessToolkit.Extras/manifest.xml" "$EXTRAS_BIN/NamelessToolkit.Extras.dll" "$EXTRAS_BIN/NamelessToolkit.Extras.pdb" "$STAGE/NamelessToolkitExtras/"

if [ "$SCAN" = 1 ]; then
  echo "== Running the game's mod scanner"
  dotnet build "$ROOT/tools/ScanCheck/ScanCheck.csproj" -c Release -nologo -p:GameDir="$GAME_DIR"
  SCANNER="$ROOT/tools/ScanCheck/bin/Release/net8.0/ScanCheck.dll"
  NAMES="$OUT/managed_names.txt"
  # The scanner needs the names of every DLL in the game's Managed folder. A refs bundle carries the full list,
  # because it holds only the DLLs the build needs.
  if [ -f "$GAME_DIR/managed_names.txt" ]; then cp "$GAME_DIR/managed_names.txt" "$NAMES"
  else (cd "$MANAGED" && ls -1 ./*.dll | sed 's:^\./::') > "$NAMES"; fi

  scan() { # <dll> <folder> <expected capabilities, comma separated> [extra ids]
    local log="$OUT/scan-$(basename "$1" .dll).txt" status=0
    local err="$log.err"
    dotnet "$SCANNER" "$1" "$2" "$NAMES" ${4:+"$4"} > "$log" 2> "$err" || status=$?
    cat "$log"; cat "$err" >&2
    if [ "$status" -ne 0 ]; then
      # ScanCheck itself exits 2 when the scanner refuses the mod and 3 when it crashes. Anything else, such
      # as 150 or 131, comes from dotnet failing to start it, usually because no suitable .NET runtime is there.
      case "$status" in
        2) echo "The game's scanner refused $(basename "$1") (see the reasons above)." >&2 ;;
        3) echo "The scanner check crashed on $(basename "$1") (see above). The mod itself may be fine." >&2 ;;
        *) echo "The scanner check could not start (dotnet exit $status), so $(basename "$1") was not scanned." >&2
           echo "It needs the .NET 8 runtime or newer. Install one, or build with --no-scan to skip the check." >&2 ;;
      esac
      exit 1
    fi
    rm -f "$err"
    grep -q '^Hard flags: 0$' "$log" || { echo "$(basename "$1") has hard flags." >&2; exit 1; }
    local caps; caps="$(sed -n 's/^Capabilities: *//p' "$log")"
    [ "$caps" = "$3" ] || { echo "$(basename "$1") asks for '$caps', expected '$3'." >&2; exit 1; }
  }
  scan "$STAGE/NamelessToolkit/NamelessToolkit.dll" "$STAGE/NamelessToolkit" ""
  scan "$STAGE/NamelessToolkitExtras/NamelessToolkit.Extras.dll" "$STAGE/NamelessToolkitExtras" "files, network" "NamelessToolkit"
fi

# zipdir <zip> <folder>...: zips folders from the stage, with zip or Python's zipfile.
zipdir() {
  local zip="$1"; shift
  if command -v zip >/dev/null 2>&1; then
    (cd "$STAGE" && zip -qr -X "$zip" "$@")
  else
    local py; py="$(command -v python3 || command -v python)"
    (cd "$STAGE" && "$py" -m zipfile -c "$zip" "$@")
  fi
}

echo "== Packing $ZIP"
zipdir "$ZIP" NamelessToolkit NamelessToolkitExtras

# Unversioned copies for the Nightly-Rolling release: both mods together, and each mod on its own.
REL="$OUT/release"
mkdir -p "$REL"
zipdir "$REL/ProbablyStolen-NamelessToolkit.zip" NamelessToolkit NamelessToolkitExtras
zipdir "$REL/NamelessToolkit.zip" NamelessToolkit
zipdir "$REL/NamelessToolkitExtras.zip" NamelessToolkitExtras
echo "Done: $ZIP"
echo "Release copies: $REL"
