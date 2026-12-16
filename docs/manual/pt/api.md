# Chamadas API

A página **Chamadas API** (ícone `API` na barra de atividade) serve para testar APIs HTTP do projeto, como o
Postman: pedidos guardados em coleções, ambientes com variáveis, login automático com token, assinatura HMAC e a
resposta formatada.

## Onde fica cada coisa

| O quê | Onde | Partilhável (git) |
|---|---|---|
| Pedidos | Coleções Postman (`*.json`) em `.tugaedit/api/` (pasta configurável) | Sim |
| Ambientes, variáveis, login (URL, utilizador, corpo) | `.tugaedit/project.json`, secção `"api"` | É o `project.json` (ver [run.md](run.md)) |
| Passwords de login, segredos HMAC, variáveis secretas | Base de dados local do Tuga Edit, por projeto e ambiente | Não |
| Valores pessoais de um pedido | Base de dados local, por projeto, pedido e ambiente | Não |
| Token de login | Só em memória (perde-se ao fechar a app) | Não |

As coleções são ficheiros Postman v2.1 normais: podem vir do Postman (exportar coleção) e voltar para ele. Ao
gravar, a app só muda o que edita (nome, método, URL, parâmetros, cabeçalhos, corpo `raw`, Bearer) — scripts,
exemplos de resposta e o resto do ficheiro ficam. Se dois ficheiros tiverem uma coleção com o mesmo nome, usa-se
o mais recente e o outro é indicado em baixo na página.

## Ambientes
O primeiro pedido (ou a roda dentada) cria três ambientes: **Local**, **Testes** e **Produção** (os nomes seguem a
língua da app e podem ser mudados). Na configuração (roda dentada) pode adicionar, remover, renomear, ordenar e dar
cor aos ambientes. Cada um tem:

- **Variáveis** — usadas como `{{nome}}` no URL, parâmetros, cabeçalhos e corpo. Marcadas como *Secreta*, o valor
  fica na base de dados local e não no `project.json`. Uma variável com valor vazio conta como "sem valor".
  Sempre disponíveis: `{{uuid}}`, `{{date}}`, `{{isoTime}}`, `{{unixTime}}`, `{{unixTimeMs}}` (também com `$` à
  frente, como no Postman: `{{$timestamp}}`, `{{$guid}}`).
- **Protegido** — pedidos que alteram dados (POST, PUT, PATCH, DELETE) pedem confirmação antes de serem enviados.
  Produção vem protegido. O botão Enviar mostra um escudo nestes ambientes.
- **Aceitar certificados inválidos** — só para servidores de desenvolvimento com HTTPS auto-assinado.
- **Login** e **segredo HMAC** — ver abaixo.

O ambiente escolhe-se na página (por cima da lista) ou no separador do pedido; cada projeto lembra o seu. Renomear
um ambiente leva consigo os segredos e os valores pessoais; remover apaga-os.

## Pedidos
**+** cria um pedido; um clique num pedido da lista abre-o (ou vai para o separador onde já está aberto). O separador
tem:

- **Nome**, onde está gravado e o ambiente.
- **Método**, **URL** e **Enviar** (Enter no URL, Ctrl/Cmd+Enter em qualquer sítio). Um `?a=1&b=2` escrito no URL
  passa para *Parâmetros* ao sair do campo.
- **Parâmetros** e **Cabeçalhos** — linhas com caixa para ligar/desligar, chave e valor.
- **Token Bearer** (nos Cabeçalhos) — envia `Authorization` com o token do login do ambiente.
- **Corpo** — editor com cores de JSON; *Formatar JSON* indenta mesmo com `{{variáveis}}` fora de strings
  (`"id": {{id}}`). Um corpo que começa por `{` ou `[` leva `Content-Type: application/json` se não tiver outro.
- **Pré-visualização** — o pedido como vai ser enviado, com as variáveis do ambiente aplicadas; avisa das
  variáveis sem valor. Os valores sensíveis (Authorization, cookies, chaves, assinaturas) aparecem escondidos até
  marcar *Mostrar valores secretos*.

Na resposta: estado (cor por classe: 2xx verde, 3xx azul, 4xx laranja, 5xx vermelho), tempo e tamanho; o **Corpo**
(JSON formatado ou como veio; binário não é mostrado — use *Gravar…*), os **Cabeçalhos** e o **Pedido enviado**
(tal como foi, depois do login e da assinatura). *Copiar* e *Gravar…* levam o corpo todo.

O menu **⋯** do separador tem: *Gravar como pedido novo*, *Guardar os meus valores*, *Repor os valores da coleção*,
*Desfazer alterações*, *Copiar como cURL* e *Apagar*.

