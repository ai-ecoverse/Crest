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
the build at those copies, the fork's brand and its signing. The only upstream
file it touches is `project.yml`, which adds the brand to the iOS app target
and a build phase to the app and its share extension.

| | Crest | Sliccy Browser |
| --- | --- | --- |
| Name | Crest | Sliccy Browser |
| Bundle identifier | `com.pauldavis.crest` | `ai.sliccy.browser` (share extension `ai.sliccy.browser.share`) |
| Team | Paul Davis | `S8LB56P782` |
| iCloud container | `iCloud.com.pauldavis.crest` | `iCloud.ai.sliccy.browser` |
| Icon | Crest's, with alternates | `SliccyIcon`, no alternates, with a visionOS layered icon |
| Mark | Crest's paper banners | SLICC's cone, on an ink tile |
| Colors | Crest's cream, ink and blue | The SLICC website's near-blacks, off-white and red |
| Setup's steps | Sky, coral, sage and butter | Mint, strawberry, blueberry and mango |
| Display face | Allo | Space Grotesk |

## The brand

The brand comes from SLICC's website (`ai-ecoverse/slicc-website`): its dark
grounds, `#E0244F` for actions, its code green and highlight orange, Space
Grotesk, and the cone from SLICC's logos.

- `Sliccy.xcassets` holds the app icon, `SliccyPreview` (the icon as
  Settings and the Start Page draw it), `SliccyMark` (the cone) and
  `SliccyAccent`, the app's tint.
- `Resources/` holds Space Grotesk, under the SIL Open Font License.
- `Sources/` holds stand-ins for seven upstream files: the palette, the theme,
  the display face, the mark, the app icon, the app icon picker, which the
  build hides since there are no alternate icons, and the product identity,
  which names the app Sliccy Browser in About but keeps Crest's names for its
  folders and keychain entries. Each keeps its upstream
  type's name and members, so the rest of the app reads it unchanged.
  They compile only under the `SLICCY` condition `Sliccy.xcconfig` sets,
  and the xcconfig leaves the upstream files out with
  `EXCLUDED_SOURCE_FILE_NAMES`. `brand.py` records the hash of each upstream
  file and stops the build when upstream changes one: bring the change into
  its stand-in, then update the hash.
- The app's name in its strings: `brand.py strings`, a build phase that runs
  only when `SLICCY_BRAND` is `YES`, rewrites the built string tables of the
  app and the share extension, naming the app Sliccy Browser wherever a string
  of the catalog names Crest. Strings where Crest is a Space's emblem, such as
  Crest Studio or the Crest template, keep the word.

## Building

```sh
Fork/Sliccy/build-ios.sh device <udid>   # build and install on a device
ASC_KEY_ID=… ASC_ISSUER_ID=… Fork/Sliccy/build-ios.sh testflight
ASC_KEY_ID=… ASC_ISSUER_ID=… Fork/Sliccy/build-ios.sh testflight visionos
```

For the Simulator, write the generated files, then build with the xcconfig
and without signing:

```sh
python3 Fork/Sliccy/brand.py
xcodebuild -project Crest.xcodeproj -scheme CrestMobile -xcconfig Fork/Sliccy/Sliccy.xcconfig \
  -destination 'generic/platform=iOS Simulator' CODE_SIGNING_ALLOWED=NO build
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

- The `crest://` hand-off scheme, so on a device with both apps iOS may hand
  shared links to either.
- What the core names on its own: the default Space template keeps Crest's
  navy look, and the few labels the core sends as the bare word Crest, such
  as the sender of a page's alerts, keep it, since the word alone also names
  the emblem.
- The feedback link, which points at Crest's community.
- Setup's steps that bring tabs in from a Mac name Sliccy Browser on the Mac,
  which doesn't exist; Crest on a Mac syncs through Crest's iCloud container,
  which this build can't read.
