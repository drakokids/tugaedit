# Git: Commit, comparação e Histórico

A Tuga Edit usa o `git` instalado no computador, por isso respeita a tua configuração, os hooks e as
credenciais. Nunca fica à espera de uma password num terminal invisível: se o servidor pedir credenciais que
não estão guardadas (helper de credenciais, ssh-agent, chave sem passphrase), a operação falha e mostra a
mensagem do git. Os erros aparecem sempre tal como o git os escreve.

## Página Commit
Na barra de atividade, o ícone do ramo abre a página **Commit** do projeto ativo.

- **Topo:** a branch atual (clica para mudar de branch ou criar uma nova) e `↑a ↓b`, os commits por enviar e
  por receber em relação ao upstream. Os botões atualizam, fazem **pull** e **push**; o menu ⋮ tem fetch,
  stash, recuperar stash, nova branch e o **Histórico**. O primeiro push de uma branch nova cria o upstream
  (`git push -u origin <branch>`).
- **Mensagem** e **Commit** (Ctrl/Cmd+Enter). *Corrigir o último commit* (amend) junta as alterações incluídas
  ao último commit e começa com a mensagem dele.
- **Alterações:** cada ficheiro tem uma caixa — marcada = vai no próximo commit (está no *index*), meio
  marcada = só parte do ficheiro vai. A caixa de cima marca ou desmarca tudo. A letra à direita diz o que
  aconteceu: M alterado, A novo, D apagado, R mudou de nome, U não seguido pelo git, C conflito.
- Clicar num ficheiro abre-o **lado a lado com o HEAD**. O menu do botão direito tem incluir/retirar e
  *descartar alterações* (pede confirmação; um ficheiro novo é apagado).
- **Merge/rebase/cherry-pick/revert a meio** (normalmente por conflitos): aparece um aviso com *Continuar* e
  *Cancelar operação*. Resolve os conflitos no editor, marca os ficheiros e carrega em *Continuar*.

A página atualiza-se ao abrir, depois de cada ação e quando voltas à app (por exemplo depois de usar o git num
terminal).

## Comparar com o HEAD
O editor mostra à esquerda a versão do último commit (só leitura) e à direita o ficheiro atual, que continua
editável. Linhas removidas ficam a vermelho à esquerda, linhas novas ou alteradas a verde à direita; um traço
marca onde houve linhas apagadas. Os dois lados andam juntos ao fazer scroll.

Na barra por cima: ▲ ▼ saltam para a alteração anterior/seguinte, **Incluir bloco** põe no próximo commit só o
bloco onde está o cursor (o ficheiro é guardado primeiro), **Retirar bloco** tira-o, ✕ fecha a comparação.
Também se abre em *Ver → Comparar com HEAD*.

## Histórico
*⋮ → Histórico* abre um separador com:

- à esquerda, as **branches** locais (● = atual), **remotos**, **tags** e **stashes**, cada um com menu de
  contexto (mudar para, merge para a atual, rebase da atual, apagar; aplicar/recuperar/apagar stash).
  Duplo clique numa branch muda para ela; numa remota cria a local que a segue;
- ao centro, o **grafo** de todos os commits, com uma cor por linha de branch, etiquetas de branches e tags,
  autor, data e hash. Mostra 300 commits; *Carregar mais* traz os seguintes;
- em baixo, a mensagem completa do commit escolhido e os **ficheiros** que mudou: clicar abre o ficheiro como
  ficou nesse commit, ao lado da versão anterior (só leitura, separador `ficheiro @ hash`).

Menu de contexto de um commit: mudar para aqui, nova branch aqui, nova tag aqui, merge para a atual, rebase da
atual para aqui, cherry-pick, revert, reset (soft / mixed / hard) e copiar hash.

**Confirmações:** reset (qualquer tipo), revert, merge, rebase, apagar branch/tag/stash, apagar uma branch no
servidor e mudar para um commit sem branch pedem sempre confirmação. Apagar uma branch com commits que não estão
noutra pergunta uma segunda vez antes de forçar.

Depois de ações que mudam ficheiros (checkout, pull, reset, stash…) os separadores abertos sem alterações por
guardar são recarregados do disco; os que têm alterações ficam como estão.
