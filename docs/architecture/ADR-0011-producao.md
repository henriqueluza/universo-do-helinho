# ADR-0011 — Produção na Railway: banco, backup, réplicas, limites e custos

**Data:** 11/12/2026 · **Status:** aceito em 12/12/2026 (Henrique; ver "Aceite") · **Autor:** agente de implementação, Issue #464 · **Decisor:** Henrique
**Base:** ADR-0001 §2 e §7, ADR-0002 (§5.2, §6, §9, §10.1, §11, §12 D1, D4 e D5, §16), ADR-0007 §5 (M14, IA-4, IA-7) e §6 (região us-east4 e fornecedores), ADR-0008 (`ADR-0008-estado-remoto-terraform.md`), ADR-0010 §9 (variáveis do push) e §11 (push só depois do contrato), `docs/operations/producao-deploy.md`, `custos.md`, `ambientes.md`, `infra/railway/`.

**Nível de arquitetura:** `clean`. Este ADR não muda o nível.

**Este PR é só documentação.** Nenhum código, Terraform ou workflow entra aqui. A seção 12 lista o que vira Issue depois do aceite. `terraform plan`, `apply`, criação de projeto, conta, token e cliques no painel são só do Henrique.

---

## Aceite (12/12/2026)

O Henrique respondeu às decisões da seção 1 da #465 (registro na #519):

