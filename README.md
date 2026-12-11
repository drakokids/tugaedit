# tugaedit
The best multi editor in the world.... well, if not the best at least the funiest :-)

Editor de ficheiros / IDE customizável, multiplataforma (Windows, macOS, Linux).

## Stack
- .NET 10 (LTS) / C# 12
- [Avalonia 12](https://avaloniaui.net/) com tema Fluent
- [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) como editor de código
- `Avalonia.Controls.WebView` (motor web do sistema: WebView2 / WKWebView / WebKitGTK) + Markdig para o painel de pré-visualização
- RoyalTerminal (consola com PTY nativo)
- CommunityToolkit.Mvvm (MVVM) + Microsoft.Extensions.DependencyInjection
- SQLite embebido (`Microsoft.Data.Sqlite`) para definições, ficheiros recentes e histórico local

## Funcionalidades
- Explorador de pastas: **um clique** abre o ficheiro no separador de pré-visualização (sempre o primeiro, substituído no
  clique seguinte); o botão **Editar** ou **duplo clique** passa-o a separador editável.
- Ficheiros de texto editam-se na app; imagens, vídeo, áudio, 3D, documentos, etc. abrem na app escolhida em
  **Definições > Aplicações externas** (ou na app por omissão do sistema).
- Realce de sintaxe para Go, Pascal, C, C++, C#, Java, JavaScript/TypeScript, CSS, HTML, PHP, JSON, XML, Markdown,
  Python, SQL, Shell, YAML, INI, TOML, Twig, Makefile (`.mk`, `Makefile`), módulos Go (`go.mod`, `go.sum`) e ficheiros
  de texto do Godot (`.tscn`, `.tres`, `project.godot`, `*.import`). Ficheiros `.lock` usam a sintaxe certa pelo nome
  (`composer.lock` → JSON, `yarn.lock` → YAML, `Cargo.lock` e os restantes → TOML).
- **Pré-visualização de documentos** no separador de pré-visualização: PDF (páginas desenhadas pelo PDFium, só as
  visíveis, com zoom), Word `.docx`, Excel `.xlsx` (um separador por folha) e RTF (convertidos para HTML). Duplo clique
  ou "Abrir na app externa" abre-os na aplicação configurada. Também funciona para documentos dentro de `.zip`/`.7z`.
- **Arquivos `.zip` e `.7z`** aparecem no explorador como pastas: clicar num ficheiro lá dentro mostra-o em
  pré-visualização, "Editar" abre-o e Guardar regrava o arquivo (primeiro num ficheiro temporário, depois troca, para
  nunca ficar meio escrito). O `.7z` é regravado num bloco LZMA único; arquivos com palavra-passe não são suportados.
- Painel de pré-visualização à direita (escondível) para Markdown, HTML/CSS e PHP, atualizado enquanto se escreve.
- Menu **Interface**: idioma (PT, EN, ES, IT, DE, FR) e **Tuga Mode**: cada idioma tem as suas frases rebeldes
  (`Localization/Strings/tuga.<idioma>.json`).
- Fechar um separador (ou a app) com alterações pergunta se queres guardar.
- **Consola** em baixo com vários separadores (Ctrl+\` mostra/esconde, Ctrl+Shift+\` nova consola): terminal real
  (PTY + emulador VT via [RoyalTerminal](https://github.com/royalapplications/RoyalTerminal)), por isso cores, `vim`,
  `htop` e prompts interativos funcionam. Abre na pasta do explorador; `exit` fecha o separador.
- **Vários projetos** abertos ao mesmo tempo: o botão no canto superior esquerdo lista-os e troca de projeto
  (pasta, separadores e consolas de cada um; as consolas dos outros continuam a correr). Abrir uma pasta pergunta
  se substitui o projeto atual ou abre mais um. Os projetos e ficheiros abertos voltam ao reabrir a app.
- **Recentes** (ficheiros e pastas) na barra lateral, em *Ficheiro → Abrir recente* e, só pastas, no botão de projetos.
- Tamanho da letra da app, do editor e da consola, cada um em separado, em *Definições*.

## Configuração do editor
Na primeira execução os ficheiros por omissão são copiados para a pasta `config/` dos dados da app
(no macOS `~/Library/Application Support/TugaEdit/config`). Podem ser editados à vontade
(**Definições > Recarregar** aplica as alterações sem reiniciar). Quando uma versão nova da app traz ficheiros por
omissão diferentes, os que não editaste são atualizados sozinhos e os que editaste ficam como estão
(a barra de estado avisa). `TUGAEDIT_DATA_DIR` muda a pasta de dados (usado pelos testes):

| Ficheiro | Conteúdo |
|---|---|
| `themes/dark.json`, `themes/light.json` | fonte, tamanho, cores do editor e cor de cada tipo de token |
| `languages.json` | extensões de cada linguagem, ficheiro de sintaxe, tabulação, fonte e cores por linguagem |
| `syntax/*.xshd` | regras de realce de sintaxe (formato XSHD do AvaloniaEdit) |
| `file-types.json` | que extensões são imagem, vídeo, áudio, 3D, etc. |

Notas para editar `.xshd`: escapar `#` fora de classes como `\#`; usar grupos com nome para referências
(`(?<x>..)\k<x>`) em vez de `\1`.

O PHP da pré-visualização usa o executável `php` do sistema (configurável nas Definições).

## Primeira utilização
Os scripts instalam localmente (sem admin/sudo) o .NET SDK 10, se não existir, e tratam do resto.

| | macOS / Linux | Windows |
|---|---|---|
| Instalar .NET + restaurar pacotes | `./install.sh` | `install.bat` |
| Compilar + testes | `./build.sh [Debug\|Release] [--no-test]` | `build.bat [Debug\|Release] [--no-test]` |
| Arrancar a app | `./run.sh [Debug\|Release]` | `run.bat [Debug\|Release]` |

O SDK local fica em `~/.dotnet` (macOS/Linux) ou `%LOCALAPPDATA%\Microsoft\dotnet` (Windows);
pode ser alterado com a variável `DOTNET_INSTALL_DIR`. Se o sistema já tiver o SDK 10, é usado esse.

Com o `dotnet` no PATH, os comandos equivalentes são:
```sh
dotnet restore
dotnet build
dotnet run --project src/TugaEdit.App
dotnet test
```

Publicar um executável self-contained:
```sh
dotnet publish src/TugaEdit.App -c Release -r osx-arm64  --self-contained
dotnet publish src/TugaEdit.App -c Release -r win-x64    --self-contained
dotnet publish src/TugaEdit.App -c Release -r linux-x64  --self-contained
```

## Migrações
Para alterar o esquema, acrescentar um novo passo ao array `Steps` em
`src/TugaEdit.Data/Migrations/Migrator.cs`. Nunca editar passos já existentes.
