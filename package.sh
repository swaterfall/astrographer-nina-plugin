#!/bin/sh
# Builds the plugin and zips what NINA needs into artifacts/AstrographerMobileNotifications-<version>.zip: the
# plugin's own two assemblies, never NINA's (NINA provides those), at the zip's root. NINA's plugin manager
# unzips it into a folder named after the plugin; by hand, unzip it into
# %LOCALAPPDATA%\NINA\Plugins\3.0.0\Astrographer Mobile Notifications\ and restart NINA. Prints the zip's
# SHA-256, which the plugin's manifest needs. Releases are built by .github/workflows/release.yml from their tag;
# a zip built here with changes not committed is named -dev, as its assemblies name a commit they aren't from.
set -e
cd "$(dirname "$0")"
dotnet test tests/Astrographer.Nina.Core.Tests < /dev/null
dotnet build src/Astrographer.Nina -c Release --no-incremental < /dev/null
out=src/Astrographer.Nina/bin/Release/net8.0-windows
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
commit=$(git rev-parse HEAD)
for dll in Astrographer.Nina.dll Astrographer.Nina.Core.dll; do
  grep -aqF "$version+$commit" "$out/$dll" || { echo "$dll wasn't built from $commit" >&2; exit 1; }
done
dev=
[ -z "$(git status --porcelain)" ] || dev=-dev
stage=artifacts/stage
zip="artifacts/AstrographerMobileNotifications-$version$dev.zip"
rm -rf "$stage" && mkdir -p "$stage"
cp "$out/Astrographer.Nina.dll" "$out/Astrographer.Nina.pdb" "$out/Astrographer.Nina.Core.dll" "$out/Astrographer.Nina.Core.pdb" "$stage/"
rm -f "$zip"
(cd "$stage" && zip -qX "../$(basename "$zip")" *)
echo "$zip"
shasum -a 256 "$zip" | cut -d' ' -f1 | tr a-f A-F
