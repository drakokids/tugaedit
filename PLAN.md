# Tuga Edit — Plano

Origem: `docs/todolist.txt`. Cada fase termina com: testes a passar (`./build.sh` + `dotnet test`),
secção do manual escrita, README atualizado, textos nas 12 línguas (pt/en/es/it/de/fr + tuga.*).
Marcar `[x]` à medida que se faz.

## Decisões
- **Código (definições, erros, linter):** Language Server Protocol. Servidor por linguagem em
  `languages.json` (`"languageServer": { "command": "gopls", "args": [] }`). Sem servidor → a
  funcionalidade fica simplesmente indisponível para essa linguagem.
- **Configuração do projeto:** `.tugaedit/project.json` (comandos build/run, links Docs, ligações BD
  sem password). Ao criá-lo a app escreve também `.tugaedit/project.example.json` e sugere pôr
  `project.json` no `.gitignore` do projeto. Passwords ficam na SQLite local da app.
- **Git:** usa o `git` instalado (CLI, `--porcelain=v2`), não uma biblioteca: suporta tudo, respeita
  hooks, credenciais e config do utilizador.
- **BD:** Microsoft.Data.Sqlite (já temos), MySqlConnector, Npgsql (também CockroachDB),
  Microsoft.Data.SqlClient.

---

## Fase 1 — Editor: informação do ficheiro, menu Edit, ícones ✅
**Info do ficheiro (rodapé do editor)**
- [x] Barra no fundo de cada editor: linhas, caracteres, linhas vazias, linha:coluna, seleção.
- [x] Indicadores clicáveis (mudam por ficheiro): fim de linha **LF/CRLF/CR** (converte), **encoding**
      (UTF-8, UTF-8 BOM, UTF-16, ISO-8859-1, Windows-1252 — reabrir com / guardar com),
      **indentação** (detetada: tabs ou N espaços; mudar e reindentar), **ReadOnly** (cadeado;
      reflete atributo do ficheiro e permite alternar).
- [x] Ler/guardar preserva encoding, BOM e fim de linha originais (hoje `FileStore.WriteAllText`
      grava sempre UTF-8 sem BOM → passa a receber o `Encoding` do separador).
- Ficheiros: `EditorTabViewModel` (Encoding, LineEnding, Indent, IsReadOnly, estatísticas),
  `EditorView.axaml(.cs)`, `Core/Archives/FileStore.cs`, novo `Core/Text/TextFileInfo.cs`
  (deteção de encoding/EOL/indentação, testável sem UI).

**Menu Edit**
- [x] Undo, Redo, Cortar, Copiar, Colar, Selecionar tudo.
- [x] Procurar, Substituir, Procurar seguinte/anterior (SearchPanel do AvaloniaEdit), Ir para linha.
- [x] Procurar/substituir em ficheiros do projeto (lista de resultados, clique abre).
- [x] Modo coluna (seleção retangular — Alt+arrastar já suportado pelo AvaloniaEdit; adicionar toggle).
- [x] Linhas: limpar linhas vazias, remover espaços no fim, duplicar, apagar, mover cima/baixo,
      ordenar, remover duplicados, juntar.
- [x] Texto: MAIÚSCULAS/minúsculas/Title, comentar/descomentar (por linguagem em `languages.json`),
      indentar/desindentar.
- Implementação: comandos no `MainWindowViewModel` que atuam no editor ativo; operações de texto
  puras em `Core/Text/TextOperations.cs` (testes unitários); atalhos de teclado.

**Ícones no explorador**
- [x] Ícone por tipo de ficheiro (Go, PHP, JS/TS, C#, JSON, YAML, XML, Markdown, imagens, PDF, Office,
      zip, Makefile, Docker, git…) e por pasta especial (.git, node_modules, src, tests).
- [x] Ícones vetoriais (geometrias em `Assets/Icons.axaml`) + mapeamento extensão→ícone/cor em
      `file-types.json` (configurável, como o resto).
