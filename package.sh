#!/bin/sh
# Builds the plugin and zips what NINA needs into artifacts/AstrographerMobileNotifications-<version>.zip: the
# plugin's own two assemblies, never NINA's (NINA provides those), at the zip's root. NINA's plugin manager
# unzips it into a folder named after the plugin; by hand, unzip it into
# %LOCALAPPDATA%\NINA\Plugins\3.0.0\Astrographer Mobile Notifications\ and restart NINA. Prints the zip's
# SHA-256, which the plugin's manifest needs.
set -e
cd "$(dirname "$0")"
dotnet test tests/Astrographer.Nina.Core.Tests < /dev/null
dotnet build src/Astrographer.Nina -c Release < /dev/null
out=src/Astrographer.Nina/bin/Release/net8.0-windows
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
stage=artifacts/stage
zip="artifacts/AstrographerMobileNotifications-$version.zip"
rm -rf "$stage" && mkdir -p "$stage"
cp "$out/Astrographer.Nina.dll" "$out/Astrographer.Nina.pdb" "$out/Astrographer.Nina.Core.dll" "$out/Astrographer.Nina.Core.pdb" "$stage/"
rm -f "$zip"
(cd "$stage" && zip -qX "../$(basename "$zip")" *)
echo "$zip"
shasum -a 256 "$zip" | cut -d' ' -f1 | tr a-f A-F
