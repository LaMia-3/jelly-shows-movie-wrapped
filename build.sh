#!/usr/bin/env sh
#
# Builds the plugin in a container and packages what Jellyfin installs.
#
# There is no .NET SDK on the build machine on purpose: the 12.4 plugin needs the net10.0 SDK, and
# pulling one container image when needed is easier than keeping SDK versions straight. Everything
# runs from the repo root, and the only requirement is a reachable Docker daemon.
#
#   ./build.sh            build and package
#   ./build.sh clean      throw away build output, then build again
#   IMAGE=... NET=...     override the SDK image or the NuGet volume
#
set -eu

ROOT=$(cd "$(dirname "$0")" && pwd)
IMAGE=${IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}
NODE_IMAGE=${NODE_IMAGE:-node:22-alpine}
NUGET_CACHE=${NUGET_CACHE:-jwr_nuget}
PROJECT=Jellyfin.Plugin.YearInReview
NAME=year-in-review

# Docker needs a path it understands. Git Bash reports POSIX paths, which its Docker does not;
# `pwd -W` reports the Windows form, which it does. On Linux and macOS the fallback is correct.
MOUNT=$(cd "$ROOT" && pwd -W 2>/dev/null || pwd)

# meta.json holds the version you are developing towards; a release passes its own in as VERSION.
VERSION=${VERSION:-$(sed -n 's/.*"version": *"\([^"]*\)".*/\1/p' "$ROOT/meta.json" | head -1)}
if [ -z "$VERSION" ]; then
    echo "meta.json has no \"version\"." >&2
    exit 1
fi

if [ "${1:-}" = clean ]; then
    rm -rf "$ROOT/dist"
    # obj/ holds project.assets.json with absolute Linux paths from the container; leaving it behind
    # confuses a later build on a different host.
    rm -rf "$ROOT/$PROJECT/obj" "$ROOT/$PROJECT/bin"
fi

echo "Building $NAME $VERSION against $IMAGE"

# The client script and stylesheet are embedded resources, so nothing compiles them: a stray comma in
# wrapped.js would build clean and show up as a blank tab in someone's browser. Parsing them here
# costs about two seconds.
MSYS_NO_PATHCONV=1 docker run --rm \
    -v "$MOUNT:/src" \
    -w /src \
    --entrypoint sh "$NODE_IMAGE" \
    -c 'for f in Jellyfin.Plugin.YearInReview/Client/*.js; do node --check "$f" || exit 1; done; echo "  client scripts parse"'

# MSYS_NO_PATHCONV stops Git Bash from rewriting "/src/Jellyfin..." into a Windows path, which is
# the one thing that makes the same command work in Git Bash, bash and a plain shell.
MSYS_NO_PATHCONV=1 docker run --rm \
    -v "$NUGET_CACHE:/root/.nuget/packages" \
    -v "$MOUNT:/src" \
    -w "/src/$PROJECT" \
    --entrypoint bash "$IMAGE" \
    -c "dotnet publish -c Release -p:Version=$VERSION -p:DebugType=portable -o /src/dist/publish --nologo"

# The package is three files: the plugin, its debug symbols, and the manifest Jellyfin reads to name
# and version it. Nothing else from the publish output belongs in it - the Jellyfin assemblies are
# ExcludeAssets=runtime for exactly that reason, and shipping them would break the host.
# The published files are named after the assembly, not the release folder.
ASSEMBLY=Jellyfin.Plugin.YearInReview
STAGE="$ROOT/dist/$NAME"
rm -rf "$STAGE"
mkdir -p "$STAGE"
cp "$ROOT/dist/publish/$ASSEMBLY.dll" \
   "$ROOT/dist/publish/$ASSEMBLY.pdb" \
   "$ROOT/dist/publish/$ASSEMBLY.deps.json" \
   "$ROOT/meta.json" "$STAGE/"

# The plugin catalog reads the version out of the meta.json inside the zip, so the packaged copy is
# stamped rather than trusted. jprm also refuses to build a catalog when "changelog" is absent.
bash "$ROOT/tools/stamp-meta.sh" "$STAGE" "$VERSION" "${CHANGELOG:-}"

ZIP="$ROOT/dist/${NAME}_$VERSION.zip"
rm -f "$ZIP"

if command -v zip >/dev/null 2>&1; then
    (cd "$STAGE" && zip -qr "$ZIP" .)
elif command -v powershell.exe >/dev/null 2>&1; then
    STAGE_WIN=$(cd "$STAGE" && pwd -W)
    ZIP_WIN=$(cd "$ROOT/dist" && pwd -W)/${NAME}_$VERSION.zip
    powershell.exe -NoProfile -Command "Compress-Archive -Path '$STAGE_WIN\\*' -DestinationPath '$ZIP_WIN' -Force" >/dev/null
else
    echo "No zip and no PowerShell: package $STAGE by hand." >&2
    exit 1
fi

echo
echo "Package: dist/${NAME}_$VERSION.zip"
echo "Contents:"
ls -1 "$STAGE"
echo
echo "Install by extracting it into <jellyfin data>/plugins/$NAME/, keeping the files at the top"
echo "level of that folder, then restarting Jellyfin."
