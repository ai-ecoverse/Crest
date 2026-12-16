# Sliccy Browser

Sliccy Browser is ai-ecoverse's iPhone, iPad and Apple Vision Pro build of this
fork. It runs
the fork's code under its own name, icon, bundle identifier, signing team and
iCloud container, as [TRADEMARKS.md](../../TRADEMARKS.md) asks of a modified
build. It is based on Crest, and is not affiliated with or endorsed by Crest
or Paul Davis.

Upstream's files stay as they are: `brand.py` copies the iOS app's and share
extension's `Info.plist` and entitlements into `.generated/` with the fork's
values, and `Sliccy.xcconfig`, passed to `xcodebuild` with `-xcconfig`, points
the build at those copies, the `SliccyIcon` icon and the fork's signing. The
only upstream file it touches is `project.yml`, which adds the icon catalog to
the iOS app target.

| | Crest | Sliccy Browser |
| --- | --- | --- |
| Name | Crest | Sliccy Browser |
| Bundle identifier | `com.pauldavis.crest` | `ai.sliccy.browser` (share extension `ai.sliccy.browser.share`) |
| Team | Paul Davis | `S8LB56P782` |
| iCloud container | `iCloud.com.pauldavis.crest` | `iCloud.ai.sliccy.browser` |
| Icon | Crest's, with alternates | `SliccyIcon`, no alternates, with a visionOS layered icon |

## Building

```sh
Fork/Sliccy/build-ios.sh device <udid>   # build and install on a device
ASC_KEY_ID=… ASC_ISSUER_ID=… Fork/Sliccy/build-ios.sh testflight
ASC_KEY_ID=… ASC_ISSUER_ID=… Fork/Sliccy/build-ios.sh testflight visionos
```

`testflight` archives, exports with `ExportOptions.plist` and uploads with
`altool`, authenticated by the App Store Connect API key in
`~/.appstoreconnect/private_keys/AuthKey_<ASC_KEY_ID>.p8`. `BUILD_NUMBER` sets
the build number; by default it's the UTC time, so each upload is newer than
the last. Set `SLICCY_WEB_BROWSER=1` once Apple has granted the team the
Default Web Browser entitlement for `ai.sliccy.browser`: without it WKWebView
gives pages no service workers, which SLICC needs.

## Apple Vision Pro

The iOS app target also builds for visionOS, natively rather than as the iPad
app in compatibility mode. `testflight visionos` archives that build and
uploads it as a visionOS build of the same app; App Store Connect takes it
once the app record lists visionOS as a platform, which is added there once.
`device` installs on a paired Vision Pro as it does on an iPhone.

.NET has no visionOS runtime, so the visionOS build links the iOS NativeAOT
core against the iOS SDK and `Scripts/control-plane/package-apple-core.py`
marks the library as built for visionOS. What visionOS lacks, the app goes
without there: Apple Translation, the web browser passkey manager, the
default-browser status, haptics and Liquid Glass, which the system's material
stands in for.

## Signing

The build signs manually, so it needs no account signed in to Xcode. The
signing Mac needs the team's Apple Development and Apple Distribution
identities in its keychain and these profiles in
`~/Library/Developer/Xcode/UserData/Provisioning Profiles`:

| Profile | Type | App ID |
| --- | --- | --- |
| Sliccy Browser Development | iOS App Development | `ai.sliccy.browser` |
| Sliccy Browser Share Development | iOS App Development | `ai.sliccy.browser.share` |
| Sliccy Browser App Store | App Store | `ai.sliccy.browser` |
| Sliccy Browser Share App Store | App Store | `ai.sliccy.browser.share` |

The app's App ID has iCloud (CloudKit, with the `iCloud.ai.sliccy.browser`
container) and Push Notifications. A development profile lists the devices it
installs on, so a new device needs the profile made again. Profiles expire
after a year. Each profile covers iOS and visionOS alike.

## What's still Crest's

The app's own screens, onboarding and help still say Crest in places, and its
`crest://` hand-off scheme is Crest's, so on a device with both apps iOS may
hand shared links to either.
