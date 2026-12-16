#!/bin/zsh
# Builds Sliccy Browser, ai-ecoverse's iPhone and iPad build of this fork.
#
#   Fork/Sliccy/build-ios.sh device <udid>   build and install on a device
#   Fork/Sliccy/build-ios.sh testflight      archive and upload to App Store Connect
#
# Signing uses the team's named profiles (see README.md), installed in
# ~/Library/Developer/Xcode/UserData/Provisioning Profiles. The upload uses
# the App Store Connect API key ASC_KEY_ID of issuer ASC_ISSUER_ID, read from
# ~/.appstoreconnect/private_keys/AuthKey_<id>.p8. BUILD_NUMBER sets CFBundleVersion (default:
# the UTC time, so each upload is newer than the last). SLICCY_WEB_BROWSER=1
# keeps the Default Web Browser entitlement, once Apple has granted it.
# CONFIGURATION=Debug builds a device build whose pages Web Inspector can
# attach to (default: Release). The build products are deleted afterwards.
set -euo pipefail

repository_root="${0:A:h:h:h}"
cd "$repository_root"
command=${1:-}
[[ -n "$command" ]] || { print -u2 "usage: $0 device <udid> | testflight"; exit 2; }

python3 Fork/Sliccy/brand.py ${SLICCY_WEB_BROWSER:+--web-browser}

work="$(mktemp -d "${TMPDIR:-/tmp}/sliccy-build.XXXXXX")"
trap 'rm -rf "$work"' EXIT
configuration="${CONFIGURATION:-Release}"
build_number="${BUILD_NUMBER:-$(date -u +%y%m%d%H%M)}"
# The xcodebuild on PATH may be a wrapper that adds its own derived data path.
xcodebuild=/usr/bin/xcodebuild
common=(-project Crest.xcodeproj -scheme CrestMobile
  -xcconfig Fork/Sliccy/Sliccy.xcconfig
  CURRENT_PROJECT_VERSION="$build_number")

case "$command" in
  device)
    udid=${2:?usage: $0 device <udid>}
    "$xcodebuild" "${common[@]}" -configuration "$configuration" -destination "id=$udid" -derivedDataPath "$work/dd" \
      SLICCY_SIGNING=development build
    xcrun devicectl device install app --device "$udid" "$work/dd/Build/Products/$configuration-iphoneos/Crest.app"
    ;;
  testflight)
    : "${ASC_KEY_ID:?set ASC_KEY_ID and ASC_ISSUER_ID to the App Store Connect API key that uploads}"
    : "${ASC_ISSUER_ID:?set ASC_ISSUER_ID}"
    "$xcodebuild" "${common[@]}" -configuration Release -destination 'generic/platform=iOS' -derivedDataPath "$work/dd" SLICCY_SIGNING=appstore \
      -archivePath "$work/Sliccy.xcarchive" archive
    "$xcodebuild" -exportArchive -archivePath "$work/Sliccy.xcarchive" \
      -exportOptionsPlist Fork/Sliccy/ExportOptions.plist -exportPath "$work/export"
    xcrun altool --upload-app --type ios --file "$(print -r -- "$work"/export/*.ipa(N[1]))" --apiKey "$ASC_KEY_ID" --apiIssuer "$ASC_ISSUER_ID"
    print "Uploaded build $build_number to App Store Connect."
    ;;
  *)
    print -u2 "usage: $0 device <udid> | testflight"
    exit 2
    ;;
esac
