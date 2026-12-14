#!/usr/bin/env bash
# Publishes the version in the .csproj:
#   1. builds the plugin and zips the DLL with meta.json
#   2. tags the current commit and creates a GitHub release with the zip
#   3. downloads the zip back and checks its MD5
#   4. adds the version to manifest.json (the plugin repository Jellyfin reads), commits and pushes it
#
#   ./release.sh [extra git commit args, e.g. --trailer "..."]
#   DOTNET=/path/to/dotnet   use a specific SDK (default: dotnet on PATH)
set -euo pipefail
cd "$(dirname "$0")"

die() { echo "release: $*" >&2; exit 1; }

DOTNET="${DOTNET:-$(command -v dotnet || true)}"
[[ -n "$DOTNET" ]] || die "the .NET SDK is required: brew install dotnet"
command -v gh >/dev/null || die "the GitHub CLI is required: brew install gh"
command -v jq >/dev/null || die "jq is required"

REPO="$(gh repo view --json nameWithOwner --jq .nameWithOwner)"
VERSION="$(sed -n 's:.*<AssemblyVersion>\(.*\)</AssemblyVersion>.*:\1:p' Jellyfin.Plugin.KeepAwake.csproj)"
TAG="v$VERSION"
ZIP_NAME="macos-keep-awake_${VERSION}.zip"
SOURCE_URL="https://github.com/$REPO/releases/download/$TAG/$ZIP_NAME"

# The tag must point at exactly the code that gets built, and that code must be on GitHub.
[[ "$(git branch --show-current)" == main ]] || die "run this on main"
[[ -z "$(git status --porcelain)" ]] || die "commit your changes first"
git fetch -q origin main
[[ "$(git rev-parse HEAD)" == "$(git rev-parse origin/main)" ]] || die "main differs from origin/main; push or pull first"
if git rev-parse -q --verify "refs/tags/$TAG" >/dev/null; then
  die "tag $TAG already exists; bump <AssemblyVersion> first"
fi
if [[ -f manifest.json ]] && jq -e --arg v "$VERSION" 'any(.[0].versions[]; .version == $v)' manifest.json >/dev/null; then
  die "$VERSION is already in manifest.json"
fi

echo "Building $VERSION..."
OUT=build/release
rm -rf "$OUT" && mkdir -p "$OUT/stage"
"$DOTNET" build -c Release -o build/out --nologo -v quiet
cp build/out/Jellyfin.Plugin.KeepAwake.dll "$OUT/stage/"
TIMESTAMP="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
sed -e "s/__VERSION__/$VERSION/" -e "s/__TIMESTAMP__/$TIMESTAMP/" meta.json > "$OUT/stage/meta.json"
(cd "$OUT/stage" && zip -q -X "../$ZIP_NAME" Jellyfin.Plugin.KeepAwake.dll meta.json)
CHECKSUM="$(md5 -q "$OUT/$ZIP_NAME")"

echo "Publishing GitHub release $TAG..."
git tag "$TAG"
git push -q origin "$TAG"
CHANGELOG="$(jq -r .changelog meta.json)"
gh release create "$TAG" "$OUT/$ZIP_NAME" --repo "$REPO" --title "$VERSION" --notes "$CHANGELOG" --verify-tag >/dev/null

# Jellyfin rejects the install if the MD5 doesn't match, so check what GitHub actually serves.
DOWNLOADED="$(curl -fsSL "$SOURCE_URL" | md5 -q)"
[[ "$DOWNLOADED" == "$CHECKSUM" ]] || die "downloaded zip has MD5 $DOWNLOADED, expected $CHECKSUM; manifest.json not updated"

echo "Updating manifest.json..."
ENTRY="$(jq -n \
  --arg version "$VERSION" --arg changelog "$CHANGELOG" --arg targetAbi "$(jq -r .targetAbi meta.json)" \
  --arg sourceUrl "$SOURCE_URL" --arg checksum "$CHECKSUM" --arg timestamp "$TIMESTAMP" \
  '{version: $version, changelog: $changelog, targetAbi: $targetAbi, sourceUrl: $sourceUrl, checksum: $checksum, timestamp: $timestamp}')"
OLD_VERSIONS="$( [[ -f manifest.json ]] && jq '.[0].versions' manifest.json || echo '[]')"
jq --argjson entry "$ENTRY" --argjson old "$OLD_VERSIONS" \
  '[{guid, name, description, overview, owner, category, versions: ([$entry] + $old)}]' meta.json > manifest.json.tmp
mv manifest.json.tmp manifest.json

git add manifest.json
git commit -q -m "Release $VERSION" "$@"
git push -q origin main

echo "Released $VERSION: https://github.com/$REPO/releases/tag/$TAG"
echo "Repository URL for Jellyfin: https://raw.githubusercontent.com/$REPO/main/manifest.json"
