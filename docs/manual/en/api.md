# API requests

The **API requests** page (`API` icon in the activity bar) tests the project's HTTP APIs, like Postman: requests
saved in collections, environments with variables, automatic login with a token, HMAC signing and a formatted
response.

## Where things live

| What | Where | Shareable (git) |
|---|---|---|
| Requests | Postman collections (`*.json`) in `.tugaedit/api/` (folder can be changed) | Yes |
| Environments, variables, login (URL, user, body) | `.tugaedit/project.json`, `"api"` section | It is `project.json` (see [run.md](run.md)) |
| Login passwords, HMAC secrets, secret variables | Tuga Edit's local database, per project and environment | No |
| A request's personal values | Local database, per project, request and environment | No |
| Login token | Memory only (lost when the app closes) | No |

Collections are plain Postman v2.1 files: they can come from Postman (export collection) and go back to it. On
save the app changes only what it edits (name, method, URL, parameters, headers, `raw` body, Bearer) — scripts,
response examples and the rest of the file stay. If two files hold a collection with the same name, the newest is
used and the other is named at the bottom of the page.

## Environments
The first request (or the gear button) creates three environments: **Local**, **Staging** and **Production** (the
names follow the app's language and can be changed). In the settings (gear) you add, remove, rename, reorder and
colour environments. Each has:

- **Variables** — used as `{{name}}` in the URL, parameters, headers and body. Marked *Secret*, the value stays in
  the local database, not in `project.json`. A variable with an empty value counts as "no value".
  Always available: `{{uuid}}`, `{{date}}`, `{{isoTime}}`, `{{unixTime}}`, `{{unixTimeMs}}` (also with a `$` in
  front, as in Postman: `{{$timestamp}}`, `{{$guid}}`).
- **Protected** — requests that change data (POST, PUT, PATCH, DELETE) ask for confirmation before being sent.
  Production starts protected. The Send button shows a shield in these environments.
- **Accept invalid certificates** — only for development servers with self-signed HTTPS.
- **Login** and **HMAC secret** — see below.

The environment is chosen on the page (above the list) or in the request tab; each project remembers its own.
Renaming an environment takes its secrets and personal values along; removing it deletes them.

## Requests
**+** creates a request; one click on a request of the list opens it (or goes to the tab where it is open). The
tab has:

- **Name**, where it is saved and the environment.
- **Method**, **URL** and **Send** (Enter in the URL, Ctrl/Cmd+Enter anywhere). A `?a=1&b=2` typed in the URL
  moves to *Parameters* when leaving the box.
- **Parameters** and **Headers** — rows with an on/off box, key and value.
- **Bearer token** (under Headers) — sends `Authorization` with the token of the environment's login.
- **Body** — editor with JSON colours; *Format JSON* indents even with `{{variables}}` outside strings
  (`"id": {{id}}`). A body starting with `{` or `[` gets `Content-Type: application/json` when it has no other.
- **Preview** — the request as it will be sent, with the environment's variables applied; warns about variables
  without a value. Sensitive values (Authorization, cookies, keys, signatures) are hidden until *Show secret
  values* is ticked.

The response shows the status (coloured by class: 2xx green, 3xx blue, 4xx orange, 5xx red), time and size; the
**Body** (formatted JSON or as it came; binary is not shown — use *Save…*), the **Headers** and the **Sent
request** (as it went, after login and signing). *Copy* and *Save…* take the whole body.

The tab's **⋯** menu has: *Save as new request*, *Keep my values*, *Back to the collection's values*, *Undo
changes*, *Copy as cURL* and *Delete*.

### Saving
**Save** (Ctrl/Cmd+S) writes the request into its collection. A new request opens the *Save in* panel: pick a
collection or *New collection…* (the first one suggests the project's name) and the request's name. Closing a
changed request asks whether to save, as with files.

### Personal values
*Keep my values* stores the body, headers and parameters **on this computer only**, for the chosen environment
(handy for ids, test e-mails… that should not go into the shared collection). When the request is opened in that
environment the **PERSONAL VALUES** badge appears and those values are used; another environment uses what the
collection has. *Back to the collection's values* removes them. If the method or URL are saved with other values,
the personal values follow the request.

## Login and token
A request needs a token when **Bearer token** is on or it uses `{{token}}` (URL, headers, parameters or body).
When sending:

1. If the environment has a variable called `token`, that one is used (no login).
2. Otherwise the environment's token in memory is used; without one, a login is made: `POST` to the **Login URL**
   with the configured **body** (default `{"email": "{{user}}", "password": "{{password}}"}`; `{{user}}` and
   `{{password}}` are the environment's user and password, and the other variables work too).
3. The token is read from the **Token field** (e.g. `data.jwt`); empty = look for `token`, `access_token`,
   `accessToken`, `auth_token`, `jwt` or `id_token`, at the top or under `data`; an answer that is not JSON is the
   token itself.
4. If the server answers **401** to a kept token, a new login is made and the request is sent once more.

`Authorization` gets `Bearer <token>` when the token is a JWT (`eyJ…`) or already starts with `Bearer`; other
tokens go as they are. **Test login** in the settings tries the values as typed and keeps the token. The `● token`
in the tab says a token is in memory; clicking forgets it (also in the page's ⋯ menu).

## HMAC signing
A request with the **signature header** (default `X-Signature`; change it at the top of the settings) is signed:
the header's value becomes the HMAC-SHA256 (lower-case hex) of the body sent, with the environment's **HMAC
secret**. Just add the header (any value) to the requests that need it. Without a secret in the environment the
request is not sent, and the reason is shown.

## Importing Swagger / OpenAPI
In the page's **⋯** menu: *Import Swagger/OpenAPI from a URL…* or *from a file…* (JSON or YAML, Swagger 2.0 and
OpenAPI 3). You are asked for the name of the variable with the server's address (e.g. `api`): URLs become
`{{api}}/base-path/resource` and path parameters `{id}` become `{{id}}`. The variable is added to every
environment; when importing from a URL the active environment gets the address (`https://server:port`) right away.

The new collection has a folder per *tag*, each request is named after its `summary` (or `operationId`), query and
header parameters that are not required start switched off, the body is an example made from the schema (`$ref`,
`allOf`, `example`, `enum`…), `bearer`/`oauth2` security switches Bearer on, and `apiKey` keys in headers become
`{{Key-Name}}` headers.

## Example `project.json`
```json
"api": {
  "collectionsFolder": "",
  "signatureHeader": "X-Df-Signature",
  "timeoutSeconds": 30,
  "environments": [
    { "name": "Local", "color": "#2EA043", "protected": false, "insecure": true,
      "variables": [ { "name": "api", "value": "https://localhost:8443", "secret": false },
                     { "name": "apiKey", "value": "", "secret": true } ],
      "login": { "url": "{{api}}/auth/login", "user": "me@example.com", "body": "", "tokenField": "" } },
    { "name": "Production", "color": "#D13438", "protected": true, "insecure": false,
      "variables": [ { "name": "api", "value": "https://api.example.com", "secret": false } ],
      "login": { "url": "{{api}}/auth/login", "user": "me@example.com", "body": "", "tokenField": "" } }
  ]
}
```
