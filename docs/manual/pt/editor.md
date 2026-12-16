# Editor

Atalhos: **Mod** é `Cmd` no macOS e `Ctrl` no Windows/Linux.

## Rodapé do editor

Cada editor tem um rodapé com a informação do ficheiro:

| À esquerda | |
|---|---|
| `120 linhas · 3 400 caracteres · 15 vazias` | estatísticas (caracteres sem contar fins de linha; vazias = só espaços) |
| `Ln 12, Col 5 (8 selecionados)` | posição do cursor e tamanho da seleção |
| `COLUNA` | aparece quando o modo coluna está ligado |

À direita, clicáveis:

- **Indentação** (`Espaços: 4` / `Tabs (4)`): detetada a partir do conteúdo do ficheiro; se não houver indentação,
  usa a da linguagem (`tabSize` / `useSpaces` em `languages.json`). Escolher *Converter para 2/4/8 espaços* ou
  *Converter para tabs* reescreve a indentação de todas as linhas (Mod+Z anula de uma vez) e passa a ser a usada
  pela tecla Tab.
- **Codificação** (`UTF-8`, `UTF-8 BOM`, `UTF-16 LE/BE`, `ISO-8859-1`, `ISO-8859-15`, `Windows-1252`):
  - é detetada ao abrir: BOM → essa codificação; sem BOM, UTF-8 se for válido, senão Windows-1252;
  - *Guardar com a codificação* — o ficheiro passa a ser gravado assim no próximo Guardar. Se houver caracteres que
    não existem nessa codificação (ex.: `€` em ISO-8859-1) a app avisa antes de gravar;
  - *Reabrir com a codificação* — volta a ler o ficheiro do disco com outra codificação. Serve para corrigir texto
    como `aÃ§Ã£o` (um ficheiro UTF-8 lido como Windows-1252) ou o contrário.
- **Fim de linha** (`LF`, `CRLF`, `CR`, ou `Misto` quando o ficheiro mistura vários): escolher um converte todas as
  linhas. Novas linhas usam o mesmo fim de linha das existentes.
- **Cadeado (só leitura)**: aceso quando o ficheiro está protegido contra escrita. Clicar muda o atributo do
  próprio ficheiro no disco (no macOS/Linux, a permissão de escrita). Ficheiros dentro de `.zip`/`.7z` e ficheiros
  novos só ficam trancados no editor. Um ficheiro só de leitura não pode ser guardado por cima — usa
  *Guardar como* ou destranca-o.

Guardar escreve sempre o ficheiro com a codificação, o BOM e os fins de linha que tinha (ou os que escolheste).

## Menu Editar

| Comando | Atalho | O que faz |
|---|---|---|
| Anular / Refazer | Mod+Z / Mod+Shift+Z (macOS), Ctrl+Y | |
| Cortar / Copiar / Colar / Selecionar tudo | Mod+X / C / V / A | |
| Procurar... | Mod+F | barra de procura no editor (maiúsculas, palavra inteira, expressões regulares); começa com o texto selecionado |
| Substituir... | Mod+Alt+F (macOS), Ctrl+H | a mesma barra com substituição |
| Procurar seguinte / anterior | F3 / Shift+F3 | |
| Procurar em ficheiros... | Mod+Shift+F | janela que procura em todos os ficheiros de texto do projeto (ver abaixo) |
| Ir para linha... | Ctrl+G | `12` ou `12:5` (linha:coluna) |
| Modo coluna | Alt+Shift+C | seleções de várias linhas passam a retângulo: escrever altera todas as linhas ao mesmo tempo. Alt+arrastar com o rato faz o mesmo sem ligar o modo |

**Linhas** — trabalham nas linhas da seleção, ou na linha do cursor:

| Comando | Atalho |
|---|---|
| Duplicar linha / seleção (uma seleção dentro de uma linha duplica só o texto) | Mod+Shift+D |
| Apagar linha | Mod+Shift+K |
| Mover para cima / baixo | Alt+↑ / Alt+↓ |
| Juntar linhas (sem seleção junta com a linha seguinte) | Mod+J |

Estes trabalham na seleção ou, **sem seleção, no ficheiro todo**: limpar linhas vazias, remover espaços no fim,
ordenar A→Z / Z→A (ignora maiúsculas, segue as regras do idioma do sistema: `Água` fica entre `abelha` e `banana`),
remover linhas duplicadas (mantém a primeira).

**Texto** — MAIÚSCULAS (Mod+Shift+U), minúsculas, Primeira Maiúscula (na seleção, ou na palavra do cursor);
comentar/descomentar (Mod+/) com a sintaxe da linguagem (`lineComment` / `blockComment` em `languages.json`:
`//`, `#`, `--`, `<!-- -->`…); indentar / desindentar (Tab / Shift+Tab).

Cada comando é um único passo de anular.

## Procurar em ficheiros

*Editar → Procurar em ficheiros* (Mod+Shift+F) procura em todos os ficheiros de texto da pasta do projeto. Ficam
de fora as pastas de controlo de versões, dependências e compilação (`.git`, `node_modules`, `bin`, `obj`, `dist`,
`build`, `target`, `.venv`…) e ficheiros com mais de 5 MB; a procura para ao fim de 5000 resultados.

- Opções: maiúsculas/minúsculas, palavra inteira, expressão regular.
- Ficheiros abertos são procurados com o texto que está no editor (mesmo por guardar).
- Duplo clique (ou Enter) num resultado abre o ficheiro com o cursor no sítio.
- **Substituir tudo** pede confirmação. Nos ficheiros abertos a alteração fica no editor por guardar (podes anular);
  os restantes são gravados logo, cada um na sua codificação. Ficheiros só de leitura são saltados.
  Em expressões regulares, `$1`, `$2`… na substituição inserem os grupos.

## Ícones do explorador

Cada ficheiro mostra uma etiqueta colorida (`GO`, `PHP`, `JS`, `{}`, `YML`, `PDF`…) e certas pastas têm cor
própria (`src`, `tests`, `docs`, `node_modules`…). Tudo vem de `"icons"` em `file-types.json`:

```jsonc
"icons": {
  "files":      { ".go": ["GO", "#00ADD8"], "Dockerfile": ["DKR", "#2496ED"] },  // nome exato ou extensão
  "categories": { "Image": ["IMG", "#26A69A"] },                                 // quando não há extensão
  "folders":    { "src": "#42A5F5" },
  "defaultFolder": "#C09553"
}
```

A procura é: nome exato do ficheiro, depois a extensão mais comprida, depois a categoria; sem correspondência, um
ícone de ficheiro simples. A etiqueta fica com letra escura sobre cores claras.
