# tugaedit
The best multi editor in the world.... well, if not the best at least the funiest :-)

Editor de ficheiros / IDE customizável, multiplataforma (Windows, macOS, Linux).

Próximas funcionalidades e estado: ver [PLAN.md](PLAN.md).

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
- **Recursos `.res` e ícones `.icns`** num editor próprio: `.res` do Windows (rc, windres, Delphi, Lazarus/FPC, Go)
  com pré-visualização de ícones, cursores, bitmaps e imagens, e edição de tabelas de textos, informação de versão,
  manifesto e texto; adicionar/substituir/exportar/mudar nome/remover recursos (um `.ico` ou qualquer imagem vira
  grupo de ícones). `.res` binários do Godot em árvore, só leitura. `.icns`: todos os tamanhos, gerar o conjunto a
  partir de uma imagem, adicionar/substituir/remover tamanhos, exportar PNG.
  Manual: [docs/manual/pt/resources.md](docs/manual/pt/resources.md).
- **Arquivos `.zip` e `.7z`** aparecem no explorador como pastas: clicar num ficheiro lá dentro mostra-o em
  pré-visualização, "Editar" abre-o e Guardar regrava o arquivo (primeiro num ficheiro temporário, depois troca, para
  nunca ficar meio escrito). O `.7z` é regravado num bloco LZMA único; arquivos com palavra-passe não são suportados.
- Painel de pré-visualização à direita (escondível) para Markdown, HTML/CSS e PHP, atualizado enquanto se escreve.
  Blocos ```` ```mermaid ```` no Markdown são desenhados como diagramas ([mermaid](https://mermaid.js.org) 12.4.1,
  incluído na app em `Assets/Web/`, funciona offline).
  O botão ⛶ no topo do painel (ou *Ver → Pré-visualização em ecrã inteiro*) mostra a pré-visualização em ecrã
  inteiro para apresentar a alguém; continua a seguir o editor e Esc fecha.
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
- **Rodapé do editor**: linhas, caracteres, linhas vazias, posição do cursor e, clicáveis, a indentação (converter
  para 2/4/8 espaços ou tabs), a codificação (guardar com / reabrir com UTF-8, UTF-8 BOM, UTF-16, ISO-8859-1/15,
  Windows-1252), o fim de linha (LF/CRLF/CR) e o cadeado de **só leitura** (muda o atributo do ficheiro). Cada ficheiro
  é guardado com a codificação, BOM e fins de linha com que foi aberto.
- Menu **Editar**: anular/refazer, cortar/copiar/colar, procurar/substituir (com expressões regulares), **procurar e
  substituir em todos os ficheiros** do projeto, ir para linha, **modo coluna**, duplicar/apagar/mover linhas,
  juntar, limpar linhas vazias e espaços no fim, ordenar, remover duplicados, MAIÚSCULAS/minúsculas, comentar
  (sintaxe de cada linguagem em `languages.json`) e indentar. Manual: [docs/manual/pt/editor.md](docs/manual/pt/editor.md).
- **Ícones** no explorador por tipo de ficheiro e pastas especiais (configuráveis em `file-types.json`).
- **Executar / Compilar / Parar** (barra no topo, menu *Executar*; F5, Ctrl/Cmd+Shift+B, Shift+F5): perfis por
  projeto em `.tugaedit/project.json` (comando de compilar e de executar, pasta de trabalho, variáveis de ambiente),
  com sugestões automáticas para Go, npm/pnpm/yarn/bun, .NET, PHP/Laravel/Symfony, Cargo, Django e make. Cada comando
  corre na sua consola, que é reutilizada (Ctrl+C e volta a correr). Ao guardar escreve também `project.example.json`
  (sem valores das variáveis) e oferece pôr `project.json` no `.gitignore`.
- Menu **Make** com os targets dos `Makefile`/`*.mk` do projeto (descrições `## …`, agrupados por prefixo); atualiza
  sozinho quando o Makefile muda. Manual: [docs/manual/pt/run.md](docs/manual/pt/run.md).
- **Barra de atividade** à esquerda com as páginas *Pasta* (explorador), *Commit*, *Docs*, *Base de dados* e *Chamadas API*
  (cada projeto lembra a sua). Em **Docs** ficam os links do projeto (`.tugaedit/project.json`), em grupos:
  documentação (copiar, pré-visualizar no painel, abrir no browser), pastas (mostrar no explorador, abrir no
  sistema) e URLs da app em teste (pré-visualizar, que dá para pôr em ecrã inteiro, ou abrir no browser).
  Manual: [docs/manual/pt/sidebar.md](docs/manual/pt/sidebar.md).
