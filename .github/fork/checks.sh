#!/usr/bin/env bash
# The checks ai-ecoverse's shared pipeline runs for this fork on Linux:
# `checks.sh lint` and `checks.sh test`, through npm run lint and npm test.
# The Apple builds run in the fork workflow's macOS jobs.
set -euo pipefail
cd "$(dirname "$0")/../.."

# Crest's scripts are zsh. The org's cloud-run-job image has none and no
# usable sudo, so zsh comes from conda-forge through a pinned micromamba.
if ! command -v zsh >/dev/null; then
  if [ "$(id -u)" = 0 ]; then
    apt-get update -qq && apt-get install -y -qq zsh
  elif sudo -n true 2>/dev/null; then
    sudo apt-get update -qq && sudo apt-get install -y -qq zsh
  else
    micromamba_version=2.10.0-0
    micromamba_sha256=701f39c06f8e6a670a0e186c8479b9e5c0502a2f0cda6cef65d83bdd2875e8bd
    tools="${RUNNER_TEMP:-$HOME}/crest-zsh"
    mkdir -p "$tools/bin"
    curl -fsSL --retry 3 -o "$tools/bin/micromamba" \
      "https://github.com/mamba-org/micromamba-releases/releases/download/$micromamba_version/micromamba-linux-64"
    echo "$micromamba_sha256  $tools/bin/micromamba" | sha256sum -c - >/dev/null
    chmod +x "$tools/bin/micromamba"
    MAMBA_ROOT_PREFIX="$tools/root" "$tools/bin/micromamba" create -q -y -p "$tools/env" -c conda-forge zsh=5.9 >/dev/null
    export PATH="$tools/env/bin:$PATH"
  fi
fi
dotnet_root="${CREST_DOTNET_INSTALL_DIR:-$HOME/.dotnet}"
sdk_version=$(python3 -c 'import json; print(json.load(open("CrestCore/global.json"))["sdk"]["version"])')
if ! grep -q "^$sdk_version " <<<"$("$dotnet_root/dotnet" --list-sdks 2>/dev/null)"; then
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