### Gravar
**Gravar** (Ctrl/Cmd+S) escreve o pedido na sua coleção. Um pedido novo abre o painel *Gravar em*: escolha uma
coleção ou *Nova coleção…* (a primeira sugere o nome do projeto) e o nome do pedido. Fechar um pedido alterado
pergunta se quer gravar, como nos ficheiros.

### Valores pessoais
*Guardar os meus valores* guarda o corpo, os cabeçalhos e os parâmetros **só neste computador**, para o ambiente
escolhido (útil para ids, emails de teste… que não devem ir para a coleção partilhada). Quando o pedido é aberto
nesse ambiente, aparece a etiqueta **VALORES PESSOAIS** e são usados esses valores; noutro ambiente usa-se o que
está na coleção. *Repor os valores da coleção* apaga-os. Se o método ou o URL forem gravados com outros valores, os
valores pessoais acompanham o pedido.

## Login e token
Um pedido precisa de token quando tem **Token Bearer** ligado ou usa `{{token}}` (no URL, cabeçalhos, parâmetros ou
corpo). Ao enviar:

1. Se o ambiente tiver uma variável chamada `token`, usa-se essa (sem login).
2. Senão, usa-se o token em memória desse ambiente; não havendo, faz-se login: `POST` para o **URL de login** com o
   **corpo** configurado (por omissão `{"email": "{{user}}", "password": "{{password}}"}`; `{{user}}` e
   `{{password}}` são o utilizador e a password do ambiente, e as outras variáveis também funcionam).
3. O token é lido do campo indicado em **Campo do token** (p.ex. `data.jwt`); vazio = procura `token`,
   `access_token`, `accessToken`, `auth_token`, `jwt` ou `id_token`, no topo ou dentro de `data`; uma resposta que
   não é JSON é o próprio token.
4. Se o servidor responder **401** com um token guardado, faz-se login de novo e o pedido é repetido uma vez.

`Authorization` leva `Bearer <token>` quando o token é um JWT (`eyJ…`) ou já vem com `Bearer`; outros tokens vão
como estão. **Testar login** na configuração experimenta os valores escritos e guarda o token. O `● token` no
separador indica que há um token em memória; clicar esquece-o (também no menu ⋯ da página).

## Assinatura HMAC
Um pedido com o **cabeçalho de assinatura** (por omissão `X-Signature`; muda-se no topo da configuração) é
assinado: o valor do cabeçalho passa a ser o HMAC-SHA256 (hexadecimal, minúsculas) do corpo enviado, com o
**segredo HMAC** do ambiente. Basta acrescentar o cabeçalho (com qualquer valor) aos pedidos que o precisam. Sem
segredo no ambiente, o pedido não é enviado e é dito porquê.

## Importar Swagger / OpenAPI
No menu **⋯** da página: *Importar Swagger/OpenAPI de um URL…* ou *de um ficheiro…* (JSON ou YAML, Swagger 2.0 e
OpenAPI 3). É pedido o nome da variável com o endereço do servidor (p.ex. `api`): os URLs ficam
`{{api}}/caminho-base/recurso` e os parâmetros de caminho `{id}` passam a `{{id}}`. A variável é acrescentada a
todos os ambientes; importando de um URL, o ambiente ativo recebe logo o endereço (`https://servidor:porta`).

A coleção nova tem uma pasta por *tag*, o nome de cada pedido vem de `summary` (ou `operationId`), os parâmetros
de query e cabeçalho aparecem desligados se não forem obrigatórios, o corpo é um exemplo gerado a partir do schema
(`$ref`, `allOf`, `example`, `enum`…), segurança `bearer`/`oauth2` liga o Token Bearer e chaves `apiKey` em
cabeçalho viram cabeçalhos `{{Nome-Da-Chave}}`.

## Exemplo de `project.json`
```json
"api": {
  "collectionsFolder": "",
  "signatureHeader": "X-Df-Signature",
  "timeoutSeconds": 30,
  "environments": [
    { "name": "Local", "color": "#2EA043", "protected": false, "insecure": true,
      "variables": [ { "name": "api", "value": "https://localhost:8443", "secret": false },
                     { "name": "apiKey", "value": "", "secret": true } ],
      "login": { "url": "{{api}}/auth/login", "user": "eu@exemplo.pt", "body": "", "tokenField": "" } },
    { "name": "Produção", "color": "#D13438", "protected": true, "insecure": false,
      "variables": [ { "name": "api", "value": "https://api.exemplo.pt", "secret": false } ],
      "login": { "url": "{{api}}/auth/login", "user": "eu@exemplo.pt", "body": "", "tokenField": "" } }
  ]
}
```
