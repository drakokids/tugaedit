#!/usr/bin/env bash
# Compila a solução e corre os testes.
# Uso: ./build.sh [Debug|Release] [--no-test]
set -euo pipefail
source "$(dirname "$0")/scripts/env.sh"
require_dotnet
cd "$ROOT_DIR"

CONFIG="Debug"
RUN_TESTS=1
for arg in "$@"; do
  case "$arg" in
    [Dd]ebug)   CONFIG="Debug" ;;
    [Rr]elease) CONFIG="Release" ;;
    --no-test)  RUN_TESTS=0 ;;
    *) echo "Argumento desconhecido: $arg (uso: ./build.sh [Debug|Release] [--no-test])" >&2; exit 2 ;;
  esac
done

echo "==> Build ($CONFIG)"
"$DOTNET" build TugaEdit.sln -c "$CONFIG"

if [ "$RUN_TESTS" = 1 ]; then
  echo "==> Testes"
  "$DOTNET" test TugaEdit.sln -c "$CONFIG" --no-build
fi