- Feito: `Core/Text/TextCodec.cs` (encoding/EOL/indentação), `Core/Text/TextOperations.cs`, `Core/Text/ProjectSearch.cs`,
  `Views/EditorActions.cs`, `MainWindowViewModel.Edit.cs`, `FindInFilesWindow`; manual em `docs/manual/{pt,en}/editor.md`;
  testes `TextCoreTests`, `EditorFeatureTests`.

## Fase 2 — Projeto: build/run configuráveis e menu Make ✅
- [x] `Core/Projects/ProjectConfig.cs` lê/grava `.tugaedit/project.json` (+ example).
- [x] Barra de ferramentas no topo: ▶ Executar, 🔨 Compilar, ■ Parar; menu **Executar** igual.
      Comandos configuráveis por projeto (vários perfis: "dev", "test", …) com pasta de trabalho e
      variáveis de ambiente; correm num separador de consola próprio (reutiliza `ConsoleViewModel`).
- [x] Sugestões automáticas ao abrir pasta: `go.mod` → go build/run; `package.json` → scripts npm;
      `*.sln/*.csproj` → dotnet; `composer.json` → scripts; Makefile → targets.
- [x] Janela de configuração dos comandos (Executar → Configurar…).
- [x] **Menu Make:** ao abrir pasta procura `Makefile`/`makefile`/`GNUmakefile`/`*.mk`; lê targets
      (ignora `.PHONY`, padrões `%`, variáveis); usa comentários `## descrição`; agrupa por ficheiro e
      por prefixo (`build-*`, `test-*`, `docker-*`). Clique corre `make <target>` na consola.
      Atualiza quando o Makefile muda (FileSystemWatcher).
- Ficheiros: novo `Core/Projects/MakefileParser.cs` (testes), `MainWindow.axaml` (toolbar + menus),
  `ProjectViewModel` (config + targets por projeto).
- Feito: `Core/Projects/{ProjectConfig,MakefileParser,ProjectDetector}.cs`, `MainWindowViewModel.Run.cs`,
  `RunConfigWindow`, tarefas na consola (`ConsoleViewModel.RunTask`/`StopTasks`); F5 / Mod+Shift+B / Shift+F5;
  manual em `docs/manual/{pt,en}/run.md`; testes `RunTests` + consola real em `ConsoleTests`.

## Fase 3 — Barra lateral com modos + página Docs ✅
- [x] Barra de atividade vertical (à esquerda) com: **Pasta**, **Commit**, **Docs**, **BD**.
      Modo guardado por projeto (`ProjectState`).
- [x] Pasta = explorador atual.
- [x] **Docs:** lista de links do projeto (em `project.json`), com tipo:
      - URL de documentação → copiar / pré-visualizar (painel web) / abrir no browser;
      - pasta local → abrir no explorador / no Finder;
      - URL de teste da app (ex.: `http://localhost:8080/admin`) → abrir no painel web ou browser.
      Adicionar/editar/remover/reordenar, grupos.
- Ficheiros: `MainWindow.axaml` (coluna esquerda passa a `ContentControl` por modo),
  novos `Views/Sidebar/*View.axaml`, `ViewModels/Sidebar/DocsViewModel.cs`.
- Feito: `ProjectLink`/`LinkKind` em `ProjectConfig` (`"links"`), `MainWindowViewModel.Sidebar.cs`, `LinkWindow`;
  Commit e BD mostram "em breve" até às fases 4 e 5; manual em `docs/manual/{pt,en}/sidebar.md`; testes `SidebarTests`.

## Fase 4 — Commit (Git) ✅
- [x] `Core/Git/GitClient.cs`: status (porcelain v2), diff, log, branches, ações; erros do git
      mostrados tal como vêm.
- [x] Lista de ficheiros alterados (staged / não staged / não seguidos) com checkbox para incluir no
      commit; clique abre o ficheiro editável como no modo Pasta.
