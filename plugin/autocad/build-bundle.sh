#!/usr/bin/env bash
# Build the AutoCAD plugin and assemble dist/BimCheck.bundle (plugin for both AutoCAD generations + the Python engine).
# Works on Windows (Git Bash / WSL) and Linux/macOS; only needs the .NET 8+ SDK.   Usage: plugin/autocad/build-bundle.sh
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
out="$here/dist/BimCheck.bundle"

dotnet build "$here/BimCheck.AutoCad.csproj" -c Release

rm -rf "$out"
mkdir -p "$out/Contents"
cp "$here/bundle/PackageContents.xml" "$out/"
for tfm in net48 net8.0-windows; do
  mkdir -p "$out/Contents/$tfm"
  cp -R "$here/bin/Release/$tfm/." "$out/Contents/$tfm/"
done

# the engine: the same Python package that runs as a web app, without tests, samples, caches and local data
engine="$out/Contents/engine"
mkdir -p "$engine"
cp -R "$repo/bimcheck" "$repo/rules" "$repo/regulation" "$repo/web" "$repo/pyproject.toml" "$engine/"
cp "$here/engine-requirements.txt" "$engine/"
find "$engine" -name __pycache__ -type d -prune -exec rm -rf {} +
rm -rf "$engine/web/vendor/three/examples" 2>/dev/null || true

echo
echo "Built: $out"
echo "Install: copy BimCheck.bundle to %ProgramData%\\Autodesk\\ApplicationPlugins\\ and restart AutoCAD."
echo "Engine needs Python 3.10+ with:  pip install -r \"$engine/engine-requirements.txt\"   (an embedded runtime is not bundled yet)"
