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
#
# With an Entra client ID, from SLICCY_INTUNE_CLIENT_ID or Fork/Sliccy/Intune/client-id,
# the build links Microsoft Intune: it generates SliccyIntune.xcodeproj from
# Fork/Sliccy/Intune/project.yml and builds that instead of Crest.xcodeproj.
set -euo pipefail

repository_root="${0:A:h:h:h}"
cd "$repository_root"
command=${1:-}
[[ -n "$command" ]] || { print -u2 "usage: $0 device <udid> | testflight"; exit 2; }

intune_client_id="${SLICCY_INTUNE_CLIENT_ID:-$(cat Fork/Sliccy/Intune/client-id 2>/dev/null || true)}"
branding=(${SLICCY_WEB_BROWSER:+--web-browser})
[[ -n "$intune_client_id" ]] && branding+=(--intune-client-id "$intune_client_id")
python3 Fork/Sliccy/brand.py "${branding[@]}"
project=Crest.xcodeproj
if [[ -n "$intune_client_id" ]]; then
  Fork/Sliccy/Intune/fetch-sdk.sh
  xcodegen generate --spec Fork/Sliccy/Intune/project.yml --project . --project-root .
  project=SliccyIntune.xcodeproj
fi

work="$(mktemp -d "${TMPDIR:-/tmp}/sliccy-build.XXXXXX")"
print "Build products in $work"
build_number="${BUILD_NUMBER:-$(date -u +%y%m%d%H%M)}"
# The xcodebuild on PATH may be a wrapper that adds its own derived data path.
xcodebuild=/usr/bin/xcodebuild
common=(-project "$project" -scheme CrestMobile -configuration Release
  -xcconfig Fork/Sliccy/Sliccy.xcconfig
  CURRENT_PROJECT_VERSION="$build_number")

case "$command" in
  device)
    udid=${2:?usage: $0 device <udid>}
    "$xcodebuild" "${common[@]}" -destination "id=$udid" -derivedDataPath "$work/dd" SLICCY_SIGNING=development build
    xcrun devicectl device install app --device "$udid" "$work/dd/Build/Products/Release-iphoneos/Crest.app"
    ;;
  testflight)
    : "${ASC_KEY_ID:?set ASC_KEY_ID and ASC_ISSUER_ID to the App Store Connect API key that uploads}"
    : "${ASC_ISSUER_ID:?set ASC_ISSUER_ID}"
    "$xcodebuild" "${common[@]}" -destination 'generic/platform=iOS' -derivedDataPath "$work/dd" SLICCY_SIGNING=appstore \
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
