#!/usr/bin/env bash
# Builds the plugin and copies it into the local Jellyfin.app plugin folder.
# Restart Jellyfin afterwards to load it.
#
#   DOTNET=/path/to/dotnet            use a specific SDK (default: dotnet on PATH)
#   JELLYFIN_PLUGINS_DIR=/some/path   install somewhere else
set -euo pipefail
cd "$(dirname "$0")"

DOTNET="${DOTNET:-$(command -v dotnet || true)}"
if [[ -z "$DOTNET" ]]; then
  echo "The .NET SDK (9 or newer) is required: brew install dotnet" >&2
  exit 1
fi

PLUGINS_DIR="${JELLYFIN_PLUGINS_DIR:-$HOME/Library/Application Support/jellyfin/plugins}"
NAME="macOS Keep Awake"
VERSION="$(sed -n 's:.*<AssemblyVersion>\(.*\)</AssemblyVersion>.*:\1:p' Jellyfin.Plugin.KeepAwake.csproj)"

"$DOTNET" build -c Release -o build/out

if [[ ! -d "$PLUGINS_DIR" ]]; then
  echo "Jellyfin plugin folder not found: $PLUGINS_DIR" >&2
  exit 1
fi

# Remove older versions of this plugin only.
find "$PLUGINS_DIR" -maxdepth 1 -type d -name "${NAME}_*" -exec rm -rf {} +

DEST="$PLUGINS_DIR/${NAME}_${VERSION}"
mkdir -p "$DEST"
cp build/out/Jellyfin.Plugin.KeepAwake.dll "$DEST/"
sed -e "s/__VERSION__/$VERSION/" -e "s/__TIMESTAMP__/$(date -u +%Y-%m-%dT%H:%M:%SZ)/" meta.json > "$DEST/meta.json"

echo "Installed to: $DEST"
echo "Restart Jellyfin to load it."
