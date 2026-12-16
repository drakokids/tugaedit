# Executar, compilar e Make

## Barra de ferramentas e menu Executar
No canto superior direito: **perfil** ativo, ▶ **Executar** (F5), 🔨 **Compilar** (Ctrl/Cmd+Shift+B),
■ **Parar** (Shift+F5) e ⚙ **Configurar comandos…**. O menu *Executar* tem as mesmas ações e a escolha do perfil.

- Antes de correr, os ficheiros alterados do projeto são guardados.
- Cada comando corre num separador próprio da consola (`▶ dev`, `⚒ dev`, `make`). Correr outra vez usa o mesmo
  separador: envia Ctrl+C ao que estiver a correr e volta a escrever o comando.
- **Parar** envia Ctrl+C a todos os separadores de tarefas. A shell continua aberta, com o histórico.
- O perfil escolhido é lembrado por projeto.

## Perfis (`.tugaedit/project.json`)
Sem ficheiro, a app sugere perfis a partir do que encontra na pasta:

| Ficheiro | Compilar | Executar |
|---|---|---|
| `go.mod` | `go build ./...` | `go run .` |
| `package.json` (npm/pnpm/yarn/bun pelo lockfile) | script `build` | script `dev`/`start`/`serve` |
| `*.csproj` de aplicação | `dotnet build` | `dotnet run --project …` |
| `artisan` / `bin/console` / `composer.json` / `index.php` | `composer install` | `php artisan serve` / `php -S localhost:8000 -t public` |
| `Cargo.toml` | `cargo build` | `cargo run` |
| `manage.py` / `main.py` | — | `python manage.py runserver` / `python main.py` |
| `Makefile` | `make build`/`all` | `make run`/`dev`/`start`/`serve` |

Em *Executar → Configurar comandos…* edita-se a lista: nome, comando de compilar, comando de executar, pasta de
trabalho (relativa ao projeto) e variáveis de ambiente (`NOME=valor`, uma por linha; `#` comenta).

Ao guardar:
- `.tugaedit/project.json` — a configuração real (pode ter passwords nas variáveis);
- `.tugaedit/project.example.json` — o mesmo sem os valores das variáveis, para ir para o git como modelo;
- se o projeto for um repositório git, a app oferece acrescentar `.tugaedit/project.json` ao `.gitignore`.

O ficheiro pode ser editado à mão (aceita comentários `//`); a app recarrega-o quando muda.

```json
{
  "profiles": [
    { "name": "dev", "build": "go build ./...", "run": "go run ./cmd/server",
      "workingDirectory": "", "env": { "PORT": "8080" } }
  ]
}
```

## Menu Make
Aparece quando o projeto tem `Makefile`, `makefile`, `GNUmakefile` ou `*.mk`. Mostra os targets (sem variáveis,
`.PHONY`, regras de padrão `%`), com a descrição de um comentário `## …` na mesma linha ou na linha anterior.
Targets com o mesmo prefixo (`docker-build`, `docker-push`) ficam num submenu `docker-*`; com vários ficheiros há um
submenu por ficheiro. Clicar corre `make <target>` (ou `make -f ficheiro.mk <target>`) no separador `make`.
O menu atualiza-se sozinho quando um Makefile muda (por exemplo depois de um `git pull`).
