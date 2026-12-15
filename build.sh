#!/usr/bin/env bash
# Builds UberDisk for Linux.
#   ./build.sh            quick build into ./publish and start it (needs the .NET 10 SDK)
#   ./build.sh --no-run   quick build only
#   ./build.sh release    the GitHub download: tests, then a self-contained dist/uberdisk_<version>_amd64.deb
set -euo pipefail
cd "$(dirname "$0")"

if ! command -v dotnet >/dev/null 2>&1; then
  if [ -x "$HOME/.dotnet/dotnet" ]; then
    export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"
  else
    echo "The .NET SDK is not installed. Get it with: sudo apt install dotnet-sdk-10.0" >&2
    exit 1
  fi
fi

app=src/UberDisk.Avalonia/UberDisk.Avalonia.csproj

if [ "${1:-}" != "release" ]; then
  dotnet publish "$app" -c Release -o publish
  echo
  echo "Built: $PWD/publish/UberDisk"
  [ "${1:-}" = "--no-run" ] || exec ./publish/UberDisk
  exit 0
fi

command -v dpkg-deb >/dev/null 2>&1 || { echo "dpkg-deb is missing. Install it with: sudo apt install dpkg" >&2; exit 1; }

version_of() { sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$1" | head -1; }
version=$(version_of "$app")
wpf_version=$(version_of src/UberDisk.App/UberDisk.App.csproj)
[ -n "$version" ] || { echo "No <Version> in $app" >&2; exit 1; }
if [ "$version" != "$wpf_version" ]; then
  echo "Versions differ: Avalonia $version, WPF $wpf_version. Set the same <Version> in both app projects." >&2
  exit 1
fi

dotnet test -c Release

rm -rf dist
root=dist/deb
lib=$root/usr/lib/uberdisk
dotnet publish "$app" -c Release -r linux-x64 --self-contained -p:UberDiskRelease=true -o "$lib"
# Only used for LTTng tracing; it needs liblttng-ust, which isn't a dependency.
rm -f "$lib/libcoreclrtraceptprovider.so"

mkdir -p "$root/usr/bin" "$root/usr/share/applications" "$root/usr/share/doc/uberdisk" "$root/DEBIAN"
ln -s ../lib/uberdisk/UberDisk "$root/usr/bin/uberdisk"
cp packaging/linux/uberdisk.desktop "$root/usr/share/applications/uberdisk.desktop"
cp packaging/linux/copyright "$root/usr/share/doc/uberdisk/copyright"
cp packaging/linux/notices/*.txt "$root/usr/share/doc/uberdisk/"
for png in packaging/linux/icons/*.png; do
  n=$(basename "$png" .png)
  mkdir -p "$root/usr/share/icons/hicolor/${n}x${n}/apps"
  cp "$png" "$root/usr/share/icons/hicolor/${n}x${n}/apps/uberdisk.png"
done

find "$root" -type d -exec chmod 755 {} +
find "$root" -type f -exec chmod 644 {} +
chmod 755 "$lib/UberDisk"
find "$lib" -name '*.so' -exec chmod 755 {} +

size=$(du -sk --exclude=DEBIAN "$root" | cut -f1)
sed -e "s/@VERSION@/$version/" -e "s/@INSTALLED_SIZE@/$size/" packaging/linux/control.in > "$root/DEBIAN/control"

deb=dist/uberdisk_${version}_amd64.deb
dpkg-deb --build --root-owner-group "$root" "$deb"
echo
echo "Built: $PWD/$deb ($(du -h "$deb" | cut -f1))"
