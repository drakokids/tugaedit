# Modos de vista e editor em árvore

Por cima de cada editor aparecem botões de **modo de vista**. Só aparecem nos ficheiros que têm mais do que uma
vista, e só os modos que o ficheiro suporta:

| Botão | Modo | Para quê |
|---|---|---|
| 📄 | **Texto** | O editor de texto normal. |
| 🌳 | **GUI** | O documento como uma árvore editável (JSON, YAML, XML e derivados: `.jsonc`, `.yml`, `.svg`, `.csproj`, `.axaml`…). |
| 👁 | **Só pré-visualização** | A pré-visualização ocupa o lugar do editor (Markdown, HTML, PHP, SVG). |
| ▥ | **Texto + pré-visualização** | Texto à esquerda, pré-visualização no painel da direita. |
| ▥ | **GUI + pré-visualização** | Árvore e pré-visualização (ficheiros com as duas: `.svg`, `.xhtml`). |

O modo é **por separador**. *Ver → Pré-visualização* (e o ✕ do painel) liga e desliga a pré-visualização do
separador ativo, mantendo Texto ou GUI. A última escolha fica como predefinição para os ficheiros que abrires a
seguir. Ligações abertas a partir da página *Docs* continuam a usar o painel como antes.

## Editor em árvore (GUI)
Cada linha mostra o **nome** (chave, `[índice]` numa lista, `@atributo` ou elemento XML), o **valor** colorido pelo
tipo e, à direita, o **tipo** (texto, número, sim/não, nulo, objeto, lista, elemento, atributo).

- **Editar no local:** duplo clique no nome ou no valor (ou **F2** para o nome, **Enter** para o valor). **Enter**
  grava, **Esc** cancela, **Shift+Enter** acrescenta uma linha ao valor. Um número inválido ou um nome repetido é
  recusado com uma mensagem e o texto fica como estava.
- **Sim/não:** a caixa de verificação troca o valor (ou **Enter**).
- **Menu de contexto:** mudar nome, editar valor, *Mudar tipo ▸*, *Adicionar dentro ▸* / *Adicionar a seguir ▸*
  (escolhes o tipo; o novo nó fica logo em edição), *Duplicar* (Ctrl/Cmd+D), *Mover para cima / baixo*
  (Alt+↑ / Alt+↓), *Apagar* (Delete) e *Ver no texto* (volta ao modo Texto com o cursor no nó).
- **Arrastar e largar:** larga em cima/em baixo de uma linha para pôr antes/depois, ou no meio de um objeto, lista
  ou elemento para o pôr lá dentro. Só são aceites destinos que fazem sentido (um campo com nome não entra numa
  lista; atributos ficam com atributos).
- **Expandir tudo / Recolher tudo** na barra da árvore.

### Texto e árvore são o mesmo documento
A árvore não reescreve o ficheiro: cada alteração muda **só os caracteres desse nó**, por isso comentários, ordem,
aspas e indentação ficam como estavam. Cada alteração é **um passo de desfazer** — Ctrl/Cmd+Z desfaz tanto o que
fizeste no texto como na árvore. O que escreves no modo Texto aparece na árvore quando voltas (ou logo, se estiver
visível), mantendo o que estava expandido e selecionado.

Se o texto tiver um erro de sintaxe, a árvore mostra a **última versão válida**, esbatida e só de leitura, com a
linha e a descrição do erro. Corrige no modo Texto e a árvore volta a ficar editável. Separadores só de leitura
mostram a árvore sem deixar editar.

### Particularidades
- **JSON:** aceita comentários e vírgulas finais (JSONC). Novos campos seguem o espaçamento já usado no ficheiro.
- **YAML:** estilos em bloco e em linha (`{a: 1}`, `[1, 2]`); textos com várias linhas são escritos como blocos `|`.
  As aspas originais são mantidas. Com vários documentos (`---`) a árvore mostra só o primeiro; âncoras e
  `*alias` aparecem mas não se editam.
- **XML:** os atributos aparecem primeiro (`@nome`), depois os elementos e o texto. Um elemento só com texto
  mostra esse texto como valor. Os nomes são validados e os valores escapados (`&lt;`, `&amp;`, …).
