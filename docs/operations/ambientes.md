# Ambientes

Registro do que está publicado e de como acessar. Quem mantém é o Henrique, depois de cada `terraform apply`, rotação ou destruição.

**Regras deste arquivo:** nenhuma senha, token, chave, id de workspace ou dado pessoal. Só URL, nomes, datas e onde cada segredo está guardado. Os campos `<a preencher>` são preenchidos no [Passo 7 do runbook](railway-runbook.md#passo-7--url-para-o-desenvolvedor-unity-e-registro-do-ambiente).

**Existem dois ambientes:** a homologação, no ar desde 02/12/2026, e a **produção, no ar desde 13/12/2026**, ligada por decisão do Henrique antes de cumprida toda a ordem do ADR-0011 §10 (o que ficou para depois está em [Pendências da produção](#pendências-da-produção)).

| | Homologação | Produção |
|---|---|---|
| Situação | No ar desde 02/12/2026 | No ar desde 13/12/2026 |
| Para quê | Validar o que foi mergeado; integração com o jogo Unity; demonstração | Usuários reais |
| Dados | Só sintéticos (seed) | Reais; sem seed |

## Homologação

### Acesso

| Item | Valor |
|---|---|
| Painel | `https://helinho-homologacao.up.railway.app` (saída `url_publica` do Terraform). Também responde no domínio próprio (`dominio_proprio` no `terraform.tfvars`, fora do git), com certificado da Let's Encrypt desde 03/12/2026 |
| Tela de login do painel | `<URL do painel>/entrar` |
| API do jogo (URL base, já com `/api`) | `https://helinho-homologacao.up.railway.app/api` (saída `url_api`), ou o domínio próprio seguido de `/api` |
| Saúde | `<URL do painel>/health` (processo vivo) e `<URL do painel>/health/ready` (banco) |
| Contrato da API | [`docs/context/rotas-api.md`](../context/rotas-api.md) |

### O que está publicado

| Item | Valor |
|---|---|
| Provedor | Railway, workspace da contratante |
| Projeto e ambiente na Railway | `helinho-homologacao`, ambiente `homologacao` |
| Serviços | `helinho-web` (repositório, branch `main`, `Dockerfile` da raiz) e `Postgres` (com volume `postgres-dados`). Desde 13/12/2026 a imagem é `ghcr.io/railwayapp-templates/postgres-ssl:17` fixada por digest (#471, ADR-0011 §5.2; a #527 troca para a tag sem digest, pendente de `apply`), aplicada com backup manual do volume antes ([runbook, 8.3](railway-runbook.md#83-backup-de-volume-da-railway)); o PITR ainda está desligado |
| Região | `us-east4-eqdc4a` (US East). Os dados ficam nos Estados Unidos |
| Modo da aplicação | `ASPNETCORE_ENVIRONMENT=Staging` |
| Banco | Só na rede privada do projeto: sem domínio público e sem TCP proxy |
| Seed | Ligado (`Seed__Enabled=true`); roda no pre-deploy `migrate` |
| E-mail e IA | `Email__Provider=Brevo` desde 03/12/2026, com a medição do link feita (ADR-0003 §8.4) e o remetente "não responda" no domínio próprio, autenticado na Brevo (DKIM e DMARC). `Ai__Provider=Anthropic` desde 02/12/2026, modelo em `Ai__Model`. **Exceção temporária ao IA-4 do ADR-0007, decidida pelo Henrique em 02/12/2026:** a chave da IA é de uma conta pessoal dele, num workspace só do projeto com limite de US$ 10 por mês; troca para a conta da contratante antes da produção. O teste de fumaça do envio real (Passo 7 do `brevo-runbook.md`) está pendente |
| Push (ADR-0010) | `Push__Provider=Fcm` desde 13/12/2026: o servidor envia de verdade pelo projeto Firebase `universo-do-helinho-b9584` da Rock, com a conta de serviço `helinho-push-homologacao` (só o papel *Firebase Cloud Messaging API Admin*; rotação da chave em 13/03/2027). Nenhum aparelho recebe ainda: falta o SDK do Firebase no build do jogo (P24, com o desenvolvedor Unity) e, no iPhone, a chave do APNs. Teste de fumaça pendente ([`push-runbook.md`](push-runbook.md), 6). O JSON da conta de serviço fica no gerenciador de senhas do Henrique, na variável sensível `Push__Fcm__ServiceAccountJson` da Railway e no estado do Terraform; nunca no repositório |
| Sessões do painel | Persistem entre deploys: D4 aceita pelo Henrique em 22/11/2026 (tabela no PostgreSQL com o pacote oficial, PR #120, já na `main`) |
| Publicação | **Automática** a cada merge na `main` (`auto_deploy = true` no `terraform.tfvars`, decisão D3 do Henrique em 22/11/2026). **Wait for CI espera build e testes** (o `validate` roda também no commit que chega à `main`, Issue #225, 01/12/2026; a conferência no primeiro merge fica no [runbook, 5.8](railway-runbook.md#58-ligar-wait-for-ci)). Como voltar atrás: commit quebrado publicado → [runbook, 8.2](railway-runbook.md#82-rollback-para-o-deploy-anterior); parar a publicação automática → [Deixar a homologação parada](railway-runbook.md#deixar-a-homologação-parada-para-o-teste-do-jogo) |
| Infraestrutura como código | `infra/railway/` (Terraform); `plan` e `apply` só pelo Henrique |
| Estado do Terraform | Storage Bucket da Railway no projeto `helinho-estado-homologacao`, com lock; backup cifrado depois de cada `apply` (ADR-0008; [runbook, 8.9](railway-runbook.md#89-onde-fica-o-estado-do-terraform)) |
| Decisão de hospedagem | [`ADR-0002`](../architecture/ADR-0002-hospedagem-railway.md) |
| Custos estimados | [`custos.md`](custos.md) |

### Usuários sintéticos

Criados pelo seed (`PeopleSeeder`). Todos fictícios, com e-mail no domínio reservado `helinho.example`.

| Perfil | Login | Onde entra | Observação |
|---|---|---|---|
| Master | `master@helinho.example` | Painel | Vê todas as unidades |
| Administrador Norte | `admin.norte@helinho.example` | Painel | Unidade Norte (fictícia) |
| Administrador Sul | `admin.sul@helinho.example` | Painel | Unidade Sul (fictícia) |
| Aluno | `aluno01` a `aluno10`, matrículas `2026001` a `2026010` | API do jogo (`POST /api/login`, por matrícula, usuário ou e-mail) | Os alunos 03 e 08 estão com a aprovação do responsável pendente e recebem `403` de propósito |

**Senhas:** são duas. A do **master e dos administradores** (painel) e a dos **alunos** (API do jogo). **Nenhuma está neste arquivo nem em outro do repositório.** A credencial passada ao desenvolvedor Unity é a do aluno.

| Onde está a senha | Quem acessa |
|---|---|
| Gerenciador de senhas do Henrique, entradas "Helinho homologação — senha do seed" (painel) e "Helinho homologação — senha do aluno" (jogo) | Henrique |
| Variáveis `HELINHO_SEED_PASSWORD` e `HELINHO_SEED_STUDENT_PASSWORD` do serviço `helinho-web`, no painel da Railway | Quem tem acesso ao projeto na Railway |
| Estado do Terraform (`seed_password` e `seed_student_password`) | Henrique |

A senha do aluno não abre o painel: quem recebe a credencial de aluno não recebe a do master. Para trocar as senhas: [runbook, 8.7](railway-runbook.md#87-rotação-das-senhas).

### Para o desenvolvedor Unity

- **URL base:** a da linha "API do jogo" acima, já com `/api`. Exemplo de rota: `POST <URL base>/login`.
- **Login de teste:** matrícula `2026001` (evite `2026003` e `2026008`).
- **Senha:** recebida do Henrique por item compartilhado do gerenciador de senhas. Não peça nem envie por e-mail, chat aberto, Issue ou PR.
- **O token vale 8 horas** e não tem renovação: ao vencer, o jogo faz login de novo.
- O ambiente pode ser zerado ou recriado sem aviso longo: progresso e XP dos alunos sintéticos não são preservados.

### Conta e limites

| Item | Valor |
|---|---|
| Plano do workspace (Hobby ou Pro) | Plano pago, no workspace do Henrique (não é o da contratante, como o runbook previa). Nome do plano a confirmar no painel |
| Papel do Henrique no workspace | Dono |
| Teto de gasto combinado com a contratante | `<a preencher>` |
| Alerta de gasto por e-mail | US$ 10, desde 02/12/2026 |
| Limite rígido de gasto do workspace | Não configurado |
| Agenda de backup do volume do `Postgres` | Diária, desde 02/12/2026. O aviso de PITR da aba **Backups** (trocar a imagem por `postgres-ssl`) foi ignorado de propósito: a imagem é do Terraform, e PITR é assunto do ADR de produção. O ADR-0011 decidiu a troca, e a #471 a pôs no Terraform; o PITR liga pelo painel depois do `apply`, e o Terraform não apaga as variáveis `WAL_ARCHIVE_*` que ele grava ([README do Terraform](../../infra/railway/README.md#pitr-e-as-variáveis-que-a-railway-grava-no-banco)) |
| Auto-deploy | Ligado (`auto_deploy = true`). Wait for CI ligado e aplicado com **Deploy Changes** em 02/12/2026 ([runbook, 5.8](railway-runbook.md#58-ligar-wait-for-ci)); falta conferir o `WAITING` no primeiro merge. Para congelar: [runbook](railway-runbook.md#deixar-a-homologação-parada-para-o-teste-do-jogo) |

### Registro de mudanças

Uma linha por `apply`, rotação, restore ou destruição. Sem segredo.

| Data | O que mudou | Quem |
|---|---|---|
| 02/12/2026 | Primeiro `apply` (7 recursos) e primeiro deploy; estado no bucket do ADR-0008, com backup cifrado | Henrique |
| 02/12/2026 | Domínio próprio do painel (`apply` com 1 recurso novo e as variáveis do web) | Henrique |
| 02/12/2026 | IA real: `ai_provider = "Anthropic"` e `Ai__Model` (`apply` só nas variáveis do web) | Henrique |
| 03/12/2026 | E-mail real: `Email__Provider = "Brevo"`, remetente e chave (`apply` só nas variáveis do web) | Henrique |
| 13/12/2026 | Push real: `push_provider = "Fcm"` e `Push__Fcm__ProjectId` (3 variáveis novas no web); imagem do `Postgres` trocada para `postgres-ssl:17` (#471), com backup manual do volume antes. `apply` com 2 recursos alterados; backup cifrado do estado | Henrique |

## Produção

No ar desde 13/12/2026, por decisão do Henrique: subiu sem o teste do push e com a IA desligada, antes de cumpridos todos os itens do ADR-0011 §10 ([pendências](#pendências-da-produção)).

### Acesso à produção

| Item | Valor |
|---|---|
| Painel | `https://painel.universodohelinho.com.br` (domínio próprio, certificado da Let's Encrypt desde 13/12/2026). Também responde em `https://helinho-producao.up.railway.app` (saída `url_publica`) |
| Tela de login do painel | `<URL do painel>/entrar` |
| API do jogo (URL base, já com `/api`) | `https://painel.universodohelinho.com.br/api` (o mesmo host do painel; o domínio raiz fica livre para o site e a política de privacidade das lojas) |
| Saúde | `<URL do painel>/health` e `<URL do painel>/health/ready` |
| DNS | Registro.br: `CNAME painel` e `TXT _railway-verify.painel` (valores em `terraform output dns_dominio_proprio`, estado de produção) |

### O que está publicado na produção

| Item | Valor |
|---|---|
| Projeto e ambiente na Railway | `helinho-producao`, ambiente `producao`, no workspace da contratante. Projeto separado da homologação (ADR-0002 §5.2) |
| Serviços | `helinho-web` (repositório, branch `main`) e `Postgres` (imagem `ghcr.io/railwayapp-templates/postgres-ssl:17` pela tag da versão maior, sem digest, #527; volume `postgres-dados`) |
| Primeiro deploy | 13/12/2026, **Deploy Latest Commit** do commit `54cae17` (o último da `main` na hora; o Henrique conferiu o mesmo commit no deploy ativo da homologação). Publicação **manual**: o Terraform trava o auto-deploy em `producao` |
| Modo da aplicação | `ASPNETCORE_ENVIRONMENT=Production` |
| Banco | Só na rede privada do projeto. **PITR ligado** em 13/12/2026 (bucket `Postgres-PITR`; variáveis gravadas pela Railway: `WAL_ARCHIVE_BUCKET`, `WAL_ARCHIVE_ENDPOINT`, `WAL_ARCHIVE_KEY`, `WAL_ARCHIVE_PATH`, `WAL_ARCHIVE_REGION`, `WAL_ARCHIVE_SECRET`; o `plan` seguinte deu sem mudanças). Agenda de backup do volume diária, semanal e mensal. **Nunca clique em Disable PITR** ([`banco-runbook.md`](banco-runbook.md#11-ligar-o-pitr)) |
| Limites | Replica Limits de 2 vCPU / 1 GB no `helinho-web` e no `Postgres` (ADR-0011 §7). Alerta de gasto por e-mail no workspace, sem limite rígido |
| Seed | Desligado (o Terraform recusa o seed em produção) |
| Primeiro master | Criado em 13/12/2026 com `create-master` pelo `railway ssh` ([`producao-deploy.md`](producao-deploy.md#criar-o-primeiro-master)). E-mail e senha só no gerenciador de senhas do Henrique |
| E-mail | `Email__Provider=Brevo`, remetente "Universo do Hélinho · FUNDHAS" no domínio autenticado. Teste de fumaça feito em 13/12/2026: login do master e "esqueci a senha" entregue, com o link no domínio de produção |
| IA | `Ai__Provider=Off`: liga com `ambientes.producao.ai_provider = "Anthropic"` e a chave da conta da contratante (ADR-0007 IA-4) |
| Push | `Push__Provider=Off`: o push não foi testado em aparelho. Liga só por `ambientes.producao.push_provider = "Fcm"`, com conta de serviço própria de produção ([`push-runbook.md`](push-runbook.md)) |
| Data Protection | Certificado de produção (RSA 3072) gerado em 13/12/2026, válido até dezembro de 2028; PFX e senha no gerenciador de senhas. Rotação a partir de 120 dias antes do vencimento ([runbook, 8.11](railway-runbook.md#811-certificado-do-data-protection-chaves-cifradas-em-repouso)) |
| Estado do Terraform | Bucket do projeto `helinho-estado-producao`, com lock; `estado/producao.s3.tfbackend` e `producao.tfvars` fora do git, no Mac do Henrique; backup cifrado (`age`) depois de cada `apply` |

### Pendências da produção

- **IA:** ligar com a chave da contratante e o limite de gasto na Anthropic.
- **Push:** teste de fumaça na homologação (build do jogo com o SDK do Firebase e a chave do APNs) e o contrato com a FUNDHAS (#37) antes de `Fcm` aqui.
- **Antes do primeiro dado real de aluno:** destino da cópia externa semanal (`pg_dump`, ADR-0011 §5.3) e primeira cópia ensaiada ([`banco-runbook.md`](banco-runbook.md#parte-2--cópia-externa-semanal-pg_dump)).
- **Ensaios na homologação** (ADR-0011 §10): rollback e restauração pelo PITR. Na homologação a imagem ainda está fixada por digest: falta o `apply` da #527 lá para ligar o PITR.
- **Pré-requisitos do ADR-0002 §5.2 sem registro no repositório:** ADR próprio para dado real de menor (ADR-0001 §7), resposta da contratante sobre região e fornecedores (C14, #39) e teto de gasto aprovado (C04, #38). Feitos: estado separado (ADR-0008) e seed recusado.
- **Bloqueio do primeiro dado real de aluno** (dono: Henrique): cópia externa (`pg_dump`) com destino definido, ensaio de rollback e restauração pelo PITR ensaiada.
- **Risco aceito:** só alerta de gasto por e-mail, sem limite rígido (o rígido derruba todos os serviços do workspace, inclusive a homologação).
- **Medir a primeira semana** (ADR-0011 §10, passo 15): uso real, `custos.md` e Replica Limits.

### Registro de mudanças da produção

| Data | O que mudou | Quem |
|---|---|---|
| 13/12/2026 | Bucket do estado (`helinho-estado-producao`); primeiro `apply` (8 recursos: projeto, banco, web, domínios e variáveis); DNS no Registro.br; Replica Limits, agenda de backup e alerta de gasto; primeiro deploy (`54cae17`); primeiro master; teste do e-mail real | Henrique |
| 13/12/2026 | Imagem do `Postgres` pela tag `17`, sem digest (#527; `apply` com 1 recurso alterado, backup de volume antes) e **PITR ligado**; `plan` seguinte sem mudanças; backup cifrado do estado | Henrique |
