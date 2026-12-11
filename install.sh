#!/usr/bin/env bash
# Instala (se necessário) o .NET SDK 10 em ~/.dotnet, sem sudo, e restaura os pacotes NuGet.
# Uso: ./install.sh
set -euo pipefail
source "$(dirname "$0")/scripts/env.sh"
cd "$ROOT_DIR"

if find_dotnet; then
  echo "==> .NET SDK encontrado: $DOTNET ($("$DOTNET" --version))"
else
  echo "==> A instalar o .NET SDK ${SDK_CHANNEL} em $DOTNET_DIR ..."
  tmp="$(mktemp -d)"
  trap 'rm -rf "$tmp"' EXIT
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$tmp/dotnet-install.sh"
  bash "$tmp/dotnet-install.sh" --channel "$SDK_CHANNEL" --install-dir "$DOTNET_DIR"
  if [ "$(uname -s)" = "Darwin" ]; then
    # Overwriting a signed binary in place leaves a stale code-signature cache and macOS
    # kills it (exit 137). Giving it a fresh inode fixes that.
    cp "$DOTNET_DIR/dotnet" "$DOTNET_DIR/dotnet.new" && mv -f "$DOTNET_DIR/dotnet.new" "$DOTNET_DIR/dotnet"
  fi
  find_dotnet || { echo "ERRO: a instalação do .NET falhou." >&2; exit 1; }
  echo "==> Instalado: $("$DOTNET" --version)"
fi

if [ "$(uname -s)" = "Linux" ]; then
  cat <<'MSG'
==> Linux: o Avalonia precisa de algumas bibliotecas do sistema. Se a app não arrancar:
    Debian/Ubuntu: sudo apt install libicu-dev libfontconfig1 libx11-6 libice6 libsm6 libwebkit2gtk-4.1-0
    Fedora:        sudo dnf install libicu fontconfig libX11 libICE libSM webkit2gtk4.1
    (o WebKitGTK é usado pelo painel de pré-visualização web)
MSG
fi

echo "==> A restaurar pacotes NuGet ..."
"$DOTNET" restore TugaEdit.sln

echo
echo "Pronto. Próximos passos: ./build.sh  e  ./run.sh"
if [ "$DOTNET" = "$DOTNET_DIR/dotnet" ]; then
  echo "(Opcional) para usar 'dotnet' diretamente no terminal, adiciona ao teu ~/.zshrc ou ~/.bashrc:"
  echo "  export DOTNET_ROOT=\"$DOTNET_DIR\"; export PATH=\"\$DOTNET_ROOT:\$PATH\""
fi
