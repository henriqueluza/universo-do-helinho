# Runbook — publicar em produção e voltar atrás

**Para quem:** Henrique, sozinho, no painel da Railway. **Escrito em:** 01/12/2026 (Issue #41).
**Base:** ADR-0002 (Railway; §7.3 migração, §7.5 deploy contínuo, §13 exceções) e `railway-runbook.md` (8.1 e 8.2).

> **Nada deste runbook foi executado.** O ambiente `producao` ainda não existe: ele nasce desligado e só é criado quando entrar em `ambientes` no `terraform.tfvars` (`infra/railway/variables.tf`).

## Decisão: produção só por disparo manual, sem workflow de deploy

Decisão de 01/12/2026, delegada pelo Henrique (ADR-0007), sobre a Issue #41:

- **Quem publica em produção é uma pessoa, no painel da Railway**, com **Deploy Latest Commit** ou **Redeploy**. O serviço de produção fica com `auto_deploy = false`, e o watch pattern que nunca casa impede publicação por merge (ADR-0002 §7.5).
- **Não existe `deploy-production.yml`.** Um workflow que publicasse precisaria de um token da Railway guardado no GitHub, e o ADR-0002 mantém o CI sem token (§10 e §13: "o CI não autentica na Railway"). O disparo manual humano que a #41 pede é o clique no painel.
- A homologação recebe cada merge primeiro (auto-deploy com Wait for CI). **Depois da #225**, o Wait for CI espera build e testes (`validate`) antes de publicar a homologação. Só então "passou pela homologação" significa "passou por build, testes e deploy"; até lá, garante só o deploy.

## Antes do primeiro deploy de produção

Pré-requisitos, todos em Issues próprias:

- [ ] **ADR de produção**: plano do banco (alta disponibilidade e PITR), região e custos. O ADR-0002 §6 deixa essa escolha para ele. [ADR-0011](../architecture/ADR-0011-producao.md) (#464), proposto: aguarda aceite do Henrique.
- [ ] Imagem `postgres-ssl:17` da Railway aplicada na homologação (#471; feito em 13/12/2026) e **PITR ligado e ensaiado na homologação**: restaurar, trocar a referência do web, refazer uma exclusão e consolidar ([`banco-runbook.md`](banco-runbook.md#12-ensaio-na-homologação), 1.2), com a data anotada aqui.
- [ ] Disco das cópias externas preparado e primeira cópia de produção **restaurada no ensaio** ([`banco-runbook.md`](banco-runbook.md#26-ensaio-de-restauração), 2.2 a 2.6), antes do primeiro dado real, com a data anotada aqui.
- [ ] `auto_deploy` por ambiente, com produção desligada (#326).
- [ ] Estado remoto do Terraform, com lock e criptografia (#317).
- [ ] Primeiro master criado sem o seed (#222). Comando `create-master` pronto em código; a execução fica para o primeiro deploy (seção "Criar o primeiro master").
- [ ] `validate` no commit que chega à `main` (#225).
- [ ] Contrato de tratamento de dados com a FUNDHAS antes do primeiro dado real (ADR-0007 §6).
- [ ] Certificado do Data Protection de `producao` gerado e cadastrado antes do primeiro deploy (ADR-0011 §5.6; `railway-runbook.md` [8.11](railway-runbook.md#811-certificado-do-data-protection-chaves-cifradas-em-repouso)). Sem ele, o `plan` de produção recusa e a aplicação não sobe.
- [ ] **Rollback ensaiado na homologação** (seção "Ensaio", abaixo), com a data anotada aqui.
- [ ] Teste de carga local feito (#473, 11/12/2026; [`teste-de-carga.md`](teste-de-carga.md)): Replica Limits de 2 vCPU / 1 GB no web e no `Postgres` (ADR-0011 §7). Falta: rajada de login sem HTTP 500 (#482), pool do Npgsql (#483) e a decisão do Henrique sobre o limite de login por IP com escola atrás de NAT (achado 2).

## Publicar

1. Confira que o commit a publicar está **ativo e saudável na homologação**: painel → `helinho-homologacao` → `helinho-web` → **Deployments**; `curl` em `/health/ready` da homologação responde 200.
2. Confira as migrações novas desde o último deploy de produção (lista abaixo, "Migração compatível"). Se houver contração, faça antes a cópia externa do banco ([`banco-runbook.md`](banco-runbook.md#25-antes-de-migração-de-contração), 2.5).
3. Anote o SHA do commit ativo na homologação (aparece no deploy, em **Deployments**) e confira que ele é o último commit da `main` no GitHub. **Deploy Latest Commit** publica o último da `main`; se a `main` andou depois, espere a homologação publicar o commit novo e volte ao passo 1.
4. Painel → projeto de produção → `helinho-web` → `Cmd+K` → **Deploy Latest Commit**. Confira que o SHA do deploy de produção é o anotado. **Redeploy** só repete deploys do próprio projeto de produção: cada ambiente é um projeto da Railway (ADR-0002 §5.2), com variáveis próprias. Produção não tem `HELINHO_SEED_PASSWORD` nem seed.
5. Acompanhe: build → pre-deploy `migrate` → healthcheck `/health/ready` → ativo (mesma sequência do `railway-runbook.md` 8.1).

**✔ Confira:** `/health/ready` de produção responde 200, o login no painel funciona e o `POST /api/login` do jogo responde (passos 6.4 a 6.6 do `railway-runbook.md`, com a URL de produção).

## Criar o primeiro master

Para o primeiro deploy de produção, **depois do `migrate`** e antes de entregar o painel a alguém (Issue #222). Em produção o seed é proibido; o comando `create-master` cria só o que falta: os papéis Master, Admin e Student e, se não existir nenhum master, o master (login = o e-mail, já confirmado).

> **Não executado.** Confira a sintaxe do Railway CLI na hora (`railway ssh`, vínculo com o projeto e o serviço).

1. Gere a senha no gerenciador de senhas (política padrão do Identity: 6+ caracteres, minúscula, maiúscula, dígito e símbolo).
2. Entre no container: `railway ssh`, no projeto de produção, serviço `helinho-web`.
3. Leia e-mail e senha sem eco e sem histórico. O `/bin/sh` da imagem não tem `read -s`:
   ```sh
   stty -echo; read HELINHO_MASTER_PASSWORD; stty echo
   read HELINHO_MASTER_EMAIL
   export HELINHO_MASTER_EMAIL HELINHO_MASTER_PASSWORD
   ```
4. Rode, em `/app`: `dotnet Helinho.Web.dll create-master`.
5. Limpe: `unset HELINHO_MASTER_EMAIL HELINHO_MASTER_PASSWORD` e saia.

**✔ Confira:** a saída traz "Primeiro master criado" e o login no painel funciona com o e-mail informado.

- **Não** coloque as variáveis no Terraform nem no painel da Railway: ficariam guardadas. A senha nunca vai para saída nem log.
- Rodar de novo devolve 0 e não troca a senha. Variável ausente, e-mail inválido ou senha fora da política devolve código 1 e não grava nada.
- Depois, se quiser, troque a senha pelo "esqueci a senha" do painel.
- **Avaliação do convite (ADR-0003):** mantida a senha por variável. O convite sem senha depende do Brevo e do trabalhador da fila já configurados em produção e de um link com URL pública. Pode virar Issue própria depois.

## Voltar atrás (rollback)

O mesmo do `railway-runbook.md` [8.2](railway-runbook.md#82-rollback-para-o-deploy-anterior), no projeto de produção. O aviso de lá sobre o auto-deploy publicar sem testar não se aplica: em produção `auto_deploy = false`.

1. `helinho-web` → **Deployments** → deploy anterior que estava bom → três pontos → **Rollback** → confirme.
2. **✔ Confira:** o deploy escolhido volta a ser o ativo e `/health/ready` responde 200.

O rollback restaura imagem e variáveis, **não desfaz migração** e só existe enquanto a imagem está guardada (72 horas no Hobby, 120 no Pro). Se a versão antiga não sobe por causa do esquema novo, o caminho é para a frente: corrija por PR, deixe passar pela homologação e publique.

Se o problema é o **dado** (migração que estragou dados, exclusão ou edição em massa por engano), o rollback não basta: restaure o banco para um instante anterior com o PITR e troque a referência do web ([`banco-runbook.md`](banco-runbook.md#parte-1--pitr), Parte 1). Depois de qualquer restauração, refaça as exclusões de alunos feitas depois da data da cópia ([Parte 3](banco-runbook.md#parte-3--refazer-as-exclusões-lgpd)).

### Ensaio na homologação

Antes do primeiro deploy de produção, ensaie uma vez:

1. Faça merge de um PR inofensivo (por exemplo, só documentação) e espere o deploy novo ficar ativo na homologação.
2. Faça o **Rollback** para o deploy anterior, como acima.
3. Confira `/health/ready` 200 e o login no painel.
4. Publique de novo o deploy mais recente da homologação (**Redeploy** dele, no projeto da homologação).
5. Anote a data e o resultado na lista "Antes do primeiro deploy de produção".

## Migração compatível (expand/contract)

O pre-deploy `migrate` roda **antes** do healthcheck, e o rollback não desfaz o banco. Toda migração precisa funcionar com a versão anterior do código no ar:

- **Expandir primeiro:** coluna nova anulável ou com padrão, tabela nova, índice novo. A versão anterior ignora o que não conhece.
- **Contrair depois, em deploy separado:** apagar coluna, renomear, tornar obrigatória. Só depois que nenhuma versão no ar (nem a do rollback) usa o que vai sumir.
- **Renomear** é expandir (coluna nova + cópia), trocar o código, e contrair num deploy seguinte.
- **Índice único em tabela com dado** (por exemplo, e-mail único das contas, Issue #274): rode antes a consulta de duplicatas de `email-unico.md`; a migração falha se houver duplicata e não apaga nada.

Contrações já feitas (cada uma só sobe depois de a expansão estar ativa na homologação):

- `DropStudentCpfRg` (#439) apaga `Students.Cpf` e `Students.Rg`. Publique só depois de `StudentCpfRgNullable` (#437) estar ativa na homologação.

Na dúvida, revise o `Up` da migração no PR procurando `DropColumn`, `RenameColumn`, `AlterColumn` para `nullable: false` e `DropTable`. Qualquer um deles pede o deploy em duas etapas.

## Cópias do banco

Três níveis (ADR-0011 §5.3), todos no projeto de produção menos o último:

| Cópia | Alcance | Onde |
|---|---|---|
| PITR | um instante dos últimos cerca de 28 dias | [`banco-runbook.md`](banco-runbook.md#parte-1--pitr), Parte 1 |
| Backup de volume (diário, semanal e mensal) | até 89 dias | `railway-runbook.md` [8.3](railway-runbook.md#83-backup-de-volume-da-railway) e [8.5 A](railway-runbook.md#a-restaurar-um-backup-de-volume-mesmo-projeto-e-ambiente) |
| `pg_dump` cifrado fora da Railway, semanal | 90 dias; sobrevive à perda do projeto ou da conta | [`banco-runbook.md`](banco-runbook.md#parte-2--cópia-externa-semanal-pg_dump), Parte 2 |

A rotina semanal ([2.4](banco-runbook.md#24-rotina-semanal)) também registra as exclusões de alunos da semana e confere a saúde do PITR e dos backups de volume.
