#!/usr/bin/env python3
"""Write Sliccy Browser's Info.plist and entitlements files from Crest's own.

Crest's iOS app and share extension keep their files; this copies them into
Fork/Sliccy/.generated with the fork's name, iCloud container and capabilities,
so each build follows upstream's current keys. Sliccy.xcconfig names the
copies. Pass --web-browser once Apple has granted the team the Default Web
Browser entitlement for ai.sliccy.browser, and --intune-client-id with the
app's Entra client ID for the build that links Microsoft Intune, which adds the
settings, URL schemes and keychain groups the Intune App SDK and MSAL read.
"""

import argparse
import plistlib
from pathlib import Path

NAME = "Sliccy Browser"
BUNDLE = "ai.sliccy.browser"
CONTAINER = "iCloud.ai.sliccy.browser"
# MSAL's broker schemes, and the schemes the Intune App SDK asks iOS about:
# its own for the web, Edge and Outlook, and the mobile threat defense apps an
# organization may require.
INTUNE_QUERIED_SCHEMES = (
    "msauthv2", "msauthv3", "http-intunemam", "https-intunemam", "microsoft-edge-http-intunemam",
    "microsoft-edge-https-intunemam", "ms-outlook-intunemam", "smart-ns", "zips", "lacoonsecurity", "wandera",
    "lookoutwork-ase", "skycure", "betteractiveshield", "smsec", "mvisionmobile", "scmx", "intunemam-mtd",
)
INTUNE_KEYCHAIN_GROUPS = ("com.microsoft.intune.mam", "com.microsoft.adalcache")
ROOT = Path(__file__).resolve().parents[2]
OUT = Path(__file__).resolve().parent / ".generated"

# Usage descriptions and other strings people read, which name the app.
READABLE_KEYS = ("CFBundleDisplayName", "CFBundleName")


def renamed(value):
    if isinstance(value, str):
        return value.replace("Crest", NAME)
    if isinstance(value, list):
        return [renamed(item) for item in value]
    if isinstance(value, dict):
        return {key: renamed(item) if key != "CFBundleURLSchemes" else item for key, item in value.items()}
    return value


def app_info():
    info = plistlib.loads((ROOT / "CrestMobile/Configuration/CrestMobile-Info.plist").read_bytes())
    for key, value in list(info.items()):
        if key in READABLE_KEYS or key.endswith("UsageDescription"):
            info[key] = renamed(value)
    info["CFBundleURLTypes"] = renamed(info["CFBundleURLTypes"])
    info["CrestCloudKitContainerIdentifier"] = CONTAINER
    return info


def with_intune(info, client_id):
    """The app's Info.plist as the Intune App SDK needs it: multi-identity,
    signing in through MSAL with the app's own Entra registration, each URL
    scheme with the -intunemam twin the SDK opens it under, and a scene
    configuration the SDK can protect."""
    redirect = f"msauth.{BUNDLE}"
    info["IntuneMAMSettings"] = {
        "ADALClientId": client_id,
        "ADALRedirectUri": f"{redirect}://auth",
        "MultiIdentity": True,
        # The core saves Spaces while the device is locked, so the SDK may
        # protect their files no further than until the first unlock.
        "MaxFileProtectionLevel": "NSFileProtectionCompleteUntilFirstUserAuthentication",
        # The browser's web views open web links themselves.
        "WebViewHandledURLSchemes": ["http", "https"],
    }
    types = info["CFBundleURLTypes"] + [{
        "CFBundleTypeRole": "Editor", "CFBundleURLName": f"{NAME} Microsoft sign-in", "CFBundleURLSchemes": [redirect],
    }]
    for url_type in types:
        schemes = url_type["CFBundleURLSchemes"]
        url_type["CFBundleURLSchemes"] = schemes + [f"{scheme}-intunemam" for scheme in schemes
                                                    if not scheme.endswith("-intunemam")]
    info["CFBundleURLTypes"] = types
    queried = info.get("LSApplicationQueriesSchemes", [])
    queried = queried + [f"{scheme}-intunemam" for scheme in queried] + list(INTUNE_QUERIED_SCHEMES)
    info["LSApplicationQueriesSchemes"] = list(dict.fromkeys(queried))
    manifest = info.setdefault("UIApplicationSceneManifest", {})
    if not manifest.get("UISceneConfigurations"):
        manifest["UISceneConfigurations"] = {
            "UIWindowSceneSessionRoleApplication": [{"UISceneConfigurationName": "Default Configuration"}],
        }
    return info


def with_intune_keychain(entitlements):
    groups = entitlements.get("keychain-access-groups", [])
    entitlements["keychain-access-groups"] = groups + [f"$(AppIdentifierPrefix){group}" for group in INTUNE_KEYCHAIN_GROUPS
                                                       if f"$(AppIdentifierPrefix){group}" not in groups]
    return entitlements


def extension_info():
    info = plistlib.loads((ROOT / "CrestShareExtension/Info.plist").read_bytes())
    info["CFBundleDisplayName"] = NAME
    return info


def app_entitlements(web_browser):
    entitlements = plistlib.loads((ROOT / "CrestMobile/Configuration/CrestMobile.entitlements").read_bytes())
    entitlements["com.apple.developer.icloud-container-identifiers"] = [CONTAINER]
    if web_browser:
        entitlements["com.apple.developer.web-browser"] = True
    else:
        entitlements.pop("com.apple.developer.web-browser", None)
    return entitlements


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--web-browser", action="store_true",
                        help="keep the Default Web Browser entitlement, once Apple has granted it")
    parser.add_argument("--intune-client-id", metavar="ID",
                        help="configure the build that links Microsoft Intune with this Entra client ID")
    arguments = parser.parse_args()
    OUT.mkdir(exist_ok=True)
    info, entitlements = app_info(), app_entitlements(arguments.web_browser)
    if arguments.intune_client_id:
        info, entitlements = with_intune(info, arguments.intune_client_id), with_intune_keychain(entitlements)
    files = {
        "Crest-Info.plist": info,
        "Crest.entitlements": entitlements,
        "CrestShareExtension-Info.plist": extension_info(),
        "CrestShareExtension.entitlements": {},
    }
    for name, contents in files.items():
        (OUT / name).write_bytes(plistlib.dumps(contents))
    print(f"Wrote {', '.join(files)} to {OUT.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
