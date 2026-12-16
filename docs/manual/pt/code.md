# Código: definições, problemas e correções (LSP)

A Tuga Edit fala com **servidores de linguagem** (Language Server Protocol), os mesmos que outros editores usam.
Cada linguagem tem os seus em `languages.json`; quando abres um ficheiro dessa linguagem, o servidor arranca
sozinho (um por projeto) e fica a saber de tudo o que escreves, mesmo antes de gravar.

| Linguagem | Servidor configurado | Instalar |
|---|---|---|
| Go | `gopls` (formata ao gravar) | `go install golang.org/x/tools/gopls@latest` |
| JavaScript / TypeScript | `typescript-language-server` | `npm i -g typescript typescript-language-server` |
| PHP | `intelephense` | `npm i -g intelephense` |
| Python | `pylsp` | `pip install python-lsp-server` |
| C / C++ | `clangd` | pacote `clangd` / LLVM |
| C# | `csharp-ls` | `dotnet tool install -g csharp-ls` |
| HTML, CSS, JSON | `vscode-html/css/json-language-server` | `npm i -g vscode-langservers-extracted` |
| YAML | `yaml-language-server` | `npm i -g yaml-language-server` |
| Shell | `bash-language-server` | `npm i -g bash-language-server` |

Se um servidor não estiver instalado, a linguagem funciona na mesma, só sem estas funções. O programa é procurado
no `PATH` e nas pastas habituais (`~/go/bin`, Homebrew, npm/nvm, `~/.local/bin`, `~/.cargo/bin`,
`~/.dotnet/tools`…), porque as apps abertas pelo Dock/menu Iniciar não recebem o `PATH` do terminal.

## Navegar
- **Ir para a definição:** **F12** ou **Ctrl+clique** (**Cmd+clique** no macOS) num nome. Abre o ficheiro e põe o
  cursor na definição. Com várias definições, aparecem na lista de baixo.
- **Voltar / Avançar:** **Alt+←** / **Alt+→** (no macOS **Ctrl+-** / **Ctrl+Shift+-**) regressa ao sítio de onde
  saltaste.
- **Procurar referências:** **Shift+F12** lista todos os usos no painel de baixo; um clique abre cada um.
- **Hover:** pára o rato sobre um nome para ver a assinatura e a documentação, e os problemas daquele sítio.

Também estão no menu **Código** e no menu de contexto do editor (botão direito).

## Problemas
Os erros e avisos dos servidores aparecem **sublinhados** no texto (vermelho = erro, laranja = aviso, azul =
informação, pontilhado = sugestão) e no painel **Problemas** (**Ctrl/Cmd+Shift+M**, ou clica nos contadores
⛔ ⚠ ℹ na barra de estado). O painel mostra os problemas de todos os ficheiros que os servidores analisaram (o
gopls, por exemplo, analisa o pacote inteiro); clica numa linha para lá ir. **F8** / **Shift+F8** salta para o
problema seguinte / anterior do ficheiro. O botão *Consola* volta a mostrar a consola no mesmo sítio.

Linters que tenham servidor LSP juntam-se aos da linguagem: acrescenta-os à lista `languageServers` (por exemplo
`golangci-lint-langserver` para Go, ou o servidor do ESLint para JavaScript).

## Correções rápidas e formatação
- **Correções rápidas** (**Ctrl+.** / **Cmd+.**): menu com o que o servidor propõe para o sítio do cursor ou
  para a seleção — corrigir um erro, organizar imports, extrair função… A sugestão preferida tem ★. Correções
  noutros ficheiros abrem-nos num separador (alterados, por gravar).
- **Formatar documento** (**Shift+Alt+F**) e **Formatar seleção** usam o formatador do servidor, com a
  indentação do ficheiro. Cada formatação é um passo de desfazer.
- **Formatar ao gravar:** ligado para Go (`"formatOnSave": true`); podes ligar noutras linguagens.

## Configuração
Em `languages.json` (na pasta de configuração), cada linguagem pode ter `"languageServers"`:

```json
{ "id": "go", "name": "Go", "extensions": [".go"], "syntax": "go.xshd",
  "languageServers": [
    { "command": "gopls", "rootMarkers": ["go.work", "go.mod"], "formatOnSave": true,
      "settings": { "gopls": { "staticcheck": true } } },
    { "command": "golangci-lint-langserver",
      "initializationOptions": { "command": ["golangci-lint", "run", "--output.json.path=stdout", "--show-stats=false"] } }
  ] }
```

- `command`, `args`: o programa (nome ou caminho completo) e os argumentos (muitos precisam de `--stdio`).
- `rootMarkers`: ficheiros que marcam a raiz; o servidor trabalha na pasta mais próxima acima do ficheiro que
  tenha um deles (senão, na pasta do projeto).
- `settings`: o que o servidor recebe quando pede configuração; `initializationOptions`: enviado ao arrancar.
- `env`: variáveis de ambiente; `languageIds`: extensão → id LSP, quando o automático não serve
  (`".vue": "vue"`); `name`: nome mostrado nas Definições.

Em **Definições → Servidores de linguagem** vês cada servidor (linguagem, pasta, estado, mensagem de erro) com
**Reiniciar**; também podes desligar todos. Um servidor que morre é reiniciado sozinho (até 3 vezes em 3 minutos);
**Código → Reiniciar servidores de linguagem** reinicia todos (útil depois de instalar um).
