#!/usr/bin/env bash
# Builds Quick Send for Linux into linux/dist/linux-<arch>/. The result is
# self-contained: the computer it runs on doesn't need .NET.
#
# Building needs the .NET 10 SDK:
#   Ubuntu, Debian:  sudo apt install dotnet-sdk-10.0
#   Fedora:          sudo dnf install dotnet-sdk-10.0
#   Arch:            sudo pacman -S dotnet-sdk
#   anything else:   https://dotnet.microsoft.com/download
#
# Usage: ./build.sh [x64|arm64]     (default: this computer's)
set -euo pipefail
cd "$(dirname "$0")"

arch="${1:-}"
if [ -z "$arch" ]; then
    case "$(uname -m)" in
        x86_64 | amd64) arch=x64 ;;
        aarch64 | arm64) arch=arm64 ;;
        *) echo "Quick Send builds for x64 and arm64; this computer is $(uname -m)." >&2; exit 1 ;;
    esac
fi
case "$arch" in
    x64 | arm64) ;;
    *) echo "Usage: $0 [x64|arm64]" >&2; exit 2 ;;
esac

if ! command -v dotnet > /dev/null; then
    echo "Building needs the .NET 10 SDK, and 'dotnet' isn't on PATH." >&2
    echo "Install it (for example: sudo apt install dotnet-sdk-10.0), then run this again." >&2
    exit 1
fi

# No usage reports from the .NET tools or Avalonia's build step.
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 AVALONIA_TELEMETRY_OPTOUT=1

out="dist/linux-$arch"
rm -rf "$out"
dotnet publish ClaudeQuickSend.Linux.csproj -c Release -r "linux-$arch" --self-contained true \
    -p:PublishSingleFile=true -p:DebugType=none -o "$out"
cp install.sh claude-quick-send.svg "$out/"
chmod +x "$out/claude-quick-send" "$out/install.sh"

echo
echo "Built $(pwd)/$out"
echo "To install it for yourself: $out/install.sh"
