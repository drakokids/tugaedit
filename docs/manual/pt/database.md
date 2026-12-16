# Base de dados

A página **Base de dados** (ícone do cilindro na barra de atividade) mostra as bases de dados do projeto e deixa
correr queries num separador próprio. Motores: **SQLite**, **MySQL / MariaDB**, **PostgreSQL / CockroachDB** e
**SQL Server**.

## Ligações
Carrega em **+** para adicionar uma ligação: nome, motor e
- SQLite: o ficheiro da base de dados (caminho absoluto ou relativo à pasta do projeto);
- servidores: servidor, porta (vazia = a do motor), base de dados (opcional: sem ela vês todas), utilizador e
  password.

*Opções extra* acrescenta parâmetros à connection string, no formato `Chave=valor; Chave=valor` (por exemplo
`SSL Mode=Require` no PostgreSQL ou `Encrypt=True` no SQL Server). **Testar ligação** experimenta sem guardar.

As ligações ficam em `.tugaedit/project.json`, na secção `"databases"`, **sem a password**:

```json
"databases": [
  { "name": "dev", "engine": "mySql", "host": "localhost", "port": 0, "database": "loja", "user": "root", "file": "", "options": "" },
  { "name": "local", "engine": "sqlite", "file": "data/app.db", "host": "", "port": 0, "database": "", "user": "", "options": "" }
]
```

A password fica na base de dados local da Tuga Edit (no teu computador), por projeto e ligação. Sem
*Lembrar a password* é pedida na primeira ligação e esquecida quando fechas a app. No menu de contexto da ligação:
*Editar*, *Esquecer password* e *Remover* (só tira a ligação do projeto; a base de dados não é tocada).

Num servidor SQL Server de desenvolvimento local (`localhost`) o certificado é aceite mesmo sendo autoassinado;
sem utilizador usa a autenticação do Windows.

## Árvore
Abre-se nível a nível e só lê o que abres: ligação → esquemas / bases de dados (no SQLite, diretamente as
tabelas) → tabelas e views → **Colunas** (tipo, PK, se aceita NULL) e **Índices** (únicos e colunas). Um erro de
ligação aparece a vermelho no lugar dos filhos; *Atualizar* volta a ler.

- Duplo clique numa **tabela ou view** mostra as primeiras 100 linhas.
- Duplo clique numa **ligação** abre uma query nova.
- *Copiar nome* põe o nome no clipboard.

## Queries
Cada separador de query tem a sua ligação aberta, por isso o que fizeres numa execução continua na seguinte
(`USE`, `SET`, tabelas temporárias, transações abertas com `BEGIN`). Fechar o separador fecha a ligação.

- **Executar** (Ctrl/Cmd+Enter) corre a seleção, ou tudo se não houver seleção. **Executar tudo** ignora a
  seleção. Várias instruções separadas por `;` dão vários resultados; no SQL Server as linhas com `GO` separam
  lotes.
- **Cancelar** para a query no servidor.
- **Histórico**: as últimas queries desta ligação (guardadas na base de dados local da app); escolher uma põe-na
  no editor.
- **Máx. linhas**: quantas linhas são lidas por resultado (o resto não chega a vir do servidor); a barra de
  estado avisa quando o limite foi atingido. A escolha vale para todos os separadores.
- Os resultados aparecem numa grelha (ordenar por coluna, redimensionar, selecionar e copiar com Ctrl/Cmd+C).
  **Copiar CSV** e **Copiar JSON** copiam o resultado inteiro. Por baixo: linhas, linhas afetadas e tempo.
- Os erros aparecem tal como a base de dados os escreve.

**Confirmação:** antes de correr `DELETE` ou `UPDATE` sem `WHERE`, `DROP` (tabela, view, índice, esquema, base) e
`TRUNCATE`, a app mostra as instruções e pergunta se queres mesmo. Texto dentro de strings e comentários não
conta.
