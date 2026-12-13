# Runbook — PITR e cópia externa do banco

**Para quem:** Henrique, sozinho, no painel da Railway e na própria máquina (macOS). **Escrito em:** 11/12/2026 (Issue #472).
**Base:** ADR-0011 (`docs/architecture/ADR-0011-producao.md`, proposto: aguarda aceite do Henrique) §5.2, §5.3, §10 e §12 item 2; a #471 (imagem `postgres-ssl:17` e variáveis do PITR fora do Terraform); [`railway-runbook.md`](railway-runbook.md) 8.3 a 8.5; [`producao-deploy.md`](producao-deploy.md).

> **Nada deste runbook foi executado.** Nenhum agente ligou o PITR, restaurou banco, abriu túnel, criou conta ou disco. Os passos de painel foram conferidos na documentação da Railway em 11/12/2026 ([Fontes](#fontes); as marcas `[B1]`, `[B2]`… apontam para ela), não na tela. **✔ Confira:** é o resultado esperado; **Confira:** (sem o ✔) marca o que ninguém verificou ainda, listado em [Não confirmado](#não-confirmado). Se a tela não bater com o texto, vale a tela, e o runbook é corrigido.

Três níveis de cópia (ADR-0011 §5.3). Este runbook cobre o primeiro e o terceiro; o segundo já está no `railway-runbook.md`.

| Situação | Cópia | Onde |
|---|---|---|
| Migração ruim ou erro humano nos últimos cerca de 28 dias | PITR: volta a um instante | [Parte 1](#parte-1--pitr) |
| Volta rápida a um dia inteiro, até 89 dias | Backup de volume | `railway-runbook.md` [8.3](railway-runbook.md#83-backup-de-volume-da-railway) e [8.5 A](railway-runbook.md#a-restaurar-um-backup-de-volume-mesmo-projeto-e-ambiente) |
| Perda do projeto, do volume ou da conta da Railway | `pg_dump` cifrado fora da Railway | [Parte 2](#parte-2--cópia-externa-semanal-pg_dump) |
| **Depois de qualquer restauração** | Refazer as exclusões de alunos feitas depois da data da cópia (LGPD) | [Parte 3](#parte-3--refazer-as-exclusões-lgpd) |

## Convenções

- As convenções do [`railway-runbook.md`](railway-runbook.md#convenções) valem aqui: **terminal do Terraform** (com `RAILWAY_TOKEN` e as chaves do bucket do estado) e **terminal da CLI** (sem `RAILWAY_TOKEN`, com `railway login`), nunca misturados. Os túneis e o `pg_dump` rodam em terminais da CLI.
- **Projeto alvo:** `helinho-producao` em produção; `helinho-homologacao` no ensaio. Antes de qualquer passo que restaure, apague ou troque algo, confira o nome do projeto no topo do painel.
- **T** é o instante para o qual se quer voltar. Anote-o sempre em UTC **e** no horário de Brasília (UTC−3), por exemplo `2026-12-11 17:40 UTC = 14:40 BRT`.
- **Cliente do PostgreSQL na versão 17**, a mesma do servidor. O `pg_dump` mais novo lê um servidor 17, mas a documentação do PostgreSQL não garante que a saída dele volte para um servidor de versão mais antiga, e a [1.5](#15-voltar-ao-desenho-do-terraform-consolidação) e a [Parte 2](#parte-2--cópia-externa-semanal-pg_dump) restauram em 17. Por isso, aqui não se usa o `libpq` do `railway-runbook.md` 8.4, que acompanha a versão mais nova:

```sh
PGBIN="$(brew --prefix postgresql@17)/bin"
```

- **Túnel:** o do `railway-runbook.md` [8.4, "Abrir o túnel"](railway-runbook.md#abrir-o-túnel), com o Service Instance ID do serviço certo. Nesta página: porta local **5433** para o `Postgres` original e **5434** para o serviço restaurado.
- **Senha do banco:** se o `psql` pedir senha, é a `PGPASSWORD` do serviço (painel → serviço → **Variables**). Quando dois programas rodam juntos num pipe, os dois pedidos de senha se embaralham; nesse caso leia a senha uma vez, sem eco, e apague-a ao terminar:

```sh
read -rs PGPASSWORD && export PGPASSWORD
```

```sh
unset PGPASSWORD
```

## Preparar (uma vez)

1. Faça o "Preparar (uma vez)" do `railway-runbook.md` [8.4](railway-runbook.md#preparar-uma-vez): `railway login`, `railway ssh keys add`.
2. Instale o cliente 17 e o `age`:

```sh
brew install postgresql@17 age
```

```sh
"$(brew --prefix postgresql@17)/bin/pg_dump" --version
```

**✔ Confira:** `pg_dump (PostgreSQL) 17.x`. O `postgresql@17` não sobe servidor nenhum a menos que você rode `brew services start`; não rode.

3. Confira que o FileVault está ligado (o ensaio da [2.6](#26-ensaio-de-restauração) e as listas de ids da [Parte 3](#parte-3--refazer-as-exclusões-lgpd) passam pela sua máquina):

```sh
fdesetup status
```

**✔ Confira:** `FileVault is On.`

---

## Parte 1 — PITR

O PITR guarda o WAL de cada commit num bucket da Railway, com um backup completo por semana e um diferencial por dia; ficam os 4 últimos completos, cerca de 4 semanas [B1]. Restaurar cria um **serviço irmão** `<origem>-restored-AAAAMMDD-HHMM`; o original não é tocado e continua no ar, e a troca é manual [B1].

### 1.1 Ligar o PITR

Faça primeiro na homologação ([1.2](#12-ensaio-na-homologação)) e só depois na produção (ADR-0011 §10, passos 3 e 7).

**Antes:** a #471 aplicada no ambiente. Painel → serviço `Postgres` → **Settings** → origem da imagem.

**✔ Confira:** `ghcr.io/railwayapp-templates/postgres-ssl:17`, **sem** `@sha256:…`, o mesmo valor de `postgres_imagem` em `infra/railway/variables.tf`. Se aparecer com `@sha256:…` (ou `postgres:17.12@sha256:…`), faça antes o `plan` e o `apply` da #527 (e, se for o caso, da #471), com backup de volume antes. Com digest, a Railway recusa o **Enable PITR** com "Couldn't enable PITR … needs the image on its major version tag" (visto em 13/12/2026).

Ligar o PITR **reimplanta o banco** [B1]: alguns segundos sem banco. Faça em horário combinado e com backup de volume recente ([8.3](railway-runbook.md#83-backup-de-volume-da-railway)).

1. Painel → serviço `Postgres` → aba **Backups**. Com o PITR desligado, aparece o aviso "Point-in-time recovery is off" [B1].
2. Clique em **Enable PITR** e confirme [B1].

**✔ Confira:**

- surge no projeto um bucket chamado `Postgres-PITR` [B1];
- o `Postgres` reimplanta e volta com deploy verde;
- depois do primeiro backup completo, feito sozinho na subida [B1], a aba **Backups** mostra a seção de PITR com o intervalo restaurável e o seletor de data e hora.

**Confira:** a documentação diz que não se deve fixar versão menor (`postgres-ssl:16.10`) [B1], e a Railway também recusa a imagem fixada por digest (#527). Se a aba reclamar da imagem, **não troque a imagem pelo painel**: ela é do Terraform, e o `apply` seguinte desfaria a troca. Corrija `postgres_imagem` por PR.

3. **Anote os nomes** (nunca os valores) das variáveis que o PITR gravou: `Postgres` → **Variables**. Espera-se o prefixo `WAL_ARCHIVE_` (bucket, endpoint, região, caminho, chave e segredo) [B1] ([README do Terraform](../../infra/railway/README.md#pitr-e-as-variáveis-que-a-railway-grava-no-banco)). Registre a lista no `ambientes.md`: é o item 3 da seção 13 do ADR-0011.

A chave do bucket que aparece ali lê e grava o histórico inteiro do banco, e não existe opção só de leitura [B1]. Não a copie para lugar nenhum.

4. **O Terraform não apaga essas variáveis.** No terminal do Terraform do ambiente:

```sh
terraform -chdir=infra/railway plan
```

**✔ Confira:** `No changes. Your infrastructure matches the configuration.` A garantia vem do código do provider 0.6.3, conferido na #471: a coleção de variáveis do banco lê, grava e apaga só os nove nomes `POSTGRES_*` e `PG*` que ela declara.

**Se der errado:** o `plan` mostra mudança em `railway_variable_collection.postgres` ou em `railway_service.postgres` → **não aplique.** Guarde a saída (sem valores) e abra uma Issue: ou o provider mudou de versão, ou alguém acrescentou nome à coleção.

**Nunca clique em Disable PITR** em produção: a Railway apaga o bucket, e o histórico vai junto [B1]. Desligar o PITR é decisão de ADR.

### 1.2 Ensaio na homologação

Obrigatório antes do primeiro deploy de produção (ADR-0011 §10, passo 3; lista de [`producao-deploy.md`](producao-deploy.md#antes-do-primeiro-deploy-de-produção)). **Proposta:** repetir a cada 6 meses, para o runbook não envelhecer em silêncio.

O ensaio percorre o caminho inteiro de um incidente, com dado sintético: restaurar, trocar a referência, refazer uma exclusão e voltar ao desenho do Terraform.

1. PITR ligado na homologação ([1.1](#11-ligar-o-pitr)) há pelo menos um dia (para haver backup completo e WAL).
2. **Anote T** (agora, em UTC e BRT).
3. Marque o banco, pelo painel, com o login de master:
   - edite um aluno sintético e acrescente ` ENSAIO` ao nome;
   - exclua **outro** aluno sintético (`/Alunos` → **Excluir** → matrícula) e anote o nome dele.
4. Espere 10 minutos e confira na aba **Backups** que o intervalo restaurável já passa do horário do passo 3.
5. Siga [1.3](#13-restaurar-para-um-instante), [1.4](#14-trocar-a-referência-do-helinho-web), a [Parte 3](#parte-3--refazer-as-exclusões-lgpd) e [1.5](#15-voltar-ao-desenho-do-terraform-consolidação), trocando `helinho-producao` por `helinho-homologacao`.

**✔ Confira**, ao fim da 1.4: o nome do primeiro aluno está **sem** ` ENSAIO` e o segundo aluno voltou. Ao fim da Parte 3: o segundo aluno foi excluído de novo. Ao fim da 1.5: tudo igual, agora no `Postgres` original, e o `terraform plan` sem mudanças.

6. Anote a data e o resultado em `producao-deploy.md` ("Antes do primeiro deploy de produção").

**Se der errado:** a homologação só tem dado sintético. Se o ensaio travar, volte a referência do web para o `Postgres` original ([1.5](#15-voltar-ao-desenho-do-terraform-consolidação), passo 6), apague o serviço restaurado, registre o que falhou e corrija este runbook antes de ligar a produção.

### 1.3 Restaurar para um instante

**Quando:** o dado ficou errado e a causa tem hora conhecida (migração ruim, exclusão ou edição em massa por engano). Para voltar ao dia inteiro, o backup de volume é mais simples ([8.5 A](railway-runbook.md#a-restaurar-um-backup-de-volume-mesmo-projeto-e-ambiente)).

1. **Escolha T:** um ou dois minutos antes do incidente. Fontes: a hora do deploy em **Deployments** (migração), a hora da ação nos logs (**Observability**, no topo do projeto). Anote em UTC e BRT.
2. **Tire o `helinho-web` do ar:** `helinho-web` → **Deployments** → três pontos do deploy ativo → **Remove**. Nada mais é gravado no banco do incidente, e a lista de exclusões da [Parte 3](#parte-3--refazer-as-exclusões-lgpd) para de crescer. Painel e jogo ficam fora do ar até a [1.4](#14-trocar-a-referência-do-helinho-web).

**✔ Confira:** `curl` em `/health/ready` de produção deixa de responder `200`.

3. `Postgres` → aba **Backups** → seção de PITR. Confira que T cabe no intervalo mostrado [B1].
4. No seletor, escolha T → **Restore to this moment** [B1]. Se a Railway perguntar de qual histórico de WAL restaurar (há mais de um quando o banco já foi restaurado antes), escolha o mais recente e anote a pergunta no `ambientes.md`.

**Confira:** a documentação não diz em que fuso o seletor trabalha. O nome do serviço criado traz a data e a hora (`AAAAMMDD-HHMM`): compare com T. Se estiver deslocado 3 horas, o seletor usou o outro fuso; apague o serviço criado e restaure de novo com o horário corrigido. Para evitar a dúvida, a CLI aceita o instante com fuso explícito [B3]:

```sh
railway postgres pitr restore --project <id do projeto> --environment producao --service Postgres --at 2026-12-11T17:40:00Z
```

5. Espere o serviço novo subir: ele carrega o backup completo e reaplica o WAL até T [B1].

**✔ Confira:**

- existe o serviço `Postgres-restored-AAAAMMDD-HHMM`, com deploy verde;
- os logs dele terminam com `database system is ready to accept connections`;
- em **Settings** → rede, ele **não** tem domínio público nem TCP proxy (ADR-0011 §5.2). Se tiver, remova antes de seguir;
- o `Postgres` original continua lá, intocado [B1].

6. **Confira o banco restaurado.** Túnel na porta 5434 com o Service Instance ID do **serviço restaurado**, e outro na 5433 com o do `Postgres` original. Em um terceiro terminal:

```sh
"$PGBIN/psql" -h 127.0.0.1 -p 5434 -U helinho -d helinho -Atc "select timeline_id from pg_control_checkpoint()" -c "select max(\"MigrationId\") from \"__EFMigrationsHistory\"" -c "select count(*) from \"Students\""
```

Repita com `-p 5433`.

**✔ Confira:**

- a linha do tempo (`timeline_id`, primeira linha) da 5434 é **maior** que a da 5433. É assim que se distingue a cópia restaurada do original: toda restauração abre uma linha do tempo nova;
- a última migração da 5434 é a esperada para T (se a causa foi uma migração, ela **não** aparece);
- a contagem de alunos faz sentido para T.

Feche os dois túneis.

### 1.4 Trocar a referência do `helinho-web`

O `helinho-web` acha o banco pela `ConnectionStrings__Default`, montada pelo Terraform com referências ao serviço `Postgres` (`infra/railway/modules/ambiente/main.tf`):

```text
Host=${{Postgres.PGHOST}};Port=${{Postgres.PGPORT}};Database=${{Postgres.PGDATABASE}};Username=${{Postgres.PGUSER}};Password=${{Postgres.PGPASSWORD}};Timeout=5;Command Timeout=30
```

Não há senha escrita nesse valor, só referências. O serviço restaurado nasce com as mesmas variáveis do original [B1], então basta trocar o nome do serviço nas cinco referências.

**Antes, se a causa foi uma migração:** o código que volta ao ar não pode trazê-la, ou o pre-deploy `migrate` a aplica de novo no banco restaurado. Use **Rollback** para o deploy anterior a ela ([`producao-deploy.md`, Voltar atrás](producao-deploy.md#voltar-atrás-rollback); a imagem fica guardada 120 horas no Pro). Passado esse prazo, só depois de um PR que reverta a migração ter passado pela homologação.

1. `helinho-web` → **Variables** → `ConnectionStrings__Default`. **✔ Confira:** o valor é igual ao bloco acima. Copie-o para uma nota (ele não tem segredo): é o valor para a volta, na [1.5](#15-voltar-ao-desenho-do-terraform-consolidação).
2. Troque `Postgres.` por `Postgres-restored-AAAAMMDD-HHMM.` nas **cinco** referências e salve.

**Confira:** a documentação não mostra referência a serviço com hífen no nome. Ao digitar `${{`, o painel sugere serviços e variáveis: escolha pela sugestão, que escreve a referência do jeito que a Railway entende. Se o painel marcar a referência como inválida, pare e registre.

3. A Railway prepara a mudança como alteração pendente: **Details**, no topo do projeto, para revisar, e **Deploy** [B2].
4. Volte o web ao ar: o **Rollback** do aviso acima, se a causa foi migração; senão, **Redeploy** do deploy removido na [1.3](#13-restaurar-para-um-instante) ou `Cmd+K` → **Deploy Latest Commit**.

**✔ Confira:** deploy verde; `/health/ready` responde `200`; login no painel funciona; um dado que você sabe que mudou depois de T aparece como estava em T.

5. **Congele o Terraform.** O `apply` reescreve a `ConnectionStrings__Default` com o valor do código e devolveria o web ao banco do incidente. Anote no `ambientes.md` ("Registro de mudanças"): "`helinho-web` aponta para `Postgres-restored-AAAAMMDD-HHMM` desde <data>; sem `terraform apply` até a consolidação".
6. Refaça as exclusões: [Parte 3](#parte-3--refazer-as-exclusões-lgpd). Faça agora, antes de avisar os usuários de que o sistema voltou.
7. Faça uma cópia externa do banco restaurado ([2.4](#24-rotina-semanal), com o Service Instance ID do serviço restaurado). O serviço restaurado **não tem PITR** [B1]: até a consolidação, essa cópia e o backup de volume são a única volta.

### 1.5 Voltar ao desenho do Terraform (consolidação)

O serviço restaurado está fora do Terraform, sem PITR e sem agenda de backup de volume. A consolidação copia o banco dele para o `Postgres` original, que é o do Terraform e continua com o PITR ligado, e devolve a referência do web. **Faça no mesmo dia ou no seguinte**, em horário combinado: o web fica fora do ar por alguns minutos.

**Proposta, para o banco pequeno de hoje:** se a janela do incidente permitir mais alguns minutos fora do ar, dá para pular a [1.4](#14-trocar-a-referência-do-helinho-web) e fazer direto esta seção (passos 2 a 5 e 7), com a [Parte 3](#parte-3--refazer-as-exclusões-lgpd) feita no serviço restaurado antes da cópia. A troca da 1.4 serve para voltar ao ar mais rápido quando a cópia demorar.

1. **Só se precisar investigar o incidente:** faça antes uma cópia externa do `Postgres` original ([2.4](#24-rotina-semanal)), com o sufixo `-incidente`. Ela entra na retenção de 90 dias como as outras.
2. Tire o web do ar: `helinho-web` → **Deployments** → três pontos do deploy ativo → **Remove**.
3. Abra os dois túneis: **5433 → `Postgres` original** e **5434 → serviço restaurado**. Rode a conferência da linha do tempo da [1.3](#13-restaurar-para-um-instante), passo 6.

**✔ Confira:** a 5434 tem linha do tempo **maior** que a 5433. Se não tiver, as portas estão trocadas: feche os túneis e abra de novo. **O passo seguinte apaga o banco da 5433.**

4. Copie o restaurado por cima do original, numa transação só. As duas senhas são iguais (a cópia herdou as variáveis), então leia-a uma vez com `read -rs` ([Convenções](#convenções)):

```sh
"$PGBIN/pg_dump" -h 127.0.0.1 -p 5434 -U helinho -d helinho -Fc | "$PGBIN/pg_restore" -h 127.0.0.1 -p 5433 -U helinho -d helinho --clean --if-exists --no-owner --single-transaction
```

**✔ Confira:** termina sozinho, sem linha `error:`. Com `--single-transaction`, qualquer erro desfaz tudo e o original fica como estava.

**Se der errado:** fica parado → ainda há conexão no original: confira que o deploy do web foi mesmo removido, interrompa com `Ctrl+C` e repita.

5. Rode de novo as três consultas da [1.3](#13-restaurar-para-um-instante), passo 6, nas duas portas.

**✔ Confira:** a última migração e a contagem de alunos são **iguais** nas duas (a linha do tempo continua diferente, e é assim mesmo).

O `--clean` apaga e recria só os objetos que existem na cópia. Uma tabela criada pela migração ruim, que a cópia não tem, continua no original. Compare as listas de tabelas:

```sh
"$PGBIN/psql" -h 127.0.0.1 -p 5433 -U helinho -d helinho -Atc "select tablename from pg_tables where schemaname = 'public' order by 1" > "$HOME/.helinho-infra/tabelas-original.txt"
```

```sh
"$PGBIN/psql" -h 127.0.0.1 -p 5434 -U helinho -d helinho -Atc "select tablename from pg_tables where schemaname = 'public' order by 1" | diff "$HOME/.helinho-infra/tabelas-original.txt" -
```

**✔ Confira:** o `diff` não imprime nada. Se imprimir linhas com `<`, são tabelas que só o original tem: apague cada uma **na 5433** (`drop table "<nome>" cascade`) e compare de novo. Depois, `rm "$HOME/.helinho-infra/tabelas-original.txt"`. Feche os túneis e rode `unset PGPASSWORD`.

6. Devolva a referência: `helinho-web` → **Variables** → `ConnectionStrings__Default` → cole o valor guardado na [1.4](#14-trocar-a-referência-do-helinho-web), passo 1 → **Details** → **Deploy**. No terminal do Terraform:

```sh
terraform -chdir=infra/railway plan
```

**✔ Confira:** `No changes.` É a prova de que o valor voltou exatamente ao do código. Se o `plan` mostrar mudança em `railway_variable_collection.web`, o valor colado difere: corrija pelo painel até o `plan` ficar limpo (não use o `apply` para isso: ele também reimplanta o web).

7. Volte o web ao ar (**Redeploy** do deploy removido) e confira `/health/ready` `200`, login no painel e o dado de T.
8. Tire a nota de congelamento do `ambientes.md` e registre a consolidação.
9. **Proposta:** apague o serviço restaurado 7 dias depois, se nada mais apontar para ele: serviço `Postgres-restored-…` → **Settings** → apagar o serviço. Antes de confirmar, leia de novo o nome: **nunca** apague o `Postgres` (o Terraform o protege com `prevent_destroy`, o painel não). Ele guarda dado pessoal e cobra volume enquanto existir.

**Depois da consolidação:** o PITR do original continua com o histórico inteiro, inclusive o trecho entre o incidente e a consolidação. Restaurar para um instante desse trecho traz de volta o estado do incidente.

---

## Parte 2 — Cópia externa semanal (`pg_dump`)

O backup de volume e o PITR ficam no mesmo projeto da Railway [B2]: só a cópia externa sobrevive à perda do projeto ou da conta (ADR-0011 §5.3).

### 2.1 Proposta para decidir

Nada aqui cria conta nem roda sozinho. Os requisitos vêm do ADR-0011 §5.3; o desenho é proposta deste runbook, para o Henrique aceitar ou trocar.

> **Destino adiado (Henrique, 12/12/2026, ADR-0011 "Aceite").** Não há disco externo, então a proposta abaixo não vale por enquanto. A alternativa em nuvem (bucket com a cópia já cifrada pelo `age`) é fornecedor novo: pede ADR próprio e menção no contrato com a FUNDHAS (#37). O destino e o ensaio da [2.6](#26-ensaio-de-restauração) continuam obrigatórios **antes do primeiro dado real**.

| Item | Proposta | Por quê | Alternativa |
|---|---|---|---|
| Destino | **Disco externo dedicado**, formatado como APFS criptografado, guardado longe do Mac quando não está em uso | Fora da Railway e sem fornecedor novo: o ADR-0007 §6 exige ADR para fornecedor novo, e o dado é de menores | Bucket em outro provedor (Backblaze B2, Cloudflare R2, Amazon S3): sobrevive a roubo ou incêndio, mas é fornecedor novo, pede ADR, aval da contratante e conta nova. **Não use** iCloud Drive, Dropbox ou Google Drive pessoal: fornecedor novo e cópias de versão fora do controle da retenção |
| Cifra | `age` com frase-senha (`age -p`), direto do `pg_dump`, sem arquivo em claro no disco | Mesmo padrão do backup do estado (`railway-runbook.md` [5.7](railway-runbook.md#57-backup-cifrado-do-estado)) | Par de chaves do `age` (`age-keygen`): cifra sem digitar frase, mas a chave privada vira mais um arquivo a guardar |
| Chave | Entrada própria no gerenciador de senhas, **"Helinho — frase do pg_dump de produção"**, gerada por ele, diferente da frase do estado e da senha do disco. Nunca no disco, nunca em arquivo ao lado da cópia | ADR-0011 §5.3: a chave nunca junto do arquivo | — |
| Frequência | Toda segunda-feira, por lembrete na sua agenda; e também antes de toda migração de contração, de todo `apply` que toque o `Postgres` e de toda rotação da senha do banco | ADR-0011 §5.3 e `railway-runbook.md` 8.4 | — |
| Retenção | **90 dias**, pela data do arquivo; a mais nova nunca é apagada | ADR-0011 §5.3; o prazo entra no aviso de retenção à contratante (#37) | — |
| Ensaio de restauração | Antes do primeiro dado real (obrigatório) e, depois, a cada 3 meses (proposta) | ADR-0011 §5.3 | — |
| Registro de exclusões | Nota no gerenciador de senhas, **"Helinho — exclusões LGPD"**, com id do aluno e data de cada exclusão, 90 dias | Os logs da Railway guardam 30 dias no Pro [B4]; uma cópia de 89 ou 90 dias traz exclusões que os logs já não mostram ([Parte 3](#parte-3--refazer-as-exclusões-lgpd)) | — |

**Sem automação, de propósito.** Uma rotina que rodasse sozinha precisaria guardar em algum lugar a chave SSH ou um token da Railway e a frase do `age`, e escolher onde rodar. Isso é decisão nova, com ADR.

**Limite do disco único:** se o disco for perdido junto com o Mac (roubo, incêndio), restam só as cópias de dentro da Railway. Se isso não for aceitável, é a alternativa do bucket, com ADR.

### 2.2 Preparar o disco (uma vez)

1. Utilitário de Disco → selecione o disco → **Apagar** → formato **APFS (Criptografado)**, nome `helinho-copias`. A senha do disco vem do gerenciador de senhas, numa entrada própria ("Helinho — disco das cópias").
2. Crie a pasta:

```sh
mkdir -m 700 /Volumes/helinho-copias/helinho-producao
```

```sh
diskutil info /Volumes/helinho-copias | grep -i filevault
```

**✔ Confira:** `FileVault: Yes` (é o nome que o `diskutil` dá a volume APFS criptografado).

3. Crie no gerenciador de senhas a entrada "Helinho — frase do pg_dump de produção" (sugestão: frase de 6 palavras gerada por ele) e a nota "Helinho — exclusões LGPD", vazia.
4. Ejete: `diskutil eject /Volumes/helinho-copias`.

### 2.3 Antes da primeira cópia de produção

O primeiro `pg_dump` de produção é o passo 12 do ADR-0011 §10, logo depois do primeiro master. Faça a [2.4](#24-rotina-semanal) e, em seguida, o ensaio da [2.6](#26-ensaio-de-restauração): ele é obrigatório antes do primeiro dado real.

### 2.4 Rotina semanal

Cerca de 15 minutos. Também antes de migração de contração ou de `apply` que toque o `Postgres`; nesses casos, acrescente um sufixo ao nome do arquivo (`-antes-<motivo>`).

1. Conecte e destrave o disco. **✔ Confira:** `ls /Volumes/helinho-copias/helinho-producao` não dá erro.
2. Em um terminal da CLI, abra o túnel na porta 5433 com o Service Instance ID do `Postgres` do projeto **`helinho-producao`** ([8.4](railway-runbook.md#abrir-o-túnel)).
3. Em outro terminal da CLI, confira o alvo:

```sh
"$PGBIN/psql" -h 127.0.0.1 -p 5433 -U helinho -d helinho -Atc "select current_database(), count(*) from \"AspNetUsers\""
```

**✔ Confira:** `helinho|<n>`, com `n` maior que zero. Se pedir senha, guarde-a com `read -rs` ([Convenções](#convenções)) antes do passo 5.

4. Prepare o nome do arquivo. O `umask 077` faz o arquivo nascer legível só por você:

```sh
umask 077
```

```sh
setopt pipefail   # opção do zsh; no bash seria set -o pipefail
```

```sh
ARQ="/Volumes/helinho-copias/helinho-producao/helinho-producao-$(date -u +%Y%m%d-%H%M).dump.age"
```

5. Faça a cópia, cifrada no caminho, sem arquivo em claro:

```sh
"$PGBIN/pg_dump" -h 127.0.0.1 -p 5433 -U helinho -d helinho -Fc | age -p -o "$ARQ"
```

**✔ Confira:** o `age` pede a frase duas vezes (cole a do gerenciador de senhas) e o comando termina sem erro.

6. Prove que a cópia abre e tem dados:

```sh
age -d "$ARQ" | "$PGBIN/pg_restore" --list | grep -c 'TABLE DATA'
```

**✔ Confira:** pede a frase e imprime um número maior que zero (uma linha por tabela com dados). Anote o número ao lado da data, na própria nota de exclusões ou numa nota da rotina.

**Se der errado:** erro de frase, de formato ou `0` → apague o arquivo (`rm "$ARQ"`) e repita a partir do passo 5. Um arquivo que não abre não conta como cópia.

7. Feche o túnel (`Ctrl+C`) e rode `unset PGPASSWORD`, se a leu.
8. **Retenção de 90 dias.** Liste o que passou do prazo:

```sh
find /Volumes/helinho-copias/helinho-producao -name 'helinho-producao-*.dump.age' -mtime +90 -print
```

Confira que a lista **não** inclui a cópia de hoje nem a mais nova. Então apague:

```sh
find /Volumes/helinho-copias/helinho-producao -name 'helinho-producao-*.dump.age' -mtime +90 -delete
```

**✔ Confira:** `ls -l /Volumes/helinho-copias/helinho-producao` mostra só arquivos dos últimos 90 dias, e o de hoje está lá.

9. **Registro de exclusões.** Painel → projeto `helinho-producao` → **Observability** → consulta [B4]:

```text
logs{service=helinho-web "excluído pelo usuário"}
```

Cada exclusão de aluno gera uma linha `Aluno <StudentId> excluído pelo usuário <UserId> em <DeletedAt>.` (só ids e data, Issue #373). Copie para a nota "Helinho — exclusões LGPD" as linhas novas desde a semana passada (id do aluno e data) e apague da nota as de mais de 90 dias.

10. **Saúde das outras cópias** (só produção): `Postgres` → aba **Backups**.

**✔ Confira:** o intervalo do PITR termina há poucos minutos (o envio do WAL está funcionando) e existe backup de volume diário de hoje ou de ontem. Para uma segunda opinião sobre o PITR: `railway postgres pitr status --project <id do projeto> --environment producao --service Postgres` [B3].

**Se der errado:** o intervalo do PITR parou no passado → o envio do WAL falhou. Veja os logs do `Postgres` e registre no `ambientes.md`; até resolver, faça a cópia externa todo dia.

11. Ejete o disco (`diskutil eject /Volumes/helinho-copias`) e guarde-o longe do Mac.

**Plano B, se o túnel não abrir:** o plano B do [8.4](railway-runbook.md#plano-b-dump-dentro-do-contêiner-e-cópia-por-scp), no projeto de produção, com uma diferença: o dump chega em claro ao Mac. Cifre direto para o disco (`age -p -o "$ARQ" "$DUMP"`), faça a conferência do passo 6 e só então apague o arquivo em claro (`rm "$DUMP"`) e o do contêiner.

### 2.5 Antes de migração de contração

A lista "Migração compatível" de [`producao-deploy.md`](producao-deploy.md#migração-compatível-expandcontract) manda publicar contração em deploy separado. Antes de publicar uma (`DropColumn`, `RenameColumn`, `AlterColumn` para `nullable: false`, `DropTable`), faça a [2.4](#24-rotina-semanal) com o sufixo `-antes-<nome da migração>`. O PITR também cobre, mas só esta cópia sobrevive à perda do projeto.

### 2.6 Ensaio de restauração

Restaura a cópia mais recente num PostgreSQL 17 descartável, na sua máquina, e confere o que voltou. **Antes do primeiro dado real** (obrigatório, ADR-0011 §5.3) e, depois, a cada 3 meses (proposta).

**Dado real na máquina.** Depois do primeiro dado real, o ensaio põe dado de menores no Docker do Mac por alguns minutos. Só com o FileVault ligado ([Preparar](#preparar-uma-vez)), e o contêiner é apagado no fim. Se preferir não fazer assim, a alternativa é restaurar num serviço temporário no projeto de produção, que fica para uma Issue.

1. Docker Desktop aberto. Suba um PostgreSQL 17 descartável, preso a `127.0.0.1` e sem volume nomeado:

```sh
docker run --rm -d --name helinho-ensaio -e POSTGRES_HOST_AUTH_METHOD=trust -p 127.0.0.1:5435:5432 postgres:17
```

O `trust` (sem senha) só serve porque a porta escuta apenas em `127.0.0.1` e o contêiner some no passo 5. Nunca use isso em servidor.

```sh
"$PGBIN/pg_isready" -h 127.0.0.1 -p 5435
```

**✔ Confira:** `accepting connections` (pode levar alguns segundos).

2. Escolha a cópia mais recente e restaure-a, decifrando no caminho:

```sh
ARQ="$(ls -t /Volumes/helinho-copias/helinho-producao/helinho-producao-*.dump.age | head -n 1)"
```

```sh
age -d "$ARQ" | "$PGBIN/pg_restore" -h 127.0.0.1 -p 5435 -U postgres -d postgres --create --no-owner --no-acl --exit-on-error
```

**✔ Confira:** pede a frase e termina sem erro. O `--create` cria o banco `helinho` a partir da cópia.

3. Confira o que voltou:

```sh
"$PGBIN/psql" -h 127.0.0.1 -p 5435 -U postgres -d helinho -Atc "select max(\"MigrationId\") from \"__EFMigrationsHistory\"" -c "select count(*) from \"AspNetUsers\"" -c "select count(*) from \"Students\""
```

**✔ Confira:**

- a última migração é a do commit publicado em produção (o arquivo mais recente de `src/Helinho.Infrastructure/Persistence/Migrations/` naquele commit);
- as contagens batem com o painel de produção no dia da cópia (antes do primeiro dado real: o master e nenhum aluno).

4. Mede o tempo: anote quantos minutos o passo 2 levou. É o tempo mínimo de uma restauração a partir desta cópia (RTO).
5. Apague o contêiner (o `--rm` leva junto o volume anônimo):

```sh
docker stop helinho-ensaio
```

```sh
docker ps -a --filter name=helinho-ensaio --format '{{.Names}}'
```

**✔ Confira:** não imprime nada.

6. Anote data, arquivo usado, tempo e resultado: o primeiro ensaio em `producao-deploy.md` ("Antes do primeiro deploy de produção"); os seguintes no `ambientes.md`.

### 2.7 Restaurar a partir da cópia externa

**Quando:** o projeto, o volume ou a conta foram perdidos, ou as cópias da Railway não servem. É o caminho B do [8.5](railway-runbook.md#b-pg_restore-de-um-dump-qualquer-banco-vazio-ou-o-próprio), em produção e sem arquivo em claro.

1. Se o projeto não existe mais, recrie o ambiente pelo Terraform com o estado de produção ([8.9](railway-runbook.md#89-onde-fica-o-estado-do-terraform), "Recuperar o estado de um backup", e os passos 4 a 6 do `railway-runbook.md`). O banco novo nasce vazio.
2. Tire o web do ar (**Remove** do deploy ativo).
3. Túnel na porta 5433 com o Service Instance ID do `Postgres` de destino. Confira o alvo como na [2.4](#24-rotina-semanal), passo 3 (banco novo: `relation "AspNetUsers" does not exist`, e tudo bem).
4. Restaure numa transação só:

```sh
age -d "$ARQ" | "$PGBIN/pg_restore" -h 127.0.0.1 -p 5433 -U helinho -d helinho --clean --if-exists --no-owner --single-transaction
```

**✔ Confira:** termina sem `error:`.

Se o banco de destino não estava vazio, as tabelas que a cópia não tem continuam lá: compare a lista de tabelas do banco com a da cópia (`age -d "$ARQ" | "$PGBIN/pg_restore" --list | grep ' TABLE public '`) e apague as que sobram, como na [1.5](#15-voltar-ao-desenho-do-terraform-consolidação), passo 5.

5. Refaça as exclusões ([Parte 3](#parte-3--refazer-as-exclusões-lgpd)), com T igual à data e hora do nome do arquivo (UTC). Para cópias com mais de 30 dias, a fonte é a nota "Helinho — exclusões LGPD".
6. Volte o web ao ar (**Deploy Latest Commit**) e confira `/health/ready` `200` e o login.
7. Se o projeto foi recriado: ligue de novo o PITR ([1.1](#11-ligar-o-pitr)) e a agenda de backup de volume ([8.3](railway-runbook.md#83-backup-de-volume-da-railway)).

---

## Parte 3 — Refazer as exclusões (LGPD)

A exclusão de um aluno (#373) vale na hora no banco, mas uma cópia anterior a ela traz o aluno de volta. Depois de **qualquer** restauração (PITR, backup de volume ou `pg_dump`), refaça as exclusões feitas depois de T (ADR-0011 §5.3).

**A fonte é a auditoria da exclusão:** a linha de log `Aluno <StudentId> excluído pelo usuário <UserId> em <DeletedAt>.`, com `DeletedAt` em UTC. Nos últimos 30 dias ela está nos logs da Railway [B4]; para trás, na nota "Helinho — exclusões LGPD" ([2.4](#24-rotina-semanal), passo 9).

1. **Monte a lista.** Painel → **Observability** → `logs{service=helinho-web "excluído pelo usuário"}` [B4], e a nota, se T tiver mais de 30 dias. Fique com os `StudentId` cujo `DeletedAt` é **depois de T** (compare em UTC).
2. **Confira contra o banco do incidente** (só no PITR, quando o `Postgres` original ainda existe). Abra os dois túneis como na [1.5](#15-voltar-ao-desenho-do-terraform-consolidação), passo 3 (5433 no original, 5434 no restaurado, com a conferência da linha do tempo):

```sh
umask 077
```

```sh
"$PGBIN/psql" -h 127.0.0.1 -p 5434 -U helinho -d helinho -Atc 'select "Id" from "Students" order by 1' > "$HOME/.helinho-infra/ids-restaurado.txt"
```

```sh
"$PGBIN/psql" -h 127.0.0.1 -p 5433 -U helinho -d helinho -Atc 'select "Id" from "Students" order by 1' > "$HOME/.helinho-infra/ids-original.txt"
```

```sh
comm -23 "$HOME/.helinho-infra/ids-restaurado.txt" "$HOME/.helinho-infra/ids-original.txt"
```

O resultado são os alunos que existiam em T e não existem mais no banco do incidente. Cada um deles está **na lista do passo 1** (exclusão legítima: refazer) **ou foi perdido pelo incidente** (é o que a restauração recuperou: manter). Um id que está no `comm` e não está nem na lista nem na explicação do incidente → pare e investigue antes de seguir.

Os arquivos têm só ids. Apague-os ao terminar o passo 4:

```sh
rm "$HOME/.helinho-infra/ids-restaurado.txt" "$HOME/.helinho-infra/ids-original.txt"
```

3. **Refaça cada exclusão pelo painel**, com o login de master, no banco já restaurado (o que o web usa agora): abra `https://<domínio de produção>/Alunos/Excluir/<StudentId>`, digite a matrícula que a página mostra e confirme. O painel apaga tudo do aluno numa transação e grava uma linha nova de auditoria.

**✔ Confira:** a mensagem "Aluno excluído. O cadastro e todos os dados dele foram apagados." Se a página responder **404**, o aluno não existia em T (foi criado e excluído depois): nada a fazer.

4. **Confira que nenhum voltou.** Com o túnel do banco que o web usa e os ids da lista separados por vírgula, entre aspas simples:

```sh
"$PGBIN/psql" -h 127.0.0.1 -p <porta> -U helinho -d helinho -Atc "select count(*) from \"Students\" where \"Id\" in ('<id1>','<id2>')"
```

**✔ Confira:** `0`.

5. Registre na nota "Helinho — exclusões LGPD": "refeitas em <data> depois da restauração para T = <T>", com a quantidade.

---

## Não confirmado

| # | Ponto | Onde é tratado |
|---|---|---|
| 1 | ~~Se a aba **Backups** avisa sobre a imagem fixada por digest~~ Respondido em 13/12/2026: recusa o PITR; imagem pela tag `17` (#527) | [1.1](#11-ligar-o-pitr) |
| 2 | Nomes exatos das variáveis `WAL_ARCHIVE_*` e das de restauração (`WAL_RECOVER_FROM_*`, `POSTGRES_RECOVERY_TARGET_*`, vindas dos scripts da imagem) | [1.1](#11-ligar-o-pitr), passo 3; ADR-0011 §13 item 3 |
| 3 | Em que fuso o seletor de data e hora do PITR trabalha | [1.3](#13-restaurar-para-um-instante), passo 4 |
| 4 | Quanto tempo o WAL leva para chegar ao bucket (a documentação dá cerca de 1 minuto só para o MySQL) | [1.2](#12-ensaio-na-homologação), passo 4 |
| 5 | Referência `${{…}}` a serviço com hífen no nome | [1.4](#14-trocar-a-referência-do-helinho-web), passo 2 |
| 6 | Se o `apply` devolve a `ConnectionStrings__Default` mudada no painel. O runbook supõe que sim e congela o Terraform | [1.4](#14-trocar-a-referência-do-helinho-web), passo 5 |
| 7 | Versão mínima da CLI com `railway postgres pitr` | [1.3](#13-restaurar-para-um-instante), [2.4](#24-rotina-semanal) |
| 8 | Se o serviço restaurado nasce sem domínio público e sem TCP proxy | [1.3](#13-restaurar-para-um-instante), passo 5 |
| 9 | Se o PITR exige o plano Pro (só o blog oficial diz; ADR-0011 §13 item 1) | ADR-0011 §4 |

## Fontes

Consultadas em **11/12/2026**. Nenhuma das páginas mostra data de atualização.

| # | Assunto | Fonte |
|---|---|---|
| B1 | PITR: Enable PITR, bucket `Postgres-PITR`, variáveis `WAL_ARCHIVE_*`, backup completo semanal e diferencial diário, 4 completos guardados, Restore to this moment, serviço `<origem>-restored-AAAAMMDD-HHMM` com a imagem e as variáveis da origem, original intocado, troca manual, serviço restaurado sem PITR, Disable PITR apaga o bucket, credencial de leitura e escrita, tag da versão maior | https://docs.railway.com/volumes/point-in-time-recovery |
| B2 | Backups de volume: agendas e retenção (6, 27 e 89 dias), só no mesmo projeto e ambiente, Restore com alteração pendente (Details e Deploy), "still under development" | https://docs.railway.com/reference/backups |
| B3 | CLI: `railway postgres pitr status`, `enable`, `restore --at` (RFC 3339, horário local ou duração), `--new-service-name` | https://docs.railway.com/cli/postgres |
| B4 | Logs: Observability, busca por texto entre aspas, retenção de 30 dias no Pro | https://docs.railway.com/guides/logs |

Documentos do repositório usados como especificação: `docs/architecture/ADR-0011-producao.md`, `docs/handoff/471.md`, `infra/railway/README.md`, `infra/railway/modules/ambiente/main.tf`, `docs/operations/railway-runbook.md`, `docs/operations/producao-deploy.md`, `docs/handoff/373.md` e `src/Helinho.Web/Pages/Alunos/Excluir.cshtml.cs` (linha de auditoria).
