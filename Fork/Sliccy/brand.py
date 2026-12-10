#!/usr/bin/env python3
"""Write Sliccy Browser's Info.plist and entitlements files from Crest's own.

Crest's iOS app and share extension keep their files; this copies them into
Fork/Sliccy/.generated with the fork's name, iCloud container and capabilities,
so each build follows upstream's current keys. Sliccy.xcconfig names the
copies. Pass --web-browser once Apple has granted the team the Default Web
Browser entitlement for ai.sliccy.browser.
"""

import argparse
import plistlib
from pathlib import Path

NAME = "Sliccy Browser"
CONTAINER = "iCloud.ai.sliccy.browser"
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
    arguments = parser.parse_args()
    OUT.mkdir(exist_ok=True)
    files = {
        "Crest-Info.plist": app_info(),
        "Crest.entitlements": app_entitlements(arguments.web_browser),
        "CrestShareExtension-Info.plist": extension_info(),
        "CrestShareExtension.entitlements": {},
    }
    for name, contents in files.items():
        (OUT / name).write_bytes(plistlib.dumps(contents))
    print(f"Wrote {', '.join(files)} to {OUT.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