1. **ADR aceito** com as recomendações de H1 a H12 como estão, inclusive H5 (2 vCPU / 1 GB no web e no `Postgres`) e H6 (teto de referência US$ 40, alerta em US$ 30, sem limite rígido).
2. **Limite de login por IP: não entra.** Fica só o limite de concorrência do login (#482: 8 simultâneos, fila de 100), porque escolas saem pelo mesmo IP (NAT). Rever com os logs da primeira semana de produção (seção 10, passo 15).
3. **Destino do `pg_dump` externo: adiado (pendência).** Não há disco externo; o bucket em nuvem com a cópia já cifrada pelo `age` é fornecedor novo e pede ADR próprio e menção no contrato com a FUNDHAS (#37). **Prazo: antes do primeiro dado real**, a 5.3 continua exigindo o destino e um ensaio de restauração a partir do dump (`banco-runbook.md` 2.1).
4. **Chaves do Data Protection sem cifra na homologação** (achado LOW do `insecure-defaults`): risco aceito, porque a homologação só tem dados sintéticos. A produção continua exigindo o certificado (H11, 5.6).

A `CollapseKey` = tipo da notificação (ADR-0010 §4.3) foi mantida na mesma resposta.

## Decisões que só o Henrique pode tomar

Uma linha cada; a recomendação está na seção indicada.

| # | Decisão | Recomendação | Seção |
|---|---|---|---|
| H1 | Plano do workspace: confirmar Pro (ou subir para Pro) antes da produção | Pro: assinatura de US$ 20 por mês, que vira US$ 20 de uso incluído | 4 |
| H2 | Banco de produção: opção A, B, C ou D | B (imagem Postgres da Railway + PITR + backups de volume + `pg_dump` externo) | 5 |
| H3 | Aceitar RPO de minutos e RTO de até 1 hora, sem alta disponibilidade | aceitar | 5.3 |
| H4 | Réplicas do `helinho-web` | 1 réplica no lançamento | 6 |
| H5 | Limites de CPU e memória por réplica (painel) | web 2 vCPU / 1 GB; `Postgres` 2 vCPU / 1 GB (corrigido pelo teste de carga, #473) | 7 |
| H6 | Teto de gasto mensal da Railway (#38, C04) e se liga o limite rígido | teto US$ 40, alerta em US$ 30, sem limite rígido | 8.3 |
| H7 | Compras fora da Railway: Brevo Starter (M14) e chave da Anthropic na conta da contratante (IA-4) | as duas antes do primeiro dado real | 9 |
| H8 | `Fcm` em produção só depois do contrato de tratamento com a FUNDHAS (ADR-0010 §11, #37) | `push_provider = "Off"` até lá | 9 |
| H10 | Tamanho do volume do banco | 50 GB (padrão do Pro), cobrado só pelo usado; revisão ao passar de 80% | 5.5 |
| H11 | Cifrar em repouso as chaves do Data Protection (`ProtectKeysWith*`, delegado pelo ADR-0002 D4) | cifrar com certificado X.509 antes do primeiro dado real | 5.6 |
| H12 | Upgrade de versão maior do PostgreSQL (delegado pelo ADR-0002 §6) | ficar no 17; planejar o 18 até 11/2029 | 5.7 |
| H9 | Data de ligar a produção (reabre a D1 do ADR-0002, decidida em 11/12/2026: produção sobe com o push) | depois dos passos 1 a 5 da seção 10 | 10 |

---

## 1. Contexto

O `producao-deploy.md` ("Antes do primeiro deploy de produção") exige um ADR de produção com o plano do banco (alta disponibilidade e PITR), a região e os custos. O ADR-0002 deixa para ele quatro pontos: refazer a escolha do banco (§6), o upgrade assistido de versão maior do PostgreSQL (§6), cifrar em repouso as chaves do Data Protection (`ProtectKeysWith*`, D4) e reavaliar o IaC nativo da Railway (D5). A região já está decidida: `us-east4` (ADR-0007 §6). Em 11/12/2026 o Henrique decidiu que a produção sobe junto com o push (ADR-0010).

Restrições que continuam valendo: um mantenedor; volume baixo e não informado pela contratante ("algumas centenas de alunos", ADR-0001 §2; C13 sem resposta, #38); gasto mínimo sem teto aprovado (C04); dados de menores (ADR-0001 §7, ADR-0007 §6); o provider comunitário 0.6.3 e suas limitações (ADR-0002 §4.3).

**Fora deste ADR:** os pré-requisitos de dado real do ADR-0001 §7 e a lista de `ambientes.md` ("O que falta para ligar a produção"), que seguem nas Issues e ADRs deles.

## 2. Fontes (todas consultadas em 11/12/2026)

Nenhuma página da documentação nem a de preços da Railway mostra data de atualização; a data abaixo é a da leitura.

| # | Assunto | Fonte |
|---|---|---|
| R1 | Preços e planos (assinatura, uso incluído, vCPU, memória, volume, egress, réplicas por plano, teto por serviço) | https://railway.com/pricing e https://docs.railway.com/reference/pricing/plans |
| R2 | Backups de volume (agenda, retenção, custo, restauração, limites, "still under development") | https://docs.railway.com/reference/backups |
| R3 | PITR (pgBackRest, WAL num bucket, 4 backups completos, restauração em serviço irmão) | https://docs.railway.com/volumes/point-in-time-recovery |
| R4 | Cobrança do bucket | https://docs.railway.com/storage-buckets/billing |
| R5 | Postgres de alta disponibilidade (Patroni, etcd, HAProxy) | https://docs.railway.com/databases/postgresql-ha |
| R6 | Postgres do template (imagem `ghcr.io/railwayapp-templates/postgres-ssl`, nó único) | https://docs.railway.com/guides/postgresql |
| R7 | Volumes (tamanho por plano, "Replicas cannot be used with volumes") | https://docs.railway.com/reference/volumes |
| R8 | Réplicas e balanceamento (aleatório, sem sticky session) | https://docs.railway.com/reference/scaling |
| R9 | Alerta e limite rígido de gasto | https://docs.railway.com/reference/usage-limits |
| R10 | Região `us-east4-eqdc4a` ("US East Metal", Virgínia) | https://docs.railway.com/reference/deployment-regions |
| R11 | Healthcheck, sobreposição e drenagem de deploy | https://docs.railway.com/reference/healthchecks e https://docs.railway.com/deployments/deployment-teardown |
| R12 | Guia de Postgres em produção, blog oficial de 15/10/2026: "A Pro workspace is required to enable PITR and create manual or scheduled volume backups" | https://blog.railway.com/p/guide-production-postgres-on-railway |
| R14 | Data Protection: com local de persistência explícito, as chaves deixam de ser cifradas em repouso; no Linux, a opção nativa é o certificado X.509 (`ProtectKeysWithCertificate`). Página com `updated_at` de 04/12/2026 | https://learn.microsoft.com/aspnet/core/security/data-protection/implementation/key-encryption-at-rest |
| R15 | Fim de suporte do PostgreSQL: 17 em 08/11/2029, 18 em 14/11/2030 | https://www.postgresql.org/support/versioning/ |
| R13 | FCM: "Cloud Messaging (FCM) — No-cost" nos planos Spark e Blaze | https://firebase.google.com/pricing |

O que não foi possível confirmar está na seção 13.

## 3. Decisão (resumo, proposta)

| Item | Proposta | Seção |
|---|---|---|
| Plano | Pro, no workspace onde está a homologação | 4 |
| Banco | Opção B: serviço com a imagem Postgres 17 da Railway, declarado no Terraform, com PITR ligado, backups de volume diário, semanal e mensal, e `pg_dump` externo | 5 |
| Alta disponibilidade | Não agora. Gatilhos de revisão na seção 5.4 | 5.4 |
| Volume do banco | 50 GB (padrão do Pro), cobrado pelo usado; revisão em 80% | 5.5 |
| Chaves do Data Protection | Cifradas em repouso com certificado X.509, em Issue própria | 5.6 |
| Versão do PostgreSQL | 17; upgrade para o 18 planejado antes de 11/2029 | 5.7 |
| Réplicas do web | 1 | 6 |
| Limites por réplica | web 2 vCPU / 1 GB; `Postgres` 2 vCPU / 1 GB (corrigido pelo teste de carga, #473) | 7 |
| Custo | cerca de US$ 12 de uso por mês na produção; fatura do workspace de US$ 20 (Pro), até cerca de US$ 36 no pior cenário | 8 |
| Teto | US$ 40 por mês, decisão H6 | 8.3 |
| IaC | Mantém o Terraform; o IaC nativo da Railway segue como saída (reavaliação do ADR-0002 D5) | 11 |

## 4. Plano do workspace

| | Hobby | Pro |
|---|---|---|
| Assinatura (vira crédito de uso) | US$ 5 | US$ 20 [R1] |
| Volume por serviço | 5 GB | 50 GB, ampliável até 1 TB [R7] |
| Réplicas por serviço | 6 | 42 [R1] |
| Backups de volume e PITR | o blog oficial diz que exigem Pro [R12]; a documentação não diz [R2, R3] | sim |
| Logs guardados | 7 dias | 30 dias (ADR-0002 §11) |
| Imagem guardada para rollback | 72 h | 120 h (ADR-0002 §11) |
| Membros no workspace | não | sim (`custos.md`, fonte https://docs.railway.com/pricing/plans, lida em 18/11/2026) |

**Recomendação (H1): Pro.** Backup agendado e PITR são a razão principal; os 30 dias de log e as 120 h de rollback também pesam em produção. A homologação já roda num "plano pago, nome a confirmar no painel" (`ambientes.md`, Conta e limites). Se for Pro, nada muda na fatura; se for Hobby, a fatura passa de US$ 5 para US$ 20.

## 5. Banco de produção

### 5.1 Opções

| | A. Igual à homologação | **B. Imagem Postgres da Railway + PITR** (recomendada) | C. B + alta disponibilidade | D. Banco gerenciado fora da Railway |
|---|---|---|---|---|
| Serviço | `postgres:17.<minor>@sha256` oficial + volume, no Terraform (ADR-0002 §6) | `ghcr.io/railwayapp-templates/postgres-ssl:17` + volume, no Terraform [R6] | B convertido em cluster Patroni pelo painel: primário + 2 réplicas, 3 etcd, 3 HAProxy no padrão [R5] | Neon, Supabase, RDS ou outro |
| Backup de volume (diário 6 dias, semanal 27, mensal 89) [R2] | sim | sim | sim | do fornecedor |
| PITR [R3] | **não**: a aba Backups da homologação pede a troca da imagem pela `postgres-ssl` para ligar o PITR (`ambientes.md`, 02/12/2026) | sim: WAL de cada commit num bucket, 4 backups completos semanais (cerca de 4 semanas), só a partir de quando for ligado | sim | do fornecedor |
| RPO (perda máxima de dados) | até 24 h (último backup diário) | minutos | minutos | do fornecedor |
| RTO (tempo para voltar) | cerca de 30 min (restore de volume, `railway-runbook.md` 8.5) | até 1 h: o PITR restaura num serviço irmão `<origem>-restored-AAAAMMDD-HHMM` e a troca é manual [R3] | segundos no failover [R5]; até 1 h na restauração | do fornecedor |
| Falha do nó do banco | fora do ar até a Railway reiniciar | idem | failover automático; conexões em andamento caem [R5] | do fornecedor |
| Custo de uso a mais sobre A | — | bucket a US$ 0,015/GB-mês e egress do envio a US$ 0,05/GB [R3, R4]: cerca de US$ 0,30 por mês (seção 8) | cerca de 8 serviços a mais [R5]; preço, status (beta ou GA) e SLA não publicados ("does not publish an uptime SLA today") | assinatura nova + egress entre provedores |
| Terraform | já existe | mudança na imagem e na validação de `postgres_imagem`, e as variáveis do PITR (5.2) | os serviços do cluster nascem pelo painel, fora do estado: o provider não os conhece | fornecedor novo no Terraform |
| Fornecedor novo (ADR-0007 §6) | não | não | não | **sim**, exige ADR e aval da contratante |

**Recomendação (H2): B.** Pelo custo de centavos, a perda máxima cai de um dia para minutos, num sistema que grava XP, respostas e cadastro de menores. C triplica a operação do banco, sai do Terraform e não tem preço nem SLA publicados, para um volume de algumas centenas de alunos. D traz fornecedor novo e latência entre provedores.

### 5.2 O que B exige antes do primeiro `apply` de produção (Issue de Terraform)

1. **Imagem.** `postgres_imagem` aceita hoje só `postgres:17.<minor>@sha256:<digest>` (`infra/railway/variables.tf`). Passa a aceitar a imagem da Railway, com a versão maior 17. A documentação do PITR recomenda tag de versão maior (`postgres-ssl:16`, não `postgres-ssl:16.10`) [R3]; a Issue **fixa também o digest**, como a #319 fez, e só deixa de fixar se registrar o impedimento. Mesmo `PGDATA`, mesmo volume, mesmas variáveis `POSTGRES_*` e `PG*` (a imagem é feita sobre a oficial [R6]).
   O teste que proíbe `railway_tcp_proxy` e domínio no banco continua valendo, e o serviço restaurado pelo PITR (5.3) também nasce sem domínio público nem TCP proxy.
2. **Variáveis do PITR.** Ligar o PITR no painel cria o bucket `Postgres-PITR` e grava variáveis `WAL_ARCHIVE_*` no serviço `Postgres` [R3]. O módulo gerencia todas as variáveis do banco numa `railway_variable_collection` (ADR-0002 §4.1): o `apply` seguinte **apagaria** as do PITR e reimplantaria o banco (limitação L4 do ADR-0002 §4.3: mudar a coleção reimplanta o serviço). A Issue precisa resolver isso antes de o PITR ser ligado (por exemplo, declarar as variáveis do PITR por referência ao bucket, ou passar o banco para `railway_variable` uma a uma), com teste em `infra/railway/tests/`. Se a credencial do bucket do PITR passar pelo Terraform, ela fica no estado: a Issue exige `sensitive = true`, `plan` sem o valor, o `.tfplan` apagado depois do `apply` e a credencial incluída na rotação e no plano de vazamento (`railway-runbook.md` 8.7 e 8.10).
   **Revisão de 13/12/2026 (#527):** o digest saiu. Ao clicar em **Enable PITR** na produção, a Railway recusou a imagem fixada por digest ("needs the image on its major version tag so it keeps receiving Railway's updates"). Esse é o impedimento que este item pedia registrar: `postgres_imagem` passa a ser só `postgres-ssl:17`, e a versão menor atualiza a cada reimplantação do banco.
3. **Homologação primeiro.** A mesma mudança vale para a homologação, onde o PITR é ligado e a restauração é ensaiada antes da produção (seção 10, passo 3). Trocar a imagem da homologação reimplanta o banco: backup de volume antes (`railway-runbook.md` 8.3).

### 5.3 Níveis de proteção do banco em produção (B)

| Nível | O que cobre | Onde está o passo a passo |
|---|---|---|
| PITR | erro humano ou migração ruim: volta a um instante dos últimos cerca de 28 dias | Issue de runbook da seção 12 (a documentação da Railway [R3] é a base) |
| Backup de volume, diário + semanal + mensal | volta rápida ao dia; guarda até 89 dias | `railway-runbook.md` 8.3 e 8.5 (A) |
| `pg_dump` cifrado fora da Railway, semanal e antes de toda migração de contração | perda do projeto ou da conta (backup de volume e PITR ficam no mesmo projeto [R2]) | `railway-runbook.md` 8.4 e 8.5 (B) |

**Requisitos do `pg_dump` externo** (detalhados na Issue 2 da seção 12): destino fora da Railway; cifrado com `age`, com a chave guardada no gerenciador de senhas e nunca junto do arquivo; retenção de 90 dias; um ensaio de restauração a partir do dump antes do primeiro dado real (`railway-runbook.md` 8.5, caminho B).

**Retenção das cópias (LGPD).** A exclusão de um aluno (ADR-0007 §6, #373) vale na hora no banco, mas só sai das cópias quando elas expiram:

| Cópia | Prazo máximo |
|---|---|
| PITR | cerca de 28 dias (4 backups completos semanais) [R3] |
| Backup de volume | 89 dias (o mensal) [R2] |
| `pg_dump` externo | 90 dias (proposta acima) |

Esse prazo de até 90 dias precisa constar no aviso à contratante sobre retenção (#37). Restaurar uma cópia antiga traz de volta alunos já excluídos: o runbook de restauração (Issue 2) manda refazer as exclusões feitas depois da data da cópia.

**H3:** com B, o RPO é de minutos e o RTO de até 1 hora, sem alta disponibilidade: se o nó do banco cair, o sistema fica fora do ar até a Railway reiniciá-lo. Para o uso previsto (aulas e eventos em horário marcado, sem transação financeira), é aceitável.

### 5.4 Gatilhos para rever a alta disponibilidade

- uma queda do banco que dure mais de 1 hora em horário de uso;
- a Railway publicar preço e SLA do Postgres HA, e o provider Terraform passar a enxergar os serviços do cluster;
- a contratante exigir disponibilidade contratual.

Qualquer um deles abre ADR novo.

### 5.5 Tamanho do volume (H10)

O provider não define o tamanho do volume (ADR-0002 §4.3, L6): vale o padrão do plano, 50 GB no Pro [R7]. Pelo painel ele pode crescer até 1 TB sem queda, mas não pode diminuir [R7]. A cobrança é pelo espaço usado, não pelo tamanho (`custos.md`; [R1]).

**Recomendação: ficar nos 50 GB do Pro.** A premissa de uso é de 2 GB no primeiro ano (8.1), e é esse número que entra no custo. Um volume menor não baixaria a fatura e reduziria o backup manual, limitado a 50% do volume [R2]. Revisão quando o uso passar de 80% (40 GB), conferido no painel do serviço junto com a medição de uso do passo 15 da seção 10. A Railway não documenta alerta de disco, então a conferência é mensal, no runbook.

### 5.6 Chaves do Data Protection em repouso (H11)

As chaves que assinam o cookie do painel, o antiforgery e os links de troca de senha ficam na tabela `DataProtectionKeys` (ADR-0002 §9, D4). Com local de persistência explícito, o ASP.NET Core **deixa de cifrá-las** e recomenda cifrá-las em produção [R14]. Hoje o código só chama `PersistKeysToDbContext` e `SetApplicationName` (`DomainPersistenceExtensions.cs`).

| | A. Não cifrar | **B. Certificado X.509** (recomendada) |
|---|---|---|
| Como | nada muda | `ProtectKeysWithCertificate` com o certificado vindo de variável sensível da Railway [R14] |
| Quem lê uma cópia do banco (backup, PITR, `pg_dump`) | consegue forjar cookie de sessão de qualquer usuário, inclusive master, e links de troca de senha | lê os dados, mas não forja sessão nem link sem o certificado |
| Custo | — | Issue de código (sem pacote novo e sem migração: a API está no Data Protection do framework) e uma variável sensível nova no Terraform; rotação do certificado com o anterior mantido só para decifrar, a conferir no Context7 na Issue |

**Recomendação: B, antes do primeiro dado real** (Issue 4 da seção 12). O certificado fica na Railway, ao lado do banco: B não protege contra quem já tem acesso ao projeto, mas tira o poder de forjar sessão das cópias que saem dele, como o `pg_dump` externo.

### 5.7 Upgrade de versão maior do PostgreSQL (H12)

O ADR-0002 §6 cita o upgrade assistido do template como vantagem dele. A documentação lida não descreve esse recurso para a imagem da opção B (seção 13).

**Recomendação: ficar no PostgreSQL 17**, a mesma versão do `compose.yaml` e dos testes, suportado até 08/11/2029 [R15]. O upgrade para o 18 (suportado até 14/11/2030 [R15]) não entra no lançamento: abre-se uma Issue com ADR quando faltar um ano para o fim do suporte do 17, com o caminho por `pg_dump` e restauração num serviço novo, ensaiado na homologação. A versão menor deixou de vir por PR: desde a revisão #527 (§5.2), a imagem segue a tag `17` sem digest e a minor chega a cada reimplantação do banco.

## 6. Réplicas do `helinho-web`

| | 1 réplica (recomendada) | 2 réplicas |
|---|---|---|
| Deploy | sem queda: o deploy novo só recebe tráfego depois do healthcheck `/health/ready` [R11] | igual |
| Falha de uma instância | fora do ar até o restart (`ON_FAILURE`, 5 tentativas, `infra/railway/modules/ambiente/main.tf`) | a outra segue atendendo |
| Ganho real | — | pequeno: o banco é nó único e continua sendo o ponto único de falha (5.3) |
| Custo | base | cerca de US$ 7 a mais por mês (memória e CPU da segunda instância; a Railway não explica a cobrança de réplicas, ver 13) |
| Efeitos no código | nenhum | os limitadores de taxa em memória (login, `Api__Auth__LoginRateLimit`, em `Composition/Areas/Identidade.cs`; troca de senha, em `RedefinicaoDeSenha.cs`; webhook da Brevo) são por instância: o limite efetivo dobra (o bloqueio por tentativas do Identity, no banco, continua valendo); balanceamento aleatório, sem sticky session [R8] |

**Pool de conexões (Issue #483, teste de carga #473, achados 3 e 4).** Cada réplica abre no máximo 40 conexões (`Maximum Pool Size`, padrão da aplicação em `DomainPersistenceExtensions.WithPoolDefaults`; o padrão do Npgsql, 100, ocupava o `max_connections` inteiro do PostgreSQL, também 100). Conta: 2 réplicas × 40 = 80 ≤ 100 (`max_connections` padrão da imagem oficial do PostgreSQL, de que a `postgres-ssl` da Railway deriva; o módulo não o muda; conferir com `SHOW max_connections;` no `psql`) − 20 de reserva para o `psql` e o `pg_dump` do runbook e o painel da Railway, que entram com o mesmo usuário `helinho` (superusuário, criado pela imagem por `POSTGRES_USER`) e por isso não contam com a reserva do servidor (`superuser_reserved_connections`). Com 1 réplica, o deploy sem queda soma a instância velha e a nova: 80, dentro da mesma conta. Com 2 réplicas, um deploy pode somar até 4 instâncias; as novas só abrem conexão sob demanda e a velha devolve as ociosas em 300 s (`Connection Idle Lifetime`), mas a Issue que passar para 2 réplicas confere `pg_stat_activity` no primeiro deploy. Mudar o tamanho: `Maximum Pool Size=<n>` em `ConnectionStrings__Default` prevalece sobre o padrão, e a conta acima tem de continuar fechando. A aplicação também liga `No Reset On Close` (sem o `DISCARD ALL` a cada devolução de conexão, cerca de 9 por requisição no teste): nenhum código deixa estado de sessão na conexão, e `PoolDefaultsTests` barra o que criar.

O que já funciona com mais de uma réplica: a fila usa `FOR UPDATE SKIP LOCKED` (`JobProcessor.cs`), as chaves do Data Protection e as sessões do painel ficam no PostgreSQL (ADR-0002 §9, D4), e a contagem diária de e-mails fica no banco.

**Recomendação (H4): 1 réplica.** O provider aceita `regions.num_replicas` (ADR-0002 §4.2); o módulo não o define e vale o padrão de 1. Passar para 2 é Issue própria de Terraform, se a medição da primeira semana mostrar CPU perto do limite ou se houver queda do web.

## 7. Limites de recurso

Os limites por réplica não são configuráveis pelo provider (ADR-0002 §4.2): são cliques no painel, serviço → **Deploy** → **Replica Limits** (`railway-runbook.md`, Passo 9).

| Serviço | Limite proposto (H5) | Uso estimado (8.1) | Medido no pico de 500 alunos (#473) | Por quê |
|---|---|---|---|---|
| `helinho-web` | **2 vCPU** / 1 GB | 0,10 vCPU / 0,5 GB | 1,6 vCPU na entrada, 0,7 a 0,8 em regime; até 213 MiB | com 1 vCPU o pico satura (p95 3,2 s, login p95 9 s); a memória medida é um quinto do limite; o GC do .NET respeita o limite do contêiner |
| `Postgres` | **2 vCPU** / 1 GB | 0,05 vCPU / 0,25 GB | 0,4 a 0,5 vCPU; até 303 MiB (381 MiB com 1 vCPU) | com 1 vCPU o banco também fica no teto no pico; o banco tem poucos GB |

O pool de conexões por réplica (40, §6) não depende do limite de CPU: com menos CPU, cada requisição segura a conexão por mais tempo e a rajada de login esgota o pool antes (teste de carga #473, achado 1, corrigido em Issue própria).

**Resultado do teste de carga (11/12/2026, Issue #473, [`teste-de-carga.md`](../operations/teste-de-carga.md)).** Rodado só localmente, com a imagem de produção e os limites aplicados por contêiner. Pico de 500 alunos (o teto de "algumas centenas", ADR-0001 §2) entrando no primeiro minuto e jogando 5 minutos: com 1 vCPU / 1 GB, 0 erros mas p95 de 3,2 s e resposta do quiz até 22 s, com web e banco no teto de CPU; com 2 vCPU / 1 GB, 0 erros e p95 de 49 ms (login 491 ms). A memória não passou de 213 MiB no web e 381 MiB no banco (nas duas rodadas), por isso 1 GB fica. Com 1 vCPU, nem 250 alunos cumprem as metas do teste (p95 de 0,8 s contra 500 ms; login 2,4 s contra 1,5 s). Os 500 alunos tocando "Entrar" no mesmo segundo derrubam metade dos logins com HTTP 500 (pool de conexões esgotado) com 1 ou 2 vCPU: isso é correção de código, não de limite (#482 e #483; achados no relatório). O núcleo da máquina local é mais rápido que o vCPU da Railway; a medição da primeira semana (seção 10, passo 15) confirma.

O limite é teto, não reserva: a Railway cobra o uso, e fora do pico o uso é o da 8.1. Um evento de uma hora com os 500 alunos custa centavos a mais. O limite também fecha o pior caso da fatura: 2 serviços × (2 vCPU × US$ 20 + 1 GB × US$ 10) = US$ 100 de computação por mês, se os dois ficassem no teto o mês inteiro (era US$ 60 com 1 vCPU). Volume: 50 GB do Pro (5.5), cobrado pelo usado. Limite baixo demais derruba o serviço: meça a primeira semana antes de apertar.

## 8. Custo mensal estimado

Preços de 11/12/2026 [R1]: memória US$ 10 por GB-mês, CPU US$ 20 por vCPU-mês, volume e backup de volume US$ 0,15 por GB-mês [R2], bucket US$ 0,015 por GB-mês [R4], egress US$ 0,05 por GB. Os preços são os mesmos de 18/11/2026 (`custos.md`). As premissas de consumo são as de `custos.md` (produção), sem medição: a contratante não informou volume (C13).

### 8.1 Produção, opção B, 1 réplica

| Item | Premissa (média do mês) | Custo (US$) | Fonte do preço |
|---|---|---|---|
| `helinho-web`, memória | 0,5 GB | 5,00 | R1 |
| `helinho-web`, CPU | 0,10 vCPU | 2,00 | R1 |
| `Postgres`, memória | 0,25 GB | 2,50 | R1 |
| `Postgres`, CPU | 0,05 vCPU | 1,00 | R1 |
| Volume do banco | 2 GB usados | 0,30 | R1 |
| Backups de volume (diário, semanal, mensal) | 2 GB de incremento | 0,30 | R2 |
| PITR, bucket | 4 backups completos + WAL, 4 GB | 0,06 | R3, R4 |
| PITR, egress do envio ao bucket | 5 GB | 0,25 | R3, R1 |
| Egress para usuários | 5 GB | 0,25 | R1 |
| Bucket do estado do Terraform (`helinho-estado-producao`) | poucos KB | < 0,01 | ADR-0008 |
| **Total de uso** | | **11,66** | |

Faixa: de cerca de US$ 7 (uso mínimo, com web em 0,3 GB e banco em 0,15 GB; não é configuração, é só o piso da premissa) a US$ 28 (web em 1 GB e 0,25 vCPU, banco em 0,5 GB e 0,1 vCPU, 5 GB de volume e de backup, 20 GB de WAL enviado, 20 GB de egress). Com 2 réplicas no web, some cerca de US$ 7.

### 8.2 Fatura do workspace (Pro)

| Cenário | Uso estimado | Fatura |
|---|---|---|
| Homologação (`custos.md`, cerca de US$ 4) + produção B | cerca de US$ 16 | **US$ 20** (a assinatura cobre o uso) |
| Pior caso da faixa (homologação US$ 8 + produção US$ 28) | cerca de US$ 36 | US$ 36 |
| Teto físico com os limites da seção 7 na produção | — | cerca de US$ 110 (US$ 100 de computação da produção + homologação + volumes) |

A fatura é `max(assinatura, uso)` (`custos.md`). O que mais rodar no mesmo workspace entra na mesma conta.

### 8.3 Teto de gasto (H6, Issue #38)

O teto é decisão do Henrique com a contratante (C04, #38). Proposta:

- **Teto mensal da Railway: US$ 40**, um pouco acima do pior caso da faixa (8.2). É um valor de referência combinado com a contratante, não um corte automático: quem o faz valer é o Henrique, que recebe o alerta e decide (reduzir limites, desligar a IA ou levar à contratante um teto novo).
- **Alerta por e-mail em US$ 30** (hoje US$ 10, `ambientes.md`): com a produção ligada, o alerta de US$ 10 dispararia todo mês.
- **Sem limite rígido.** Ele tira do ar todos os serviços do workspace, produção incluída [R9]. Quem segura o gasto são os limites por réplica da seção 7. Se o Henrique preferir o limite rígido, o mínimo é US$ 10 [R9] e o valor precisa ficar acima do teto físico (8.2), ou derruba a produção num pico legítimo.

## 9. Variáveis de produção

Conferidas contra `infra/railway/variables.tf`, `main.tf` e `modules/ambiente/main.tf` na `main` de 11/12/2026, incluindo as do push, que entraram com o #462 (mesclado em 11/12/2026). Onde pegar cada valor e como exportar: `railway-runbook.md` (Variável → onde pegar → onde colocar), `brevo-runbook.md` e `push-runbook.md`, que este ADR não repete.

### 9.1 Definidas pelo módulo (nada a preencher)

`ASPNETCORE_ENVIRONMENT=Production` (o nome do ambiente decide), `PORT`, `Proxy__TrustForwardedHeaders`, `ConnectionStrings__Default` (referência ao `Postgres`, sensível) e `App__PublicBaseUrl` (derivada de `dominio_proprio`). **Sem seed:** a validação de `ambientes` recusa `seed_enabled` fora de `homologacao`, e `Seed__Enabled`, `HELINHO_SEED_PASSWORD` e `HELINHO_SEED_STUDENT_PASSWORD` não são enviadas. `auto_deploy` fica desligado em `producao` qualquer que seja a variável (`main.tf`).

### 9.2 Preenchidas pelo Henrique

| Grupo | Variável do Terraform | Variável no serviço | Produção |
|---|---|---|---|
| Ambiente | `ambientes = { producao = { … } }` | — | só `producao` no estado de produção (ADR-0008) |
| Domínio | `ambientes.producao.dominio_proprio` | `App__PublicBaseUrl` | domínio institucional de produção (C15); `railway-dominio.md` |
| E-mail | `variaveis_web.Email__Provider` | `Email__Provider` | `Brevo`. O Terraform não barra `Fake` em produção, e com `Fake` convite e troca de senha não chegam a ninguém (`infra/railway/README.md`, Produção) |
| E-mail | `variaveis_web.Brevo__SenderEmail`, `Brevo__SenderName` | idem | remetente "não responda" no domínio autenticado (ADR-0007 M4, M5) |
| E-mail | `variaveis_web.Email__DailyLimit` | idem | `300` até o Starter (M14); com o Starter, rever ([`brevo-runbook.md`](../operations/brevo-runbook.md) 1.2) |
| E-mail | `TF_VAR_brevo_api_key` | `Brevo__ApiKey` (sensível) | chave da conta Brevo no plano Starter (H7) |
| E-mail | `TF_VAR_brevo_webhook_secret` | `Brevo__WebhookSecret` (sensível) | gerado de novo para produção, nunca o da homologação |
| IA | `ambientes.producao.ai_provider` | `Ai__Provider` | `Off` até a chave da contratante existir; depois `Anthropic`. Em produção só liga por este campo (validação da #350) |
| IA | `variaveis_web.Ai__Model` e as cotas `Ai__TimeoutSeconds`, `Ai__DailyQuotaPerAdmin`, `Ai__DailyGlobalLimit` | idem | modelo exato (IA-4); cotas nos padrões |
| IA | `TF_VAR_ai_api_key` | `Ai__ApiKey` (sensível) | **chave da conta da contratante** (IA-4), com limite de US$ 10 por mês. Nunca a chave pessoal usada na homologação (exceção temporária de 02/12/2026, `ambientes.md`) |
| Push | `ambientes.producao.push_provider` | `Push__Provider` | `Off` (padrão em produção) até o contrato com a FUNDHAS (H8, ADR-0010 §11); depois `Fcm` |
| Push | `variaveis_web.Push__Fcm__ProjectId`, `TF_VAR_fcm_service_account_json` | `Push__Fcm__ProjectId`, `Push__Fcm__ServiceAccountJson` (sensível) | só com `Fcm`; o JSON só é enviado ao ambiente com `Fcm` |
| API | `variaveis_web.Api__Auth__*` | idem | padrões do README |
| Acesso | `RAILWAY_TOKEN`, `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY` | — (só no shell do Terraform) | chave do bucket de **produção**, nunca a da homologação (ADR-0008) |
| Primeiro master | `HELINHO_MASTER_EMAIL`, `HELINHO_MASTER_PASSWORD` | nenhuma: só no shell do `railway ssh`, nunca no Terraform nem no painel | `producao-deploy.md`, Criar o primeiro master |

**Cuidado com o `terraform.tfvars` único.** `variaveis_web` não é por ambiente: o que estiver no arquivo da homologação (por exemplo `Email__DailyLimit` ou o remetente) vai para a produção se o mesmo arquivo for reaproveitado. Recomendação: um arquivo `producao.tfvars` fora do repositório (o ignore já bloqueia `*.tfvars`, ADR-0002 §10.1), sem nenhum segredo literal (segredo só por `TF_VAR_*`), passado com `-var-file` e revisado linha a linha antes do primeiro `plan`. Decisão de runbook, sem mudança de código.

## 10. Ordem do primeiro deploy

Cada passo aponta o runbook; nenhum conteúdo é repetido aqui.

| # | Passo | Onde |
|---|---|---|
| 1 | Aceite deste ADR e das decisões H1 a H12 | este PR |
| 2 | Pré-requisitos da lista "Antes do primeiro deploy de produção", incluindo o contrato com a FUNDHAS (#37) e o rollback ensaiado | `producao-deploy.md` |
| 3 | Issues 1 e 4 da seção 12 mescladas (Terraform da 5.2 e cifra das chaves da 5.6); aplicada na homologação; PITR ligado e **restauração ensaiada** na homologação | seção 12; `railway-runbook.md` 8.3 |
| 4 | Plano Pro confirmado (H1); compras de H7 feitas | `custos.md`; `brevo-runbook.md` Passo 1 |
| 5 | Projeto `helinho-estado-producao`, bucket e `estado/producao.s3.tfbackend` | `railway-runbook.md` 8.9, Produção (quando for ligada) |
| 6 | `producao.tfvars` e exports (seção 9); `init`, `plan`, `apply`; backup cifrado do estado | `railway-runbook.md` Passos 4 e 5 (5.1 a 5.7) |
| 7 | Cliques de painel no projeto `helinho-producao`: agenda de backup (diário, semanal e mensal), **Enable PITR**, Replica Limits (seção 7), alerta de gasto (8.3) | `railway-runbook.md` 8.3 e Passo 9; [R3] |
| 8 | Domínio próprio e DNS | `railway-dominio.md` |
| 9 | Primeiro deploy (Deploy Latest Commit) e conferências | `producao-deploy.md`, Publicar; `railway-runbook.md` 6.3 a 6.7 |
| 10 | Primeiro master | `producao-deploy.md`, Criar o primeiro master |
| 11 | Teste de fumaça do e-mail real | `brevo-runbook.md` Passo 7 |
| 12 | Primeiro `pg_dump` cifrado para fora da Railway | `railway-runbook.md` 8.4 |
| 13 | Registro do ambiente | `ambientes.md` (`railway-runbook.md` 7.2) |
| 14 | Push real, só depois do contrato (H8) | `push-runbook.md` |
| 15 | Depois de 7 dias: uso real medido, `custos.md` e limites da seção 7 corrigidos | `custos.md` |

## 11. IaC nativo da Railway (reavaliação pedida pelo ADR-0002 D5)

**Mantém o Terraform.** O IaC nativo entregaria o Postgres do template e não guarda segredo em estado (ADR-0002 D5), mas a produção precisa do mesmo módulo, das mesmas validações (seed recusado, IA e push só pelo campo do ambiente, `auto_deploy` travado) e da validação no CI sem segredo que já existem para a homologação. Com B, a imagem da Railway entra pelo próprio Terraform (5.2). O IaC nativo continua como saída se o provider quebrar ou se a Issue da seção 5.2 mostrar que as variáveis do PITR não cabem no provider.

## 12. Issues depois do aceite

1. `chore(infra)`: imagem Postgres da Railway em `postgres_imagem` e variáveis do PITR preservadas pelo Terraform (5.2), com testes em `infra/railway/tests/`. `size:s`, `area:deploy`.
2. `docs(ops)`: runbook de PITR (ligar, ensaiar e restaurar no serviço irmão, trocar a referência do web, refazer exclusões posteriores à cópia) e a rotina de `pg_dump` semanal com os requisitos da 5.3 (destino, chave, 90 dias, ensaio); atualiza `producao-deploy.md`. Depende da 1.
3. `test`: teste de carga antes de publicar, prometido no ADR-0001 §2 ("será verificado por teste de carga antes de publicar"), com o pico de todos os alunos simultâneos; o resultado corrige a seção 7. Feito na #473: seção 7 corrigida; relatório em `docs/operations/teste-de-carga.md`.
4. `feat(seguranca)`: chaves do Data Protection cifradas em repouso com certificado X.509 (5.6), com a variável sensível no Terraform e a rotação no runbook. Antes do primeiro dado real.
5. Upgrade do PostgreSQL 17 para o 18 (5.7): não é criada agora. Abre-se até 11/2028, com ADR.

## 13. O que não foi possível confirmar em fonte

1. **Se backup de volume e PITR exigem o plano Pro.** Só o blog de 15/10/2026 [R12] diz; a documentação [R2, R3] e a página de preços [R1] não dizem.
2. **Se o PITR funciona com a imagem oficial `postgres:17`.** A documentação não diz [R3]; o aviso da aba Backups na homologação pediu a troca pela `postgres-ssl` (`ambientes.md`, 02/12/2026), e por isso B troca a imagem. O Postgres HA aceita só "official Railway Postgres images" [R5].
3. **Quais variáveis exatas o PITR grava** além do prefixo `WAL_ARCHIVE_*` [R3]. A Issue 1 da seção 12 confere no ensaio da homologação.
4. **Preço, plano exigido e status (beta ou GA) do Postgres HA** [R5].
5. **Como réplicas são cobradas** e **o teto por réplica no Pro**: uma página diz 24 vCPU / 24 GB por réplica [R8], outra 1.000 vCPU / 1 TB por serviço [R1].
6. **O volume de WAL enviado ao bucket por mês.** Depende de quanto o sistema grava; a premissa de 5 GB é estimativa.
7. **Se a Railway oferece upgrade assistido de versão maior** para a imagem da opção B, e **se há alerta de uso de disco** do volume. Nenhuma das páginas lidas descreve.
8. **Consumo real de CPU e memória** (ADR-0002 §16, item 9). O teste de carga local (#473) mediu o pico em hardware mais rápido que o vCPU da Railway; o consumo real se mede na primeira semana (seção 10, passo 15).

## 14. Consequências

**Positivas**
- A produção perde no máximo minutos de dados, com três níveis de backup, por cerca de US$ 0,30 a mais por mês sobre a opção A.
- O desenho continua um `apply` do mesmo módulo, com as travas que a homologação já testa.
- No plano Pro, homologação e produção cabem juntas na assinatura de US$ 20 no cenário estimado.

**Negativas e riscos**
- O banco é nó único: uma falha dele tira o sistema do ar até o restart (H3).
- A troca da imagem tira a fixação por digest da imagem oficial (#319), a depender da Issue 1, e passa a depender da imagem mantida pela Railway.
- **A #527 abandona também o digest da `postgres-ssl`** (a Railway recusa o PITR com digest). A imagem do banco passa a mudar sem PR: a cada reimplantação do `Postgres` sobe a versão mais recente da tag `17`, e o `plan` não detecta isso. Risco de cadeia de suprimentos aceito pelo Henrique em 13/12/2026 em troca do PITR; mitigação: backup de volume antes de reimplantação planejada do banco, versão anotada depois (`SELECT version();`) e restauração pelo PITR ou pelo backup se a imagem nova falhar.
- Se as variáveis do PITR passarem pelo Terraform, a credencial do bucket do PITR vai para o estado, como as chaves da Brevo e da IA (5.2).
- Exclusões de alunos só somem das cópias depois de até 90 dias (5.3).
- PITR e backups de volume ficam no mesmo projeto da Railway: só o `pg_dump` externo protege contra perder o projeto ou a conta.
- O recurso de backups ainda é descrito como "newer feature still under development" [R2].
- Os custos são premissas até a primeira semana medida.
- Dados de menores nos Estados Unidos, com base nas cláusulas contratuais dos fornecedores (ADR-0007 §6).
