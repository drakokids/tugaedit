# Barra lateral e Docs

## Barra de atividade
A coluna estreita à esquerda escolhe o que a barra lateral mostra:

| Ícone | Página |
|---|---|
| Pasta | Explorador de ficheiros e recentes |
| Ramo | Commit (Git) — ver [git.md](git.md) |
| Livro | Docs — links do projeto |
| Cilindro | Base de dados — ver [database.md](database.md) |
| API | Chamadas API — ver [api.md](api.md) |

Cada projeto lembra a página em que estava, também depois de reabrir a app.

## Docs
Lista de links úteis do projeto, guardada em `.tugaedit/project.json` (secção `links`), em grupos.
Carrega em **+** para adicionar. Cada link tem:

- **URL ou pasta** — o tipo é adivinhado ao escrever (`http://localhost…`, `*.test`, `*.local` → app em teste;
  outros URLs → documentação; o resto → pasta). Pode-se mudar à mão.
- **Nome** (opcional; por omissão mostra o URL) e **grupo** (opcional; links do mesmo grupo aparecem juntos).

O que se pode fazer (botões à direita ao passar o rato, menu do botão direito, duplo clique):

| Tipo | Duplo clique | Outras ações |
|---|---|---|
| Documentação | pré-visualizar no painel da direita | abrir no browser, copiar |
| App em teste | pré-visualizar (o botão de ecrã inteiro serve para mostrar a alguém) | abrir no browser, copiar |
| Pasta | mostrar no explorador (se estiver dentro do projeto; fora, abre-a como pasta) | abrir no Finder / Explorador / gestor de ficheiros, copiar o caminho |

Todos têm ainda *Editar…*, *Mover para cima/baixo* (dentro do grupo) e *Remover* (pede confirmação).
O painel de pré-visualização mostra o link até se escolher outro ficheiro.

Pastas podem ser relativas ao projeto (`docs/api`, `../specs`) ou absolutas (`~/Documents/specs`).

```json
{
  "links": [
    { "title": "net/http", "target": "https://pkg.go.dev/net/http", "kind": "docs", "group": "Go" },
    { "title": "Backoffice", "target": "http://localhost:8080/admin", "kind": "app" },
    { "title": "Especificações", "target": "docs/api", "kind": "folder" }
  ]
}
```

Como nos comandos de executar, ao guardar a app escreve também `project.example.json` e, num repositório git,
oferece pôr `project.json` no `.gitignore`.