- [x] **Diff anterior/agora:** vista lado a lado (HEAD vs atual) com linhas alteradas coloridas,
      editável no lado "agora"; diff de linhas próprio (Myers, `Core/Text/LineDiff.cs`) em vez do DiffPlex.
- [x] Commit: mensagem, amend, stage/unstage por ficheiro e por bloco (hunk).
- [x] **Histórico em árvore:** grafo de commits com linhas por branch (desenhado a partir de
      `git log --format=%H%x00%P%x00…`), detalhes do commit e ficheiros mudados.
- [x] **Ações visuais** (menu de contexto no grafo/branches): fetch, pull, push, criar/mudar/apagar
      branch, merge, rebase, cherry-pick, revert, tag, stash/pop, reset (soft/mixed/hard com
      confirmação). Ações destrutivas pedem sempre confirmação.
- Testes: repositórios git temporários criados nos testes.
- Feito: `Core/Git/{GitClient,GitModels,GitGraph}.cs`, `Core/Text/LineDiff.cs`, `GitViewModel` (página Commit),
  `GitHistoryTabViewModel` + `GitGraphCell`, modo comparação no `EditorView`; o git corre sem prompts
  (`GIT_TERMINAL_PROMPT=0`, ssh em batch mode salvo `core.sshCommand`); manual em `docs/manual/{pt,en}/git.md`;
  testes `GitCoreTests`, `GitAppTests` (repositórios reais) e capturas opcionais em `ScreenshotTests`.

## Fase 5 — BD ✅
- [x] Ligações por projeto (`project.json`, sem password; password guardada na BD local da app).
      Motores: SQLite, MySQL/MariaDB, PostgreSQL/CockroachDB, SQL Server.
- [x] Árvore do esquema (bases, tabelas, colunas, índices, views).
- [x] Editor de queries (AvaloniaEdit + `sql.xshd`), executar seleção/tudo, cancelar, histórico.
- [x] Resultados em grelha (limite de linhas configurável, copiar como CSV/JSON), nº de linhas
      afetadas, tempo. Confirmação antes de `DELETE/UPDATE` sem `WHERE` e `DROP/TRUNCATE`.
- Ficheiros: `Core/Database/IDbProvider.cs` + um provider por motor; `ViewModels/Sidebar/DbViewModel.cs`;
  a página de queries abre como separador.
- Testes: SQLite real; os outros com testes de integração opcionais (só correm se houver servidor).
- Feito: `Core/Database/{DbConnectionInfo,DbSchema,DbQueryRunner,SqlSafety}.cs` (drivers MySqlConnector, Npgsql,
  Microsoft.Data.SqlClient, Microsoft.Data.Sqlite; em vez de um `IDbProvider` por motor, um `switch` por motor nos
  poucos sítios onde o dialeto muda); passwords e histórico em `DbSecretsRepository` (migração v3 da BD da app);
  página BD na barra lateral (`MainWindowViewModel.Database.cs`, árvore preguiçosa), `DbQueryTabViewModel` +
  `DbQueryView` (AvaloniaEdit + DataGrid), `DbConnectionWindow`, `PasswordWindow`; cada separador mantém a sua
  ligação; GO separa lotes no SQL Server; manual `docs/manual/{pt,en}/database.md`; testes `DatabaseCoreTests`,
  `DatabaseAppTests` (SQLite real) e servidores opcionais via `TUGAEDIT_TEST_MYSQL/POSTGRES/SQLSERVER`.

## Fase 6 — Modos de vista + GUI em árvore (JSON, XML, YAML) ✅
- [x] Ícones no topo de cada editor: **Texto**, **GUI**, **Preview**, **Texto+Preview**,
      **GUI+Preview**. Modo por separador; só ativos os que o ficheiro suporta (GUI: json/xml/yaml,
      depois Go; Preview: o que o painel web/documentos já suporta). O painel de preview atual passa
      a ser controlado por estes modos.
- [x] **Editor em árvore:** nós com tipo e valor; editar valor/chave no local; adicionar, apagar,
      duplicar; drag & drop para mover/reordenar; texto e árvore sincronizados (undo comum).