- **Commit (git)**: branch atual com ↑↓ em relação ao remoto, pull/push/fetch, stash, nova branch; lista de
  alterações em que a caixa marcada é "vai no próximo commit"; mensagem, *corrigir o último commit* (amend).
  Clicar num ficheiro abre-o **lado a lado com o HEAD** (linhas alteradas coloridas, lado direito editável) e
  permite incluir ou retirar só o **bloco** onde está o cursor. O separador **Histórico** mostra o grafo de todas
  as branches, branches/remotos/tags/stashes e os ficheiros de cada commit; o menu de contexto faz checkout,
  branch/tag aqui, merge, rebase, cherry-pick, revert e reset (o que destrói trabalho pede confirmação).
  Usa o `git` instalado; os erros aparecem como o git os escreve. Manual: [docs/manual/pt/git.md](docs/manual/pt/git.md).
- **Código (LSP)**: servidores de linguagem configurados em `languages.json` (gopls, typescript-language-server,
  intelephense, pylsp, clangd, csharp-ls, …), um por projeto, arrancados quando abres um ficheiro. Ir para a
  definição (F12 / Ctrl·Cmd+clique) e voltar, procurar referências (Shift+F12), hover com documentação, problemas
  sublinhados e no painel *Problemas* (F8 salta entre eles), correções rápidas (Ctrl/Cmd+.), formatar documento /
  seleção (e ao gravar, em Go). Estado e reinício em *Definições*. Manual: [docs/manual/pt/code.md](docs/manual/pt/code.md).
- **Modos de vista** por separador (botões no topo do editor): Texto, GUI, só pré-visualização, Texto +
  pré-visualização e GUI + pré-visualização — só os que o ficheiro suporta. **GUI** = editor em árvore para JSON,
  YAML e XML: editar nomes e valores no local, mudar tipo, adicionar, duplicar, apagar, mover (Alt+↑↓ ou arrastar).
  Cada alteração muda só os caracteres do nó (comentários e formatação ficam) e é um passo de desfazer partilhado
  com o texto. Manual: [docs/manual/pt/view-modes.md](docs/manual/pt/view-modes.md).
- **Base de dados**: ligações do projeto a SQLite, MySQL/MariaDB, PostgreSQL/CockroachDB e SQL Server (em
  `.tugaedit/project.json`, sem password — a password fica na base de dados local da app). Árvore com esquemas,
  tabelas, views, colunas e índices; separador de queries com SQL colorido, executar seleção/tudo (Ctrl/Cmd+Enter),
  cancelar, histórico, grelha de resultados com limite de linhas, copiar como CSV/JSON, linhas afetadas e tempo.
  Pede confirmação antes de `DELETE`/`UPDATE` sem `WHERE`, `DROP` e `TRUNCATE`.
  Manual: [docs/manual/pt/database.md](docs/manual/pt/database.md).
- **Chamadas API** (estilo Postman): pedidos em coleções Postman em `.tugaedit/api/` (partilháveis por git),
  ambientes configuráveis (Local / Testes / Produção por omissão; cor, variáveis `{{nome}}`, ambiente *protegido*
  que pede confirmação antes de POST/PUT/PATCH/DELETE), login automático com token renovado em 401 (URL, corpo e
  campo do token configuráveis), assinatura HMAC-SHA256 por cabeçalho, pré-visualização do pedido, resposta com
  JSON formatado, cabeçalhos e pedido enviado, valores pessoais por ambiente, copiar como cURL e importar
  Swagger/OpenAPI (JSON ou YAML). Passwords, segredos e variáveis secretas ficam na base de dados local da app.
  Manual: [docs/manual/pt/api.md](docs/manual/pt/api.md).

## Configuração do editor
Na primeira execução os ficheiros por omissão são copiados para a pasta `config/` dos dados da app
(no macOS `~/Library/Application Support/TugaEdit/config`). Podem ser editados à vontade
(**Definições > Recarregar** aplica as alterações sem reiniciar). Quando uma versão nova da app traz ficheiros por
omissão diferentes, os que não editaste são atualizados sozinhos e os que editaste ficam como estão
(a barra de estado avisa). `TUGAEDIT_DATA_DIR` muda a pasta de dados (usado pelos testes):

| Ficheiro | Conteúdo |
|---|---|
| `themes/dark.json`, `themes/light.json` | fonte, tamanho, cores do editor e cor de cada tipo de token |
| `languages.json` | extensões de cada linguagem, ficheiro de sintaxe, tabulação, comentários, fonte e cores por linguagem |
| `syntax/*.xshd` | regras de realce de sintaxe (formato XSHD do AvaloniaEdit) |
| `file-types.json` | que extensões são imagem, vídeo, áudio, 3D, etc., e os ícones do explorador |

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
# capturas de ecrã dos ecrãs principais (renderização real com Skia):
TUGAEDIT_TEST_SCREENSHOTS=/tmp/shots dotnet test --filter ScreenshotTests
# testes com servidores reais (opcionais; JSON da ligação com "password"):
TUGAEDIT_TEST_MYSQL='{"host":"localhost","user":"root","database":"test","password":"..."}' dotnet test --filter DatabaseCoreTests
# com o gopls real instalado:
TUGAEDIT_TEST_GOPLS=1 dotnet test --filter LspTests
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
