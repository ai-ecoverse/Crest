#!/usr/bin/env bash
# The checks ai-ecoverse's shared pipeline runs for this fork on Linux:
# `checks.sh lint` and `checks.sh test`, through npm run lint and npm test.
# The Apple builds run in the fork workflow's macOS jobs.
set -euo pipefail
cd "$(dirname "$0")/../.."

if ! command -v zsh >/dev/null; then
  if [ "$(id -u)" = 0 ]; then apt-get update -qq && apt-get install -y -qq zsh
  else sudo apt-get update -qq && sudo apt-get install -y -qq zsh
  fi
fi
dotnet_root="${CREST_DOTNET_INSTALL_DIR:-$HOME/.dotnet}"
if ! "$dotnet_root/dotnet" --list-sdks 2>/dev/null | grep -q "^$(python3 -c 'import json; print(json.load(open("CrestCore/global.json"))["sdk"]["version"])') "; then
  curl -fsSL --retry 3 https://dot.net/v1/dotnet-install.sh \
    | bash -s -- --jsonfile CrestCore/global.json --install-dir "$dotnet_root" --no-path
fi
export PATH="$dotnet_root:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

case "${1:-}" in
  lint)
    python3 Scripts/check-public-source.py
    python3 Scripts/audit-licenses.py
    python3 Scripts/check-architecture.py
    python3 Scripts/release_note_catalog.py
    if [ -n "${GITHUB_BASE_REF:-}" ]; then
      git fetch -q --no-tags --depth=2 origin "$GITHUB_SHA"
      python3 Scripts/release_note_catalog.py --pull-request HEAD^1
    fi
    Scripts/control-plane/lint-dotnet.sh
    ;;
  test)
    dotnet test CrestCore/tests/CrestCore.Tests/CrestCore.Tests.csproj --nologo
    python3 -m unittest discover -s Scripts/Tests
    ;;
  *)
    echo "usage: $0 lint|test" >&2
    exit 2
    ;;
esac
