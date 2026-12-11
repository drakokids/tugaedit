#!/usr/bin/env bash
# Shared helper (sourced by install.sh / build.sh / run.sh).
# Finds a .NET 10 SDK (the app targets net10.0): first ~/.dotnet, then the system one.

export DOTNET_NOLOGO=1
export DOTNET_CLI_TELEMETRY_OPTOUT=1

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DOTNET_DIR="${DOTNET_INSTALL_DIR:-$HOME/.dotnet}"
SDK_CHANNEL=10.0

has_sdk()     { "$1" --list-sdks 2>/dev/null | grep -q "^${SDK_CHANNEL%%.*}\."; }
has_all()     { has_sdk "$1"; }

find_dotnet() {
  if [ -x "$DOTNET_DIR/dotnet" ] && has_all "$DOTNET_DIR/dotnet"; then
    export DOTNET_ROOT="$DOTNET_DIR"
    export PATH="$DOTNET_DIR:$PATH"
    DOTNET="$DOTNET_DIR/dotnet"
    return 0
  fi
  if command -v dotnet >/dev/null 2>&1 && has_all "$(command -v dotnet)"; then
    DOTNET="$(command -v dotnet)"
    return 0
  fi
  return 1
}

require_dotnet() {
  if ! find_dotnet; then
    echo "ERRO: .NET SDK ${SDK_CHANNEL} não encontrado. Corre primeiro ./install.sh" >&2
    exit 1
  fi
}