- [x] Preservar formatação: alterações aplicadas como substituições no texto nas posições do nó,
      não reescrevendo o ficheiro inteiro (mantém comentários YAML/XML e indentação).
- Ficheiros: `Core/Structured/` (JSON via Utf8JsonReader com posições, XML via XmlReader com
  IXmlLineInfo, YAML via YamlDotNet parser com marks), `Views/TreeEditorView.axaml`.
- Feito: `Core/Structured/{StructuredNode,StructuredFormat,JsonStructure,YamlStructure,XmlStructure}.cs` (JSON e XML
  com parsers próprios com posições — aceitam comentários/JSONC; YAML sobre os eventos do parser YamlDotNet); cada
  operação (valor, nome, tipo, apagar, inserir, duplicar, mover) é texto → texto e a app aplica só a diferença numa
  substituição (undo comum). `EditorTabViewModel.ViewMode` + barra de modos no `EditorView`; o painel de preview
  segue o modo do separador ativo (só preview = painel no lugar do editor); `StructuredTreeViewModel` (filhos
  preguiçosos, expansão/seleção mantidas por nomes) e `TreeEditorView` (edição no local, menu, atalhos, drag & drop);
  manual `docs/manual/{pt,en}/view-modes.md`; testes `StructuredTests`, `ViewModeTests`.

## Fase 7 — LSP: ir para a definição e linter ✅
- [x] `Core/Lsp/LspClient.cs`: JSON-RPC por stdio (Content-Length), initialize, didOpen/didChange/
      didSave, um servidor por linguagem por projeto, reinício se morrer.
- [x] **Ir para definição:** Ctrl/Cmd+clique e F12 → abre o ficheiro e salta para a função;
      "Voltar" (histórico de navegação). Também: procurar referências, hover com assinatura/doc.
- [x] **Linter:** diagnósticos sublinhados (erro/aviso/info) no editor + painel **Problemas**
      (todos os ficheiros do projeto, clique salta). "Aplicar regras" = code actions/quick fixes e
      formatar documento/seleção. Config por linguagem em `languages.json` (servidor + settings,
      ex.: golangci-lint-langserver, eslint).
- [x] Settings: lista de servidores, estado (a correr/erro), botão reiniciar.
- Testes: cliente LSP contra um servidor falso em processo; teste opcional com gopls real.
- Feito: `Core/Lsp/{LspConnection,LspClient,LspManager,LspModels,LspServerConfig}.cs` (JSON-RPC com framing
  Content-Length; sincronização com o texto inteiro; servidor por (comando, raiz por `rootMarkers`); reinício até
  3× em 3 min; `CommandLocator` procura também em ~/go/bin, Homebrew, npm/nvm…); `"languageServers"` por linguagem em
  `languages.json` (gopls com formatOnSave, typescript-language-server, intelephense, pylsp, clangd, csharp-ls,
  vscode-*-language-server, yaml/bash); `MainWindowViewModel.Code.cs` (definição + voltar/avançar, referências,
  hover, problemas, correções rápidas com resolve/comandos/workspace/applyEdit, formatar), `DiagnosticRenderer`
  (sublinhados), `ProblemsPanel` (Problemas/Referências na zona da consola), menu *Código*, menu de contexto do editor,
  contadores na barra de estado, secção nas Definições; manual `docs/manual/{pt,en}/code.md`; testes `LspTests`
  (servidor falso em processo por pipes + gopls real com `TUGAEDIT_TEST_GOPLS=1`) e `CodeIntelligenceTests`.

## Recursos binários: .res e .icns ✅
- [x] `.res` do Windows (32 bits): ler/gravar (`Core/Resources/Win32ResFile.cs`), grupos de ícones/cursores
      (importar `.ico`/`.cur` ou imagem, exportar), `STRINGTABLE` por idioma, `VERSIONINFO`, manifesto/texto, hex.
