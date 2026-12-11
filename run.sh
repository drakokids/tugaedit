#!/usr/bin/env bash
# Arranca a aplicação.
# Uso: ./run.sh [Debug|Release] [-- argumentos para a app]
set -euo pipefail
source "$(dirname "$0")/scripts/env.sh"
require_dotnet
cd "$ROOT_DIR"

CONFIG="Debug"
case "${1:-}" in
  [Dd]ebug)   CONFIG="Debug"; shift ;;
  [Rr]elease) CONFIG="Release"; shift ;;
esac
[ "${1:-}" = "--" ] && shift

exec "$DOTNET" run --project src/TugaEdit.App -c "$CONFIG" -- "$@"
