#!/bin/zsh
# Builds Sliccy Browser, ai-ecoverse's iPhone, iPad and Apple Vision Pro build
# of this fork.
#
#   Fork/Sliccy/build-ios.sh device <udid>          build and install on a device
#   Fork/Sliccy/build-ios.sh testflight [visionos]  archive and upload to App Store Connect
#
# testflight uploads the iPhone and iPad app, or with visionos the Vision Pro
# app, which App Store Connect takes as a build of its own.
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
usage="usage: $0 device <udid> | testflight [visionos]"
[[ -n "$command" ]] || { print -u2 "$usage"; exit 2; }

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
    # <configuration>-iphoneos, or <configuration>-xros for a Vision Pro.
    xcrun devicectl device install app --device "$udid" \
      "$(print -r -- "$work"/dd/Build/Products/$configuration-*/Crest.app(N[1]))"
    ;;
  testflight)
    : "${ASC_KEY_ID:?set ASC_KEY_ID and ASC_ISSUER_ID to the App Store Connect API key that uploads}"
    : "${ASC_ISSUER_ID:?set ASC_ISSUER_ID}"
    case "${2:-ios}" in
      ios) platform=iOS upload_type=ios ;;
      visionos) platform=visionOS upload_type=visionos ;;
      *) print -u2 "$usage"; exit 2 ;;
    esac
    "$xcodebuild" "${common[@]}" -configuration Release -destination "generic/platform=$platform" -derivedDataPath "$work/dd" \
      SLICCY_SIGNING=appstore \
      -archivePath "$work/Sliccy.xcarchive" archive
    "$xcodebuild" -exportArchive -archivePath "$work/Sliccy.xcarchive" \
      -exportOptionsPlist Fork/Sliccy/ExportOptions.plist -exportPath "$work/export"
    xcrun altool --upload-app --type "$upload_type" --file "$(print -r -- "$work"/export/*.ipa(N[1]))" --apiKey "$ASC_KEY_ID" --apiIssuer "$ASC_ISSUER_ID"
    print "Uploaded $platform build $build_number to App Store Connect."
    ;;
  *)
    print -u2 "$usage"
    exit 2
    ;;
esac
