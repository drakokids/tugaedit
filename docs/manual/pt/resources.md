# Ficheiros de recursos (.res) e ícones Apple (.icns)

Estes ficheiros binários abrem num editor próprio da app, como os de texto: **um clique** mostra-os no separador de
pré-visualização, **duplo clique** (ou **Editar**) abre-os num separador normal. A primeira alteração passa o
separador de pré-visualização a separador normal. **Guardar** (Ctrl/Cmd+S), **Guardar como** e a pergunta ao fechar
funcionam como nos ficheiros de texto; *Executar/Compilar* também grava estes separadores antes de correr.

O tipo de `.res` é reconhecido pelo conteúdo:

| Conteúdo | Editor |
|---|---|
| Recursos Windows compilados (rc.exe, windres, Delphi, Lazarus/Free Pascal, `rsrc` do Go…) | Editável |
| Recurso binário do Godot 3/4 (`RSRC`) | Só leitura |
| Outra coisa | Pré-visualização de ficheiro binário, como antes |

## Recursos Windows (.res)
À esquerda, os recursos agrupados por tipo (`GROUP_ICON`, `VERSIONINFO`, `MANIFEST`, `STRINGTABLE`, `BITMAP`,
`RCDATA`, tipos com nome próprio…), cada um com o **nome** (`MAINICON` ou um número `#1`) e o **idioma**
(`1033 en-US`, `0 neutro`). À direita, o recurso selecionado:

- **Ícones e cursores** (`GROUP_ICON`, `GROUP_CURSOR`): todas as imagens do grupo com tamanho, profundidade de cor,
  formato (BMP ou PNG) e, nos cursores, o *hotspot*. As imagens `ICON`/`CURSOR` de cada grupo não aparecem à parte.
- **Bitmaps** e imagens guardadas em `RCDATA` (PNG, JPEG, GIF, BMP, ICO — comum em Lazarus e Delphi): a imagem.
- **Tabela de textos** (`STRINGTABLE`): uma tabela por idioma com *ID* e *Texto*, editável na grelha; *Adicionar
  texto* usa o primeiro id livre. Um id inválido ou repetido aparece em baixo e não é aplicado até ser corrigido.
  (No ficheiro os textos estão em blocos de 16; a app reconstrói os blocos sozinha.)
- **Informação de versão** (`VERSIONINFO`): versão do ficheiro e do produto (até quatro números, `1.2.0.15`), o
  idioma/página de código da tabela (`040904B0` = inglês, Unicode; `081604B0` = português) e os campos
  (`CompanyName`, `FileDescription`, `ProductName`, `LegalCopyright`…), com *Adicionar campo* / *Remover campo*.
- **Manifesto**, HTML e `RCDATA` de texto: editor de texto (mantém UTF-8/UTF-16 e o BOM, se existia).
- **Outros** (`DIALOG`, `MENU`, `RCDATA` binário…): vista hexadecimal (primeiros 64 KB).

### Ações
- **Adicionar ▾**
  - *Ícone*: um `.ico` (todas as imagens) ou qualquer imagem (PNG, JPEG, BMP, GIF, WebP), que é convertida nos
    tamanhos 16, 24, 32, 48, 64, 128 e 256. Pergunta o nome (o primeiro ícone sugere `MAINICON`, o que o Windows e o
    Lazarus/Delphi usam como ícone da aplicação).
  - *Cursor*: um `.cur` (com *hotspot*) ou uma imagem.
  - *Bitmap*: um `.bmp` (guardado tal como está) ou outra imagem (guardada como bitmap de 32 bits).
  - *Informação de versão* e *Manifesto*: criados com valores por omissão (manifesto com `asInvoker` e DPI-aware).
  - *Tabela de textos*: pergunta o idioma.
  - *Qualquer ficheiro*: entra como `RCDATA` com o nome que escolheres.
- **Substituir…**: troca o conteúdo pelo de um ficheiro (num grupo de ícones/cursores, as imagens antigas saem e as
  novas recebem ids livres; imagens partilhadas com outro grupo ficam).
- **Exportar…**: ícones → `.ico`, cursores → `.cur`, bitmaps → `.bmp`, manifesto → `.manifest`, imagens → o seu
  formato, tabela de textos → bloco `STRINGTABLE` de um `.rc`, o resto → `.bin`.
- **Mudar nome…**: nome e idioma. O idioma aceita o número (`1033`), hexadecimal (`0x0816`) ou o nome da cultura
  (`pt-PT`). Num grupo de ícones as imagens mudam de idioma com ele.
- **Remover**: apaga o recurso (num grupo, também as imagens que mais nenhum grupo usa).

Novos recursos ficam com o idioma mais usado no ficheiro. Nada é escrito no disco até gravares.

## Recursos Godot (.res binário)
Só leitura: tipo, versão do Godot e do formato, `uid://`, recursos externos (tipo, caminho, uid) e cada
sub-recurso com as suas propriedades em árvore (vetores, cores, listas, dicionários, referências a
`SubResource`/`ExtResource`; listas grandes mostram os primeiros 256 elementos). Recursos `Image` guardados sem
compressão (`RGBA8`, `RGB8`, `L8`, `LA8`) aparecem como imagem à direita. Ficheiros comprimidos (`RSCC`) só indicam
que estão comprimidos. Para editar, usa o formato de texto `.tres`, que o editor de texto já colore.

## Ícones Apple (.icns)
Uma galeria com todos os tamanhos do ficheiro, do maior para o mais pequeno: rótulo (`128×128@2x`), código do
elemento (`ic13`), formato (PNG, RGB, ARGB, JPEG 2000) e tamanho em bytes. As máscaras (`s8mk`…) e outros dados
(versão, ícone do modo escuro…) aparecem no fim e são mantidos tal como estão.

- **Gerar a partir de imagem…**: substitui todas as imagens pelo conjunto padrão (16 a 1024 píxeis, o mesmo que o
  `iconutil` faz) a partir de uma só imagem — idealmente 1024×1024; se for mais pequena, avisa.
- **Adicionar tamanho ▾**: lista os tamanhos que faltam; escolhe um e depois a imagem (é redimensionada).
- **Substituir…**: troca o tamanho selecionado por outra imagem (redimensionada para esse tamanho; os formatos
  antigos RGB + máscara e ARGB são gravados no mesmo formato).
- **Exportar PNG…**: grava o tamanho selecionado como PNG.
- **Remover**: apaga o tamanho (um RGB leva a sua máscara).

Ao gravar, a tabela de conteúdos (`TOC`) é refeita. Imagens JPEG 2000 (ficheiros muito antigos) mostram-se sem
pré-visualização mas são mantidas.
