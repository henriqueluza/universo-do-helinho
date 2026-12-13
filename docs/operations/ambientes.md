# Ambientes

Registro do que está publicado e de como acessar. Quem mantém é o Henrique, depois de cada `terraform apply`, rotação ou destruição.

**Regras deste arquivo:** nenhuma senha, token, chave, id de workspace ou dado pessoal. Só URL, nomes, datas e onde cada segredo está guardado. Os campos `<a preencher>` são preenchidos no [Passo 7 do runbook](railway-runbook.md#passo-7--url-para-o-desenvolvedor-unity-e-registro-do-ambiente).

**Hoje existe um único ambiente: a homologação** (decisão D1 do Henrique, 22/11/2026). Depois de subir tudo ela fica parada para o desenvolvedor Unity testar ([como manter estável](railway-runbook.md#deixar-a-homologação-parada-para-o-teste-do-jogo)). A produção é etapa posterior; o que falta está em [O que falta para ligar a produção](#o-que-falta-para-ligar-a-produção).

| | Homologação | Produção |
|---|---|---|
| Situação | No ar desde 02/12/2026 | **Desligada.** Não existe na Railway |
| Para quê | Validar o que foi mergeado; integração com o jogo Unity; demonstração | Usuários reais |
| Dados | Só sintéticos (seed) | Reais; depende de ADR próprio |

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

**Desligada.** O código do Terraform já aceita a chave `producao` em `ambientes`, mas ela não está definida, e nenhum recurso de produção existe na Railway. Não há URL, banco nem credencial de produção.

### O que falta para ligar a produção

Pendências de decisão e de código, além da lista do ADR-0002 §5.2 abaixo:

- ~~Issue #225~~ (`validate` no commit que chega à `main`): **feita em 01/12/2026**; falta só conferir no primeiro merge real ([runbook, 5.8](railway-runbook.md#58-ligar-wait-for-ci)).
- **Issue #222:** primeiro master sem o seed. Em produção o seed é proibido, então é preciso outro jeito de criar o primeiro master. Resolvido em código pelo comando `create-master` ([runbook](producao-deploy.md#criar-o-primeiro-master)).
- **D1 do ADR-0002:** hoje aceita na opção A (só homologação). Ligar a produção é decisão nova do Henrique.
- **Push real (ADR-0010 §11):** a produção nasce com `Push__Provider=Off`. `Fcm` só liga por `ambientes.producao.push_provider`, depois do contrato de tratamento com a FUNDHAS que autorize Google e Apple como suboperadores (#37) e do teste de fumaça na homologação ([`push-runbook.md`](push-runbook.md)).
- **`auto_deploy` por ambiente:** a variável é única no Terraform; o `true` da homologação não pode valer para a produção (ADR-0002 §7.5; Issue #326).

**Plano de produção:** [ADR-0011](../architecture/ADR-0011-producao.md) (proposto): banco, backup, réplicas, limites, custos, variáveis e a ordem do primeiro deploy.

Antes de ligar (ADR-0002 §5.2):

1. ADR próprio para receber dado real de menor (ADR-0001 §7).
2. Resposta da contratante sobre região e fornecedores permitidos (C14, Issue #39): os dados ficariam nos Estados Unidos.
3. Teto de gasto aprovado (C04).
4. Estado do Terraform separado por ambiente: bucket e chave próprios no projeto `helinho-estado-producao` (ADR-0008, Issue #317; [runbook, 8.9](railway-runbook.md#produção-quando-for-ligada)).
5. `Seed__Enabled` desligado. O Terraform recusa o seed em `producao`.
6. Domínio próprio e DNS (C15).

Quando existir, a produção será um **segundo projeto** na Railway (`helinho-producao`), nunca um segundo ambiente dentro do projeto de homologação.