- [x] `.res` binário do Godot (`RSRC`, formatos 3–6): só leitura, propriedades em árvore, `Image` sem compressão.
- [x] `.icns`: PNG, RGB+máscara (RLE), ARGB; gerar conjunto padrão, adicionar/substituir/remover, exportar PNG; TOC refeito.
- Feito: `Core/Imaging/{RgbaImage,PngCodec,DibCodec,IcoFile}.cs` (PNG, DIB e ICO próprios, redimensionar — sem UI,
  testável), `Core/Resources/*`, `ResourceTabViewModel` (+ `Win32ResTabViewModel`, `IcnsTabViewModel`,
  `GodotResTabViewModel`) e vistas; gravar/confirmar ao fechar no `MainWindowViewModel`; manual
  `docs/manual/{pt,en}/resources.md`; testes `ResourceCoreTests` (incl. `.res` do Free Pascal e `.icns` do sistema,
  se existirem) e `ResourceTabTests`.

## Chamadas API (estilo Postman) ✅
- [x] Página **API** na barra de atividade: coleções Postman v2.x da pasta do projeto (`.tugaedit/api/`), filtro,
      pastas, abrir/apagar; ambientes por projeto (secção `"api"` do `project.json`), escolhidos na página ou no separador.
- [x] Separador de pedido: método, URL, parâmetros, cabeçalhos, Bearer, corpo (JSON, formatar com variáveis),
      pré-visualização, enviar/cancelar, resposta (corpo formatado/cru, cabeçalhos, pedido enviado), copiar/gravar, cURL.
- [x] Variáveis `{{nome}}` + automáticas; ambiente protegido pede confirmação; login configurável (URL, corpo, campo
      do token) com token em memória renovado em 401; assinatura HMAC-SHA256 com cabeçalho configurável.
- [x] Gravar na coleção (mantém scripts/exemplos), gravar como novo / coleção nova, valores pessoais por ambiente.
- [x] Importar Swagger 2 / OpenAPI 3 (JSON ou YAML, por URL ou ficheiro) para uma coleção.
- Feito: `Core/Api/*` (`ApiText`, `PostmanCollections`, `SwaggerImport`, `ApiSender`, `ApiSettings`), `IApiStore` +
  `Data/ApiStore` (migração v4: `api_secrets`, `api_values`), `MainWindowViewModel.Api.cs`, `ApiRequestTabViewModel`,
  `ApiSettingsTabViewModel`, vistas `ApiRequestView`/`ApiSettingsView`; manual `docs/manual/{pt,en}/api.md`;
  testes `ApiCoreTests` e `ApiAppTests`. Baseado nas "Chamadas API" do DFMenu (ambientes deixam de ser fixos).

## Fase 8 — GUI de código em caixas (Go)
- [ ] Vista em caixas: uma caixa por tipo/função/método (assinatura + corpo recolhido), agrupadas por
      tipo recetor; símbolos e intervalos vindos do LSP (`textDocument/documentSymbol` do gopls).
- [ ] Drag & drop reordena funções (move o bloco de texto, incluindo comentários de doc).
- [ ] Edição no local do corpo de uma função (mini-editor AvaloniaEdit dentro da caixa); `gofmt`
      ao guardar via LSP formatting.
- [ ] Ligações visuais de chamadas entre funções do ficheiro (opcional, depois).
- Depois de Go: PHP, JS/TS, C#, Pascal (o mesmo mecanismo serve qualquer linguagem com LSP).

## Fase 9 — Manual
- [ ] `docs/manual/` em Markdown (pt e en), uma página por área: início, projetos, editor, menu Edit,
      modos de vista, GUI, Git, Docs, BD, build/run/make, LSP/linter, configuração (ficheiros em
      `config/`, `project.json`), atalhos.
- [ ] Ajuda → Manual abre o manual na app (pré-visualização Markdown existente).
- Escrito incrementalmente: cada fase acrescenta a sua secção; esta fase revê e completa.
