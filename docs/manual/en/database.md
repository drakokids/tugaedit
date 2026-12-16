# Database

The **Database** page (cylinder icon in the activity bar) shows the project's databases and runs queries in a tab
of their own. Engines: **SQLite**, **MySQL / MariaDB**, **PostgreSQL / CockroachDB** and **SQL Server**.

## Connections
Press **+** to add a connection: name, engine and
- SQLite: the database file (absolute, or relative to the project folder);
- servers: host, port (empty = the engine's default), database (optional: leave empty to see them all), user and
  password.

*Extra connection options* add connection-string settings, as `Key=value; Key=value` (e.g. `SSL Mode=Require` for
PostgreSQL or `Encrypt=True` for SQL Server). **Test connection** tries it without saving.

Connections live in `.tugaedit/project.json`, in the `"databases"` section, **without the password**:

```json
"databases": [
  { "name": "dev", "engine": "mySql", "host": "localhost", "port": 0, "database": "shop", "user": "root", "file": "", "options": "" },
  { "name": "local", "engine": "sqlite", "file": "data/app.db", "host": "", "port": 0, "database": "", "user": "", "options": "" }
]
```

The password stays in Tuga Edit's local database (on your computer), per project and connection. Without
*Remember the password* it is asked on the first connection and forgotten when the app closes. The connection's
context menu has *Edit*, *Forget password* and *Remove* (only takes it out of the project; the database is not
touched).

For a local development SQL Server (`localhost`) a self-signed certificate is accepted; without a user, Windows
authentication is used.

## Tree
It opens level by level and only reads what you open: connection → schemas / databases (SQLite: the tables
directly) → tables and views → **Columns** (type, PK, nullable) and **Indexes** (unique, columns). A connection
error shows in red instead of the children; *Refresh* reads again.

- Double click a **table or view** to see its first 100 rows.
- Double click a **connection** for a new query.
- *Copy name* puts the name on the clipboard.

## Queries
Each query tab keeps its own connection open, so what one run does carries on to the next (`USE`, `SET`,
temporary tables, transactions opened with `BEGIN`). Closing the tab closes the connection.

- **Run** (Ctrl/Cmd+Enter) runs the selection, or everything when nothing is selected. **Run all** ignores the
  selection. Several statements separated by `;` give several results; on SQL Server, lines with `GO` split
  batches.
- **Cancel** stops the query on the server.
- **History**: the latest queries of this connection (kept in the app's local database); picking one puts it in
  the editor.
- **Max rows**: how many rows are read per result (the rest never leaves the server); the status bar says when the
  limit was reached. The choice applies to every tab.
- Results show in a grid (sort by column, resize, select and copy with Ctrl/Cmd+C). **Copy CSV** and **Copy JSON**
  copy the whole result. Below: rows, rows affected and time.
- Errors are shown as the database wrote them.

**Confirmation:** before running `DELETE` or `UPDATE` without `WHERE`, `DROP` (table, view, index, schema,
database) and `TRUNCATE`, the app lists the statements and asks first. Text inside strings and comments doesn't
count.
