# Sliccy Browser

Sliccy Browser is ai-ecoverse's iPhone and iPad build of this fork. It runs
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
| Icon | Crest's, with alternates | `SliccyIcon`, no alternates |

## Building

```sh
Fork/Sliccy/build-ios.sh device <udid>   # build and install on a device
ASC_KEY_ID=… ASC_ISSUER_ID=… Fork/Sliccy/build-ios.sh testflight
```

`testflight` archives, exports with `ExportOptions.plist` and uploads with
`altool`, authenticated by the App Store Connect API key in
`~/.appstoreconnect/private_keys/AuthKey_<ASC_KEY_ID>.p8`. `BUILD_NUMBER` sets
the build number; by default it's the UTC time, so each upload is newer than
the last. Set `SLICCY_WEB_BROWSER=1` once Apple has granted the team the
Default Web Browser entitlement for `ai.sliccy.browser`: without it WKWebView
gives pages no service workers, which SLICC needs.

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
after a year.

## What's still Crest's

The app's own screens, onboarding and help still say Crest in places, and its
`crest://` hand-off scheme is Crest's, so on a device with both apps iOS may
hand shared links to either.

## Microsoft Intune

A build with an Entra client ID links the Intune App SDK and MSAL, so an
organization that manages its people's apps with Intune can manage Sliccy
Browser too. The client ID comes from `SLICCY_INTUNE_CLIENT_ID` or from
`Fork/Sliccy/Intune/client-id`; without one the build is the one above, with no
Intune at all.

```sh
SLICCY_INTUNE_CLIENT_ID=… Fork/Sliccy/build-ios.sh device <udid>
```

`build-ios.sh` then fetches the SDK release `Intune/fetch-sdk.sh` pins into
`Fork/Sliccy/.vendor`, generates `SliccyIntune.xcodeproj` from
`Intune/project.yml` (Crest's project with the SDK, MSAL and `Intune/Sources`
compiled under `SLICCY_INTUNE`), and builds that. `brand.py --intune-client-id`
adds what the SDK reads: `IntuneMAMSettings` with multi-identity, the MSAL
redirect `msauth.ai.sliccy.browser://auth`, the `-intunemam` twin of each URL
scheme, the schemes the SDK queries, a scene configuration, and the
`com.microsoft.intune.mam` and `com.microsoft.adalcache` keychain groups.

The Entra app registration needs the iOS redirect URI above for the bundle
identifier `ai.sliccy.browser` and the delegated permission
`DeviceManagementManagedApps.ReadWrite` of Microsoft Mobile Application
Management. An organization consents to the app and adds `ai.sliccy.browser`
to an app protection policy before its accounts count as managed.

### The Work Space

Settings offers **Sign In with Work Account**. Once Intune enrolls the account
and its organization targets it with policy, the device gets a Work Space; an
account the organization doesn't manage gets none, and the account is removed
again. The Work Space:

- keeps everything the core holds of it in its own directory,
  `Spaces/<ID>/` beside the session file, which Intune protects for the
  account, as it does the Space's website data and the downloads it keeps in
  that directory instead of the Downloads folder the Files app shows;
- never syncs, joins no group, and no tab or folder moves into it or out of it;
- runs each window that shows it under the account's policy, while every other
  Space and private browsing run unmanaged, and opens links from the
  organization's managed apps;
- goes, with everything it kept, when the person removes the account, the
  organization wipes it, or Intune no longer manages the account.

Web pages keep their website data in WebKit's store for the Space's profile,
which WebKit writes from its own processes, as Microsoft Edge's does on iOS.
The share extension doesn't link the SDK yet.
