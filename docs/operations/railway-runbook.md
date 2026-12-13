# Runbook — homologação na Railway com Terraform

**Para quem:** Henrique, sozinho, na própria máquina (macOS). **Escrito em:** 18/11/2026. **Revisto em:** 19/11/2026, depois da leitura "no papel" (Issue #117), em 22/11/2026 para a decisão D3 (Issue #226) e em 01/12/2026 para o estado remoto (Issue #317, ADR-0008).
**Descreve:** o Terraform de `infra/railway/` (esqueleto no PR #100; recursos no PR #322, da Issue #107; testes no PR #323; domínio próprio no PR #330; todos já na `main`), o ADR-0002 (`docs/architecture/ADR-0002-hospedagem-railway.md`, PR #101) e o `Dockerfile` da raiz.

> **Nada deste runbook foi executado.** Nenhum agente rodou `plan`, `apply`, criou conta, token ou recurso. Os passos de painel foram conferidos na documentação da Railway em 18 e 19/11/2026 (seção [Fontes](#fontes); as marcas `[F1]`, `[F2]`… apontam para ela). Onde a documentação não dá o nome do botão, o texto diz "o nome pode variar". Onde um comportamento não pôde ser confirmado, o passo traz **Confira:** com o que fazer em cada caso; o índice desses pontos está em [Fatos não confirmados](#fatos-não-confirmados-e-onde-cada-um-é-tratado).

Só dados sintéticos em homologação. Produção não é ligada por este runbook.

## Decisões do Henrique em 22/11/2026 que este runbook segue

- **D1 do ADR-0002: só homologação por enquanto.** Depois de subir tudo, o ambiente fica parado para o desenvolvedor Unity testar com estabilidade. Produção é etapa posterior ([`ambientes.md`](ambientes.md#o-que-falta-para-ligar-a-produção)).
- **D3: auto-deploy ligado em homologação** (`auto_deploy = true` no `terraform.tfvars`). Cada merge na `main` publica sozinho. O padrão da variável no Terraform continua `false`; quem liga é o `terraform.tfvars`.
- **Wait for CI espera build e testes (Issue #225, 01/12/2026):** o workflow `validate` roda também no commit que chega à `main`, além do `security`. Com **Wait for CI** ligado, a Railway só publica quando os dois terminam verdes; se um falha, o deploy é pulado (aparece em **Show Skipped**). Detalhes: [Wait for CI](#58-ligar-wait-for-ci).
- **D4 aceita:** as chaves do Data Protection ficam numa tabela do PostgreSQL, com o pacote oficial (PR #120, já na `main`). O painel não desloga a cada deploy.
- **Senhas do seed:** valores genéricos, só para testes, definidos por ele em `TF_VAR_seed_password` (master e administradores) e `TF_VAR_seed_student_password` (alunos, a que vai ao desenvolvedor Unity) na máquina dele. Nunca em arquivo versionado.
- **Domínio próprio do painel:** entra depois, pela variável `dominio_proprio` (já na `main`, PR #330; passo a passo em `docs/operations/railway-dominio.md`). Os exemplos usam `paineladm.example.org`. O domínio real nunca entra no repositório.

## O caminho feliz em 10 linhas

1. **Igor:** entrar no workspace da contratante na Railway como Admin e saber o plano (Hobby ou Pro) e o teto de gasto. → [Passo 1](#passo-1--o-que-pedir-ao-igor)
2. **Repositório e ferramentas:** PRs #100 (Terraform), #101 (ADR), #104 (`/health/ready`) e #120 (Data Protection, D4 aceita) já estão na `main`: só confira; Terraform 1.16 ou 1.17 e `tflint` 0.66+. → [Passo 2](#passo-2--ferramentas-e-token-da-railway)
3. **Token:** criar um token de **workspace** em `railway.com/account/tokens` e guardar no gerenciador de senhas. → [2.5](#25-criar-o-token-de-workspace)
4. **GitHub App:** instalar a app da Railway na conta do GitHub com acesso a `universo-do-helinho`. → [Passo 3](#passo-3--github-app-da-railway-no-repositório)
5. **Entradas:** copiar `terraform.tfvars.example` para `terraform.tfvars` e descomentar `auto_deploy = true`; `read -rs` de `RAILWAY_TOKEN`, `TF_VAR_seed_password` e `TF_VAR_seed_student_password` em um terminal só do Terraform. → [Passo 4](#passo-4--terraformtfvars-e-variáveis-de-ambiente)
6. **Terraform:** projeto `helinho-estado-homologacao` com um bucket e a chave dele no gerenciador de senhas → `init -migrate-state -backend-config=…` → `plan -out` (esperado: `Plan: 7 to add`, nenhum domínio nem TCP proxy no banco, nenhum segredo na tela) → conferir a proteção da `main` → `apply`. → [Passo 5](#passo-5--init-plan-e-apply)
7. **Estado:** o estado fica no bucket ([8.9](#89-onde-fica-o-estado-do-terraform)); backup cifrado com `terraform state pull | age` logo depois do `apply`. → [5.7](#57-backup-cifrado-do-estado)
8. **Wait for CI e primeiro deploy:** logo depois do `apply`, ligar **Wait for CI** no painel ([5.8](#58-ligar-wait-for-ci)). Com `auto_deploy = true` a Railway já publica sozinha; confira que o pre-deploy `migrate` rodou e o deploy ficou ativo (se não houver deploy, `Cmd+K` → **Deploy Latest Commit**). → [Passo 6](#passo-6--primeiro-deploy-e-conferências)
9. **Conferir:** `/health/ready` responde 200, login no painel com `master@helinho.example`, `POST /api/login` com a matrícula `2026001`. → [6.4](#64-healthready)
10. **Registrar:** preencher `docs/operations/ambientes.md` e passar a URL da API (já com `/api`) e a credencial sintética ao desenvolvedor Unity. → [Passo 7](#passo-7--url-para-o-desenvolvedor-unity-e-registro-do-ambiente)

Operação do dia a dia (publicar, rollback, backup, restore, rotação, destruição): [Passo 8](#passo-8--operação). Estabilidade para o teste do jogo: [Deixar a homologação parada](#deixar-a-homologação-parada-para-o-teste-do-jogo). O que fica para depois: [Passo 9](#passo-9--o-que-fica-para-depois).

## Variável → onde pegar → onde colocar

| Variável | Onde pegar | Onde colocar | Segredo? |
|---|---|---|---|
| `RAILWAY_TOKEN` | Você cria: `railway.com/account/tokens`, com o workspace da contratante selecionado ([2.5](#25-criar-o-token-de-workspace)) | Gerenciador de senhas. No uso: `read -rs` no terminal do Terraform. Nunca em arquivo, `tfvars`, CI ou chat | sim |
| `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY` | Aba **Credentials** do bucket do projeto `helinho-estado-homologacao` ([5.1](#51-init)). São a chave do bucket do estado, não da AWS | Gerenciador de senhas, entrada "Helinho — bucket do estado (homologação)". No uso: `read -rs` no terminal do Terraform. Nunca em arquivo, `.tfbackend`, CI ou chat. A de produção é outra entrada, de outro bucket | sim |
| `TF_VAR_seed_password` | Você gera no gerenciador de senhas: mínimo de 16 caracteres (exigido pelo Terraform), recomendado 20 ou mais, com minúscula, maiúscula, dígito e símbolo | Gerenciador de senhas. No uso: `read -rs` no terminal do Terraform. O Terraform a grava na Railway como `HELINHO_SEED_PASSWORD` | sim |
| `TF_VAR_seed_student_password` | Você gera no gerenciador de senhas, com a mesma regra da anterior e **diferente** dela | Gerenciador de senhas, em outra entrada. No uso: `read -rs` no terminal do Terraform. O Terraform a grava na Railway como `HELINHO_SEED_STUDENT_PASSWORD` | sim |
| `workspace_id` | Só se o token enxergar mais de um workspace, o que acontece com token de conta. Vem de `railway whoami --json`, no terminal da CLI ([5.5](#55-se-o-apply-falhar-no-meio)) | `infra/railway/terraform.tfvars` | não |
| `auto_deploy` | Decisão D3 do Henrique (22/11/2026): `true` em homologação | `infra/railway/terraform.tfvars`: descomente `auto_deploy = true` ([4.1](#41-criar-o-terraformtfvars)) | não |
| `ambientes`, `repositorio`, `branch`, `regiao`, `serverless`, `postgres_imagem`, `variaveis_web` | Os padrões de `terraform.tfvars.example` já servem. Exceção provável: o subdomínio padrão `helinho-homologacao` é único em toda a Railway e pode estar ocupado; aí defina `ambientes.homologacao.subdominio` | `infra/railway/terraform.tfvars`, só se for mudar | não |
| `TF_VAR_brevo_api_key` | Painel da Brevo, na Sprint 3 | Não defina agora | sim |
| `TF_VAR_ai_api_key` | Painel do provedor de IA, na Sprint 4 | Não defina agora | sim |
| `TF_VAR_data_protection_certificados` | Você gera com `openssl`, um certificado por ambiente ([8.11](#811-certificado-do-data-protection-chaves-cifradas-em-repouso)) | Gerenciador de senhas (PFX anexo e senha). No uso: montado com `jq` no terminal do Terraform. O Terraform grava na Railway `DataProtection__CertificatePfxBase64` e `DataProtection__CertificatePassword`, só no ambiente da chave do mapa. Obrigatório em `producao`; opcional na homologação | sim |
| Senha do banco | O Terraform gera (`random_password`); você nunca digita | Fica em texto no estado do Terraform e na Railway (variável `PGPASSWORD` do serviço `Postgres`) | sim |
| `url_publica`, `url_api` | `terraform output`, depois do `apply` | `docs/operations/ambientes.md`; a `url_api` vai para o desenvolvedor Unity | não |
| Service Instance ID do `Postgres` | Painel: serviço `Postgres` → `Cmd+K` → **Copy Service Instance ID** | Só no terminal da CLI, para o túnel do `pg_dump` ([8.4](#84-pg_dump-para-fora-da-plataforma)) | não |

## Convenções

- **Dois terminais, nunca misturados.**
  - **Terminal do Terraform:** onde `RAILWAY_TOKEN`, `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, `TF_VAR_seed_password` e `TF_VAR_seed_student_password` estão exportados. Só roda `terraform`, `curl`, `jq` e `age`. **Nunca rode a CLI `railway` nele:** a CLI lê `RAILWAY_TOKEN` como token de **projeto**, e o seu é de workspace [F3].
  - **Terminal da CLI:** aberto à parte, sem `RAILWAY_TOKEN`, autenticado com `railway login`. É usado no [Passo 8](#passo-8--operação) e, se você precisar do id do workspace, no [5.5](#55-se-o-apply-falhar-no-meio).
- Todos os comandos partem da **raiz do repositório**.
- `<…>` é marcador: troque pelo seu valor. Nenhum exemplo traz segredo.
- **✔ Confira:** é o resultado esperado. **Se der errado:** é a saída mais provável. **Confira:** (sem o ✔) marca comportamento que ninguém verificou ainda.
- No painel da Railway, `Cmd+K` abre a paleta de comandos (`Ctrl+K` fora do macOS).

---

## Passo 1 — O que pedir ao Igor

O Igor é o contato da contratante para a conta da Railway (C19). Mande as perguntas abaixo de uma vez e anote as respostas na tabela "Conta e limites" de `docs/operations/ambientes.md`.

1. **Convite para o workspace da contratante**, com o seu usuário da Railway, no papel **Admin**. O convite é feito em: engrenagem ao lado do nome do workspace → aba **People** [F16].
   - Por que Admin: o papel Member cria projeto, serviço, variável e volume, mas **não apaga** projeto nem serviço e não vê cobrança [F16]. Sem Admin você não consegue limpar um serviço órfão ([5.5](#55-se-o-apply-falhar-no-meio)), destruir o ambiente ([8.8](#88-destruir-o-ambiente)) nem configurar o alerta de gasto [F18].
2. **Qual é o plano do workspace: Hobby ou Pro?** (ADR-0002 §16, item 7.)
   - **Confira:** a documentação diz que só Pro e Enterprise aceitam membros no workspace [F17]. Se for **Hobby**, o Igor não vai conseguir convidar você. Pare e decida com ele entre: subir o workspace para Pro (US$ 20/mês, que já cobre o uso estimado da homologação, ver `docs/operations/custos.md`), ou ele mesmo criar o token de workspace e passá-lo a você pelo gerenciador de senhas. No segundo caso, a conexão com o GitHub ([Passo 3](#passo-3--github-app-da-railway-no-repositório)) passa a depender da conta dele.
   - O plano também muda o prazo do rollback (72 h no Hobby, 120 h no Pro [F17]) e a retenção de logs (7 dias no Hobby, 30 no Pro [F9]).
3. **Quem paga e qual é o teto.** A estimativa é de cerca de US$ 4 de uso por mês: fatura de US$ 5 no Hobby ou US$ 20 no Pro (`docs/operations/custos.md`). Peça um número de teto por escrito (C04).
4. **O que mais roda nesse workspace** e se já existe **limite rígido de gasto**. O limite rígido desliga **todos** os serviços do workspace quando é atingido [F18]; ligar ou não é decisão do Igor.
5. **Alerta de gasto por e-mail** (sugestão de `custos.md`: US$ 10). É um clique de Admin do workspace ([Passo 9](#passo-9--o-que-fica-para-depois)).

**✔ Confira:** ao entrar em `https://railway.com`, o seletor de workspace (canto superior esquerdo) mostra o workspace da contratante, e você tem por escrito o plano e o teto.

**Se der errado:** o convite não chega ou o workspace não aparece → confirme com o Igor o e-mail ou o usuário do GitHub que ele convidou; a Railway associa o convite à conta com que você entra.

---

## Passo 2 — Ferramentas e token da Railway

### 2.1 Conferir que a `main` tem tudo

**Pré-requisitos do primeiro `apply`, todos já mergeados na `main` (conferido em 25/11/2026):**

| PR | O que traz | Sem ele |
|---|---|---|
| #100, #322, #323, #330 | O Terraform de `infra/railway/`: esqueleto e workflow `infra.yml`, recursos (projeto, serviços, banco, variáveis), testes das validações e domínio próprio | Não há o que aplicar |
| #101 | ADR-0002 e `docs/operations/custos.md` | As decisões D1 a D5 não estão registradas |
| #104 | A rota `/health/ready` | O healthcheck do serviço aponta para ela: **o primeiro deploy falha no healthcheck** |
| #120 | Chaves do Data Protection no PostgreSQL (pacote e migração), decisão D4 aceita | Cada deploy derruba as sessões do painel |

Já estão na `main`: #102 (`migrate`), #105 (`Dockerfile`) e #106 (proxy).

```sh
git switch main
```

```sh
git pull --ff-only
```

```sh
ls infra/railway/versions.tf infra/railway/modules/ambiente/main.tf docs/architecture/ADR-0002-hospedagem-railway.md Dockerfile
```

**✔ Confira:** os quatro caminhos são listados, sem `No such file or directory`.

```sh
grep -c '"/health/ready"' src/Helinho.Web/Composition/HealthEndpoint.cs
```

**✔ Confira:** imprime `1`.

**Se der errado:** imprime `0` ou falta arquivo → algum PR ainda não foi mergeado. **Pare aqui.** Sem a rota `/health/ready` (PR #104) o healthcheck da Railway nunca recebe 2xx e todo deploy falha depois de 120 segundos.

**Data Protection (D4 aceita pelo Henrique em 22/11/2026):** tabela no PostgreSQL com o pacote oficial, PR #120, já na `main`. Confira com o `grep` abaixo; as sessões do painel persistem entre deploys.

```sh
grep -c 'DataProtection.EntityFrameworkCore' Directory.Packages.props
```

**✔ Confira:** imprime `1`.

**Se der errado:** imprime `0` → a `main` local está desatualizada; refaça o `git pull --ff-only`.

### 2.2 Terraform na versão fixada

`infra/railway/versions.tf` aceita `>= 1.16.0, < 1.18.0`. O workflow `infra.yml` do CI (PR #100) usa a 1.17.2, que era a estável em 18/11/2026 [F19].

```sh
terraform version
```

**✔ Confira:** a primeira linha é `Terraform v1.16.x` ou `Terraform v1.17.x`.

**Se der errado:**

- `command not found` → instale [F19]:

  ```sh
  brew tap hashicorp/tap
  ```

  ```sh
  brew install hashicorp/tap/terraform
  ```

- Versão 1.18 ou maior (o Homebrew instala sempre a mais nova) → o `init` falha com `Unsupported Terraform Core version`. Baixe o binário da 1.17.2 em `https://releases.hashicorp.com/terraform/1.17.2/`, confira o SHA-256 publicado na mesma página e ponha o binário à frente no `PATH`. Não mude `versions.tf` para aceitar a versão nova: isso é um PR `chore` próprio.

### 2.3 `tflint` e utilitários

`infra/railway/.tflint.hcl` exige `tflint` 0.66 ou maior.

O `tflint` saiu do Homebrew (conferido em 02/12/2026: `No available formula with the name "tflint"`). Instale pelo binário oficial, conferindo o checksum, e o resto pelo Homebrew:

```sh
brew install jq age
```

```sh
(
  TMP="$(mktemp -d)" && cd "$TMP" &&
  gh release download v0.66.0 --repo terraform-linters/tflint --pattern 'tflint_darwin_arm64.zip' --pattern 'checksums.txt' &&
  grep ' tflint_darwin_arm64.zip$' checksums.txt | shasum -a 256 -c - &&
  unzip -q tflint_darwin_arm64.zip &&
  mkdir -p ~/.local/bin && mv tflint ~/.local/bin/ &&
  rm -rf "$TMP"
)
```

A linha do `shasum` tem de imprimir `OK`; com `FAILED`, o bloco para sem instalar. O `checksums.txt` vem do mesmo release: a conferência pega download corrompido, não um release adulterado. O `gh` precisa estar autenticado (`gh auth status`). Para outra versão, troque o `v0.66.0`; em Mac Intel, troque `darwin_arm64` por `darwin_amd64`. `~/.local/bin` precisa estar no `PATH`.

```sh
tflint --version
```

**✔ Confira:** `TFLint version 0.66.x` ou maior. `jq --version` e `age --version` respondem.

**Se der errado:** versão menor que 0.66 → baixe a versão nova pelo mesmo bloco.

### 2.4 O conflito do nome `RAILWAY_TOKEN`

Leia antes de criar o token.

- A Railway tem três tipos de token [F1]: de **conta** (tudo o que o seu usuário alcança, em todos os workspaces), de **workspace** (só aquele workspace) e de **projeto** (um ambiente de um projeto; usa outro cabeçalho HTTP).
- O provider do Terraform lê a variável de ambiente `RAILWAY_TOKEN` e exige token de **conta ou de workspace** [F2]. Token de projeto não funciona, e nem poderia criar o projeto.
- A CLI `railway` usa o **mesmo nome** `RAILWAY_TOKEN` para token de **projeto**, e `RAILWAY_API_TOKEN` para conta ou workspace [F3].

Consequência: `RAILWAY_TOKEN` é exportado **só** no terminal do Terraform, e a CLI nunca roda nele.

### 2.5 Criar o token de workspace

1. Entre em `https://railway.com/account/tokens` [F1].
2. No formulário de novo token, dê um nome que diga para que serve (por exemplo `terraform-helinho-homologacao`).
3. No seletor de workspace do formulário, escolha **o workspace da contratante**. É isso que faz o token ser de workspace. A opção "No workspace" cria um token de **conta**, que enxerga também os seus projetos pessoais: não use [F1].
4. Crie o token (o nome do botão pode variar).
5. Copie o valor **direto para o gerenciador de senhas**, em uma entrada própria (sugestão: "Railway — token Terraform helinho homologação"). Não cole em chat, e-mail, nota, arquivo ou no histórico do shell.

**✔ Confira:** a lista de tokens da página mostra o token novo, associado ao workspace da contratante, e o valor está salvo no gerenciador.

**Confira:** a documentação não diz se o valor é mostrado só uma vez [F1]. Trate como se fosse: se não conseguir ver o valor de novo, apague o token e crie outro.

**Se der errado:** o workspace da contratante não aparece no seletor → você ainda não é membro dele (volte ao [Passo 1](#passo-1--o-que-pedir-ao-igor)) ou o seu papel não permite criar token. A documentação não diz qual papel é exigido [F16]; peça Admin.

**Escopo e validade:** o token de workspace alcança **todos** os projetos daquele workspace, não só o Helinho [F1]. É o menor escopo que o provider aceita. Guarde como guardaria a senha da conta, e troque conforme [8.6](#86-rotação-do-token-da-railway).

---

## Passo 3 — GitHub App da Railway no repositório

O serviço `helinho-web` é ligado ao repositório `henriqueluza/universo-do-helinho`, que é **privado**. Sem a integração, a criação do serviço falha no meio do `apply` e deixa um serviço órfão ([5.5](#55-se-o-apply-falhar-no-meio)).

1. **Ligue a sua conta da Railway ao GitHub.** A documentação exige isso ("You must link your Railway account to GitHub") sem dar o caminho no painel [F4]. Se você entra na Railway com o GitHub, já está ligado. Se não, procure a conexão com o GitHub nas configurações da conta (o nome da seção pode variar).
2. **Instale a app.** Abra `https://github.com/apps/railway-app/installations/new` (é o link que a documentação da Railway indica [F4]).
3. Escolha a conta **`henriqueluza`** (a dona do repositório).
4. Em "Repository access", escolha **Only select repositories** e marque só **`universo-do-helinho`**. Não dê acesso a todos os repositórios.
5. Confirme a instalação (botão **Install** ou **Save**; o nome pode variar).

**✔ Confira:** em `https://github.com/settings/installations`, a app **Railway App** aparece com acesso a `universo-do-helinho`. No painel da Railway, dentro do workspace da contratante, o botão de novo projeto com a opção de repositório do GitHub lista `henriqueluza/universo-do-helinho` (clique em **Refresh** se a lista estiver velha [F5]). **Feche sem criar nada:** quem cria o projeto é o Terraform.

**Se der errado:**

- O repositório não aparece na lista → em `https://github.com/settings/installations` → **Configure** na Railway App: veja se há pedido de permissão pendente para aceitar e se o repositório está marcado. Depois, **Refresh** na Railway [F5].
- Continua sem aparecer → desinstale e reinstale a app; é o último recurso que a documentação indica [F5].

**Confira (não confirmado em fonte):** o Terraform conecta o repositório usando um token de **workspace**, que não é ligado a um usuário. A documentação só diz que o auto-deploy exige "pelo menos um membro do projeto com conta do GitHub conectada" e acesso de contribuidor ao repositório [F5]. Se, no `apply`, a criação de `railway_service.web` falhar com erro que cita o repositório ou o GitHub, siga a primeira linha da tabela de [5.5](#55-se-o-apply-falhar-no-meio).

---

## Passo 4 — `terraform.tfvars` e variáveis de ambiente

### 4.1 Criar o `terraform.tfvars`

```sh
cp infra/railway/terraform.tfvars.example infra/railway/terraform.tfvars
```

```sh
git check-ignore -v infra/railway/terraform.tfvars
```

**✔ Confira:** o segundo comando imprime a regra `*.tfvars` do `.gitignore`. `git status --short` não mostra o arquivo.

**Se der errado:** o `git check-ignore` não imprime nada → o `.gitignore` do PR #110 não está na sua `main`. Pare e volte ao [2.1](#21-conferir-que-a-main-tem-tudo).

**Uma edição é obrigatória.** Todas as linhas do exemplo vêm comentadas e mostram os padrões (só `homologacao`, com seed ligado; `auto_deploy = false`; região `us-east4-eqdc4a`; `postgres-ssl:17` da Railway, só pela tag da versão maior). Pela decisão D3 do Henrique (22/11/2026), em homologação o auto-deploy fica **ligado**: abra o arquivo e descomente a linha, trocando o valor:

```hcl
auto_deploy = true
```

O padrão da variável no Terraform continua `false` (é o previsto para produção); quem liga é o seu `terraform.tfvars`, que o git ignora. Edite o resto só se:

| Situação | O que descomentar |
|---|---|
| O token enxerga mais de um workspace (o erro aparece no `apply`) | `workspace_id = "<id do workspace>"` |
| O subdomínio `helinho-homologacao` já existe na Railway (o erro aparece no `apply`) | `ambientes = { homologacao = { seed_enabled = true, subdominio = "<outro-nome>" } }` |

**Confira:** `grep -n '^auto_deploy' infra/railway/terraform.tfvars` imprime `auto_deploy = true`. Sem essa linha o `plan` do [5.3](#53-plan) mostra o watch pattern de "deploy desligado" e a homologação nasce em publicação manual.

**Domínio próprio:** não preencha agora. Ele entra depois, pelo `dominio_proprio` dentro de `ambientes` (exemplo `paineladm.example.org`, sem `https://` e sem barra), pelo passo a passo de `docs/operations/railway-dominio.md`, **depois** do primeiro deploy.

**Segredo não entra nesse arquivo.** Não acrescente `producao` em `ambientes` ([Passo 9](#passo-9--o-que-fica-para-depois)).

### 4.2 Gerar as senhas do seed

No gerenciador de senhas, gere **duas** senhas, diferentes entre si, cada uma com **minúscula, maiúscula, dígito e símbolo**. O **mínimo é 16 caracteres**, exigido pelo Terraform, que recusa senha menor ou sem uma das quatro classes; o **recomendado é 20 ou mais**. Salve em uma entrada própria (sugestão: "Helinho homologação — senha do seed" e "Helinho homologação — senha do aluno").

A primeira (`TF_VAR_seed_password`) vale para o master e os administradores, que entram no painel. A segunda (`TF_VAR_seed_student_password`) vale para os alunos e é a única que vai ao desenvolvedor Unity. O Terraform recusa as duas iguais. Não reutilize senha de outro lugar.

### 4.3 Exportar os segredos sem deixá-los no histórico

Abra um terminal novo: ele é o **terminal do Terraform**. O `read -rs` lê sem mostrar na tela e sem gravar no histórico do shell (funciona em `zsh` e `bash`). Depois de cada comando abaixo o cursor fica parado, **sem prompt**: cole o valor e aperte Enter.

```sh
read -rs RAILWAY_TOKEN && export RAILWAY_TOKEN
```

```sh
read -rs AWS_ACCESS_KEY_ID && export AWS_ACCESS_KEY_ID
```

```sh
read -rs AWS_SECRET_ACCESS_KEY && export AWS_SECRET_ACCESS_KEY
```

```sh
read -rs TF_VAR_seed_password && export TF_VAR_seed_password
```

```sh
read -rs TF_VAR_seed_student_password && export TF_VAR_seed_student_password
```

```sh
echo "token: ${#RAILWAY_TOKEN} | bucket: ${#AWS_ACCESS_KEY_ID}/${#AWS_SECRET_ACCESS_KEY} | senha do seed: ${#TF_VAR_seed_password} | senha do aluno: ${#TF_VAR_seed_student_password} caracteres"
```

**✔ Confira:** o `echo` mostra só **tamanhos**: o do token e os das duas partes da chave do bucket maiores que zero, e o das duas senhas maior ou igual a 16. Nenhum valor aparece na tela.

Os dois `AWS_*` são a chave do bucket do estado de **homologação** ([5.1](#51-init)). Se o seu `~/.aws` tiver perfil configurado, rode também `unset AWS_PROFILE AWS_SESSION_TOKEN` neste terminal, para o Terraform não misturar credenciais.

**Se der errado:**

- Tamanho `0` → o valor não foi colado; repita o `read`.
- Você digitou `export RAILWAY_TOKEN=<valor>` por engano → o valor ficou no histórico. Apague a linha do histórico (`~/.zsh_history`) e **troque o token** ([8.6](#86-rotação-do-token-da-railway)).

Regras desse terminal: não rode `railway`, não rode `env` nem `set` (imprimem os valores), não compartilhe a tela. Ao terminar o dia:

```sh
unset RAILWAY_TOKEN AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY TF_VAR_seed_password TF_VAR_seed_student_password
```

---

## Passo 5 — `init`, `plan` e `apply`

Tudo no terminal do Terraform. O estado fica no bucket de homologação (ADR-0008), nunca no disco nem no git ([8.9](#89-onde-fica-o-estado-do-terraform)).

### 5.1 `init`

**Antes, uma vez: o bucket do estado** (ADR-0008). Ele fica num projeto próprio, fora do Terraform, para que um `destroy` da homologação não apague o estado junto.

1. No painel da Railway, no workspace da contratante: **New Project** → **Empty Project**, com o nome `helinho-estado-homologacao` (o nome do botão pode variar).
2. Dentro dele: **Create** → **Bucket** [F23]. Região: a mais próxima de `us-east4` que o painel oferecer (não muda depois de criada [F23]).
3. Na aba **Credentials** do bucket, copie o nome do bucket, o endpoint e o estilo de URL (virtual-hosted ou path-style). Guarde o **Access Key ID** e o **Secret Access Key** no gerenciador de senhas, na entrada "Helinho — bucket do estado (homologação)", e exporte os dois ([4.3](#43-exportar-os-segredos-sem-deixá-los-no-histórico)).
4. Crie a configuração do backend a partir do modelo e preencha `bucket`, `endpoints` e `use_path_style` com o que a aba mostrou:

```sh
cp infra/railway/estado/homologacao.s3.tfbackend.example infra/railway/estado/homologacao.s3.tfbackend
```

```sh
git status --short infra/railway/estado
```

**✔ Confira:** o `git status` não lista o `.s3.tfbackend` (o `.gitignore` o ignora). O arquivo não tem chave nem segredo; a chave vive só nas variáveis `AWS_*`.

Agora o `init`. O `-migrate-state` copia para o bucket um `infra/railway/terraform.tfstate` local, se existir de antes do ADR-0008; sem estado local, só inicializa:

```sh
terraform -chdir=infra/railway init -migrate-state -backend-config=estado/homologacao.s3.tfbackend
```

Se o Terraform perguntar se deve copiar o estado existente para o backend novo, responda `yes` e siga a conferência da migração ([8.9](#89-onde-fica-o-estado-do-terraform)).

**✔ Confira:** `Successfully configured the backend "s3"!` e `Terraform has been successfully initialized!`; os providers instalados são `terraform-community-providers/railway v0.6.3` e `hashicorp/random v3.9.x`; `git status --short infra/railway` continua vazio (o `.terraform.lock.hcl` não mudou).

**Se der errado:**

- `Unsupported Terraform Core version` → versão errada do Terraform ([2.2](#22-terraform-na-versão-fixada)).
- O `init` pergunta `bucket` ou `region` → faltou `-backend-config=estado/homologacao.s3.tfbackend`. Interrompa com `Ctrl+C`.
- `NoCredentialProviders`, `InvalidAccessKeyId` ou `403` → os `AWS_*` não foram exportados neste terminal, ou são de outro bucket.
- Erro de DNS ou de certificado com o nome do bucket no host → o bucket pede path-style: `use_path_style = true` no `.s3.tfbackend` e repita o `init` com `-reconfigure` no lugar de `-migrate-state`.
- O lockfile aparece modificado no `git status` → a sua plataforma não está entre as três do lockfile (`linux_amd64`, `darwin_arm64`, `darwin_amd64`). Desfaça com `git checkout -- infra/railway/.terraform.lock.hcl` e abra uma Issue; não commite o lockfile alterado à mão.

### 5.2 Validar antes de planejar

```sh
terraform -chdir=infra/railway validate
```

```sh
(cd infra/railway && tflint --init && tflint --recursive)
```

```sh
terraform -chdir=infra/railway test
```

**✔ Confira:** `Success! The configuration is valid.`; o `tflint` termina sem imprimir achados; e o `test` termina com `Success!` e `0 failed`. O `terraform test` usa providers simulados: só planeja em memória e não fala com a Railway, mesmo com `RAILWAY_TOKEN` exportado (`infra/railway/README.md`).

### 5.3 `plan`

O arquivo de plano guarda os segredos em texto. Ele fica **fora do repositório**, em uma pasta só sua, e é apagado depois do `apply`. O `.gitignore` já bloqueia `*.tfplan` e `tfplan` (PR #116), mas isso só impede o commit: o arquivo continuaria em claro dentro do repositório. Por isso o plano vai para `~/.helinho-infra/`, sempre com nome terminado em `.tfplan`.

```sh
mkdir -p ~/.helinho-infra && chmod 700 ~/.helinho-infra
```

```sh
terraform -chdir=infra/railway plan -out="$HOME/.helinho-infra/homologacao.tfplan"
```

**✔ Confira, na saída do `plan`:**

1. A última linha do resumo é **`Plan: 7 to add, 0 to change, 0 to destroy.`**
2. Os sete recursos são, todos sob `module.ambiente["homologacao"]`: `railway_project.this`, `random_password.postgres`, `railway_service.postgres`, `railway_variable_collection.postgres`, `railway_service.web`, `railway_service_domain.web`, `railway_variable_collection.web`.
3. **Não existe** `railway_tcp_proxy`, e o **único** `railway_service_domain` é o `.web`. O banco não tem endereço público.
4. Em `railway_service.web`: `source_repo = "henriqueluza/universo-do-helinho"`, `source_repo_branch = "main"`, `watch_patterns = []` (com `auto_deploy = true`; se aparecer `["/.auto-deploy-desligado"]`, o `terraform.tfvars` está sem a linha do [4.1](#41-criar-o-terraformtfvars)), `predeploy_command = "tini -- dotnet Helinho.Web.dll migrate"`, `predeploy_timeout = 300`, `healthcheck_path = "/health/ready"`, `healthcheck_timeout = 120`.
5. Em `railway_service.postgres`: `source_image = "ghcr.io/railwayapp-templates/postgres-ssl:17"` (só a tag da versão maior, sem digest: o PITR recusa digest, #527; até a #471 era `postgres:17.12@sha256:…`) e o volume `postgres-dados` em `/var/lib/postgresql/data`.
6. `railway_variable_collection.web` e, em `Changes to Outputs`, a saída `ambientes` (`variaveis_web`) listam **18 nomes**: `ASPNETCORE_ENVIRONMENT`, `PORT`, `Proxy__TrustForwardedHeaders`, `ConnectionStrings__Default`, `Seed__Enabled`, `HELINHO_SEED_PASSWORD`, `HELINHO_SEED_STUDENT_PASSWORD`, os cinco `Api__Auth__*`, `Email__Provider`, `Email__DailyLimit`, `Ai__Provider`, `Ai__TimeoutSeconds`, `Ai__DailyQuotaPerAdmin` e `Ai__DailyGlobalLimit`. Nenhuma variável de Brevo ou de IA além dessas (as vazias não são enviadas; ADR-0002 §16, item 6: não se sabe se a API da Railway aceita valor vazio). Conferido na `main` de 25/11/2026, já com as variáveis de e-mail e de IA da Issue #229 (PRs #333 e #344) e com o `dominio_proprio` ainda vazio (com ele, `App__PublicBaseUrl` é a 19ª).
7. **Nenhum segredo na tela:** todos os valores de variável aparecem como `(sensitive value)`, inclusive os que não são segredo.

Duas conferências por comando, que não imprimem o segredo:

```sh
terraform -chdir=infra/railway show "$HOME/.helinho-infra/homologacao.tfplan" | grep -cF -f <(printf '%s\n' "$TF_VAR_seed_password" "$TF_VAR_seed_student_password")
```

**✔ Confira:** imprime `0` (a senha do seed não aparece no plano legível).

```sh
terraform -chdir=infra/railway show "$HOME/.helinho-infra/homologacao.tfplan" | grep -c -e railway_tcp_proxy -e railway_custom_domain
```

**✔ Confira:** imprime `0`.

**Se der errado:**

- `Com o seed ligado, defina TF_VAR_seed_password com 16 ou mais caracteres…` (ou `TF_VAR_seed_student_password`, ou `…precisa ser diferente…`) → a senha não foi exportada, é fraca ou as duas são iguais ([4.2](#42-gerar-as-senhas-do-seed), [4.3](#43-exportar-os-segredos-sem-deixá-los-no-histórico)).
- `O seed sintético só pode ser ligado em homologacao.` ou `Ambientes aceitos: homologacao e producao.` → você mexeu em `ambientes`; volte ao padrão.
- O número não é 7 → **não aplique**. Compare com a lista do item 2 e descubra o que sobrou ou faltou no `terraform.tfvars`.

O primeiro `plan`, sem estado, provavelmente não fala com a Railway: um token errado só aparece no `apply`, que falha no primeiro recurso sem criar nada.

### 5.4 `apply`

**Antes do `apply`, confira a proteção da `main`.** Com `auto_deploy = true`, o próprio `apply` pode publicar, e a proteção da `main` é a única barreira antes de cada deploy; o ADR-0002 §7.5 deixa a você conferi-la antes do primeiro `apply`. O ruleset `protect-main` deve exigir PR e os checks `validate`, `semgrep`, `gitleaks` e `pr-size` antes do merge. Veja em `gh api repos/henriqueluza/universo-do-helinho/rulesets` ou em **Settings → Rules** do repositório.

**✔ Confira:** o ruleset está ativo na `main`, exige PR e lista os quatro checks.

**Se der errado:** o ruleset não exige os checks, ou a `main` aceita push direto → **não rode o `apply`** com `auto_deploy = true`. Avise o Henrique.

**Três avisos sobre o estado do Terraform, antes do primeiro `apply`** (ADR-0008, 01/12/2026):

- **O estado fica no bucket e guarda segredos em texto:** a senha do banco, as senhas do seed e, quando houver, as chaves da Brevo e da IA. O bucket cifra em repouso, mas quem tem a chave dele lê tudo. O plano salvo (`~/.helinho-infra/*.tfplan`) também guarda os segredos e é apagado depois do `apply`. Se algum deles vazar: [8.10](#810-se-o-estado-ou-um-plano-vazar).
- **O bucket tem lock:** um segundo `plan` ou `apply` enquanto outro roda falha com `Error acquiring the state lock`. Nunca use `-lock=false`. A primeira vez que o lock funcionar de verdade é conferida no [8.9](#89-onde-fica-o-estado-do-terraform).
- **O bucket não guarda versões antigas:** o backup cifrado do [5.7](#57-backup-cifrado-do-estado), depois de cada `apply`, é o histórico do estado.

Abra o painel da Railway em outra janela para acompanhar. O `apply` cria, nesta ordem: projeto → senha → serviço `Postgres` → variáveis do `Postgres` (reimplanta) → serviço `helinho-web` → domínio e variáveis do web (reimplanta).

```sh
terraform -chdir=infra/railway apply "$HOME/.helinho-infra/homologacao.tfplan"
```

**✔ Confira:** `Apply complete! Resources: 7 added, 0 changed, 0 destroyed.` e, em `Outputs`, `url_publica` e `url_api` com `https://<subdomínio>.up.railway.app`.

Apague o arquivo de plano, que contém os segredos:

```sh
rm "$HOME/.helinho-infra/homologacao.tfplan"
```

**Confira (handoff 107, nunca executado): o que você deve ver no painel durante o `apply`.**

| O que aparece | É esperado? | O que fazer |
|---|---|---|
| `Postgres` com um deploy **vermelho** e, logo depois, um **verde** | Sim. A imagem é conectada antes de as variáveis existirem; o primeiro deploy falha por falta de `POSTGRES_PASSWORD` e o segundo, disparado pelas variáveis, sobe | Nada |
| `Postgres` só com deploy vermelho depois de o `apply` terminar | Não | Abra os logs do deploy. Se a mensagem for de `POSTGRES_PASSWORD` ausente, confira a aba **Variables** (devem ser 9 variáveis) e faça **Redeploy** no menu de três pontos do deploy [F6] |
| `helinho-web` com um deploy que falhou no pre-deploy, sem connection string | Possível (ADR-0002 §16, item 1): conectar o repositório pode disparar um deploy antes de as variáveis existirem | Nada; siga para o [Passo 6](#passo-6--primeiro-deploy-e-conferências) |
| `helinho-web` sem nenhum deploy | Possível, mesmo com auto-deploy ligado: o gatilho só vale para o próximo push | Nada agora; o primeiro deploy é feito no [Passo 6](#passo-6--primeiro-deploy-e-conferências) |
| `helinho-web` com deploy marcado como ignorado (**Show Skipped** [F5]) | Não esperado com `auto_deploy = true` (o watch pattern fica vazio) | Confira o `terraform.tfvars` ([4.1](#41-criar-o-terraformtfvars)) e o `plan` |
| `helinho-web` já com deploy **verde** | Possível: a criação das variáveis reimplanta o serviço | Pule para o [6.3](#63-conferir-o-pre-deploy-migrate) |

### 5.5 Se o `apply` falhar no meio

O `apply` não é atômico: o que foi criado antes do erro **continua criado** e está no estado. Antes de qualquer coisa, veja o que o Terraform conhece:

```sh
terraform -chdir=infra/railway state list
```

Compare com o painel e ache a linha do seu erro:

| Sintoma | O que aconteceu | O que fazer |
|---|---|---|
| Erro ao criar `railway_service.web` citando o repositório ou o GitHub (o texto pode variar) | A Railway não enxerga o repositório ([Passo 3](#passo-3--github-app-da-railway-no-repositório)) | 1) Apague o `helinho-web` órfão, se existir (linha do serviço órfão, abaixo). 2) Refaça o Passo 3. 3) Repita `plan` e `apply`. **Plano B**, se a integração estiver certa e o erro persistir: crie um token de **conta** ("No workspace" em [2.5](#25-criar-o-token-de-workspace)), pegue o id do workspace (logo abaixo desta tabela), defina `workspace_id` no `terraform.tfvars`, repita, e ao final **apague esse token** e volte ao de workspace. O token de conta alcança também os seus projetos pessoais: é exceção, não rotina |
| `Unable to redeploy service after variable collection created` | As variáveis **já estão** na Railway; o provider tentou reimplantar um serviço que não tinha deploy anterior | No painel, serviço citado no erro → `Cmd+K` → **Deploy Latest Commit** (web) ou **Redeploy** do último deploy (`Postgres`). Depois repita `plan` e `apply` |
| `serviceManifest is not found` | O provider lê a região no manifesto do último deploy, e esse deploy não tem manifesto (foi ignorado, por exemplo) | Igual à linha de cima: faça existir um deploy de verdade e repita `plan` e `apply` |
| Erro em `railway_service_domain.web` dizendo que o subdomínio já existe | `helinho-homologacao` é único em toda a Railway e alguém já usa | Defina `subdominio` no `terraform.tfvars` ([4.1](#41-criar-o-terraformtfvars)) e repita `plan` e `apply` |
| Erro em `railway_project.this` pedindo workspace | O token enxerga mais de um workspace (acontece com token de conta) | Pegue o id do workspace (logo abaixo desta tabela) e defina `workspace_id` no `terraform.tfvars` |
| `Not Authorized`, `401` ou erro de autenticação no primeiro recurso | Token errado, apagado, de projeto, ou colado com espaço | Repita o [4.3](#43-exportar-os-segredos-sem-deixá-los-no-histórico). Nada foi criado |
| Um **serviço** existe no painel e **não** aparece no `state list` | **Serviço órfão** (limitação L8 do provider): ele só entra no estado no fim da criação | Siga "Apagar só o serviço órfão", abaixo. **Não repita o `apply` com o órfão presente** |
| O **projeto** `helinho-homologacao` existe no painel e o `state list` **não imprime nada** | O `apply` foi interrompido (queda de rede, `Ctrl+C`, terminal fechado) depois de criar o projeto e antes de gravar o estado | Siga "Projeto criado, mas fora do estado", abaixo. **Não repita o `apply`:** ele criaria um segundo projeto com o mesmo nome |

**Pegar o id do workspace** (só para o plano B com token de conta). O painel copia id de projeto, de serviço e de ambiente com `Cmd+K`, mas não o de workspace [F1]. A CLI mostra [F22]. Em um **terminal da CLI** (novo, sem `RAILWAY_TOKEN`; a preparação está no [8.4](#84-pg_dump-para-fora-da-plataforma)), depois de `brew install railway` e `railway login`:

```sh
railway whoami --json | jq -r '.workspaces[] | "\(.id)  \(.name)"'
```

**✔ Confira:** uma linha por workspace, com id e nome. Copie o id da linha do workspace da contratante para `workspace_id`, no `terraform.tfvars`. O id não é segredo, mas não vai para `ambientes.md`.

**Se der errado:** a lista vem vazia ou sem o workspace da contratante → você não é membro dele ([Passo 1](#passo-1--o-que-pedir-ao-igor)). Peça o id ao Igor (ele roda o mesmo comando).

**Apagar só o serviço órfão.** A opção fica nas configurações do **projeto**, na seção de perigo (**Danger**) [F4][F15]. **É a mesma página do botão `Delete Project`: você vai apagar um serviço, não o projeto.**

1. Confira o alvo antes de clicar: o projeto aberto é `helinho-homologacao`, e o serviço que você vai apagar é exatamente o que **falta** no `state list` (`helinho-web` ou `Postgres`).
2. Na seção de perigo, procure a opção de apagar **serviço** e escolha o órfão pelo nome. A documentação diz que serviços podem ser apagados nessa página, mas não dá o rótulo do botão (o nome pode variar) [F15]. **Não clique em `Delete Project`.**
3. No primeiro `apply` o órfão não tem dado nenhum. Em qualquer outro momento, **não apague o `Postgres` sem `pg_dump`** ([8.4](#84-pg_dump-para-fora-da-plataforma)).

**✔ Confira:** o serviço sumiu do painel, o projeto `helinho-homologacao` continua lá com os demais serviços, e o `state list` não mudou. Só então repita `plan` e `apply`.

**Se der errado:** repetir o `apply` com o órfão presente faz o provider tentar criar outro serviço com o mesmo nome: ou falha por nome repetido, ou deixa dois serviços iguais no projeto. Se já aconteceu, apague o que **não** está no estado (compare o id do serviço no painel, `Cmd+K`, com `servico_web_id` e `servico_postgres_id` de `terraform output ambientes`).

**Projeto criado, mas fora do estado.**

- **Primeiro `apply`, projeto recém-criado e sem dado:** apague o projeto no painel (configurações do projeto → aba **Danger** → **Delete Project** [F15]). Antes de clicar, confira que o nome é `helinho-homologacao`, que ele foi criado agora e que não há serviço com dado dentro dele. Confira que sumiu da lista de projetos e só então repita `plan` e `apply`.
- **Projeto que já tem dado:** não apague. Traga-o para o estado. O provider aceita importar o projeto pelo id [F2], que aparece nas configurações do projeto, aba **General** [F15]:

  ```sh
  terraform -chdir=infra/railway import 'module.ambiente["homologacao"].railway_project.this' <id do projeto>
  ```

  **Confira (nunca executado):** depois do `import`, rode `plan`. Ele deve querer criar só o que falta. Se quiser destruir ou substituir qualquer coisa, não aplique e abra uma Issue.

Regras para repetir:

- **Sempre** faça um `plan -out` novo; o arquivo de plano antigo não serve mais.
- O `plan` novo deve mostrar só o que **faltou** criar. Se ele quiser **destruir**, **substituir** ou **alterar** `railway_project` ou `railway_service.postgres`, pare ([8.1](#81-o-que-dispara-um-deploy-e-como-conferir) explica por quê).
- Faça o backup do estado ([5.7](#57-backup-cifrado-do-estado)) mesmo depois de um `apply` parcial.
- Na segunda falha igual, não tente uma terceira vez do mesmo jeito: guarde a mensagem de erro (sem segredo) e abra uma Issue.

### 5.6 Conferir o que foi criado

```sh
terraform -chdir=infra/railway output
```

**✔ Confira:** `url_publica` e `url_api` para `homologacao`, e em `ambientes` os ids do projeto, do ambiente e dos dois serviços. Nenhuma saída traz senha.

No painel, projeto `helinho-homologacao`, ambiente `homologacao`:

- **`Postgres`:** nas configurações de rede do serviço **não há** domínio público nem TCP proxy; o volume `postgres-dados` está montado em `/var/lib/postgresql/data`; a aba **Variables** tem 9 variáveis.
- **`helinho-web`:** origem `henriqueluza/universo-do-helinho`, branch `main`; **sem** watch path (com `auto_deploy = true`; um watch path `/.auto-deploy-desligado` quer dizer auto-deploy desligado); pre-deploy command `tini -- dotnet Helinho.Web.dll migrate`; healthcheck `/health/ready`; aba **Variables** com 17 variáveis.

**Se der errado:** o `Postgres` tem domínio público ou TCP proxy → alguém clicou no painel. Remova na hora e rode `terraform plan`; o banco só pode existir na rede privada.

### 5.7 Backup cifrado do estado

O estado guarda em texto a senha do banco e as senhas do seed e, depois das Sprints 3 e 4, as chaves da Brevo e do provedor de IA. O bucket não guarda versões ([8.9](#89-onde-fica-o-estado-do-terraform)), então este backup é o histórico do estado. Faça-o **depois de cada `apply`**, inclusive os que falharam no meio. O `state pull` lê o estado do bucket e o `age` cifra direto do pipe, sem arquivo em claro no disco:

```sh
terraform -chdir=infra/railway state pull | age -p -o "$HOME/.helinho-infra/tfstate-$(date +%Y%m%d-%H%M).age"
```

O `age` pede uma frase-senha duas vezes. Use uma frase própria, guardada no gerenciador de senhas (sugestão de entrada: "Helinho — frase do backup do estado").

```sh
ls -l ~/.helinho-infra/
```

**✔ Confira:** existe um arquivo `tfstate-<data>-<hora>.age` com tamanho maior que zero. Teste a volta, trocando `<arquivo>`:

```sh
age -d "$HOME/.helinho-infra/<arquivo>.age" | jq '.resources | length'
```

**✔ Confira:** pede a frase-senha e imprime `7` depois de um `apply` completo. Depois de um `apply` parcial imprime menos: o mesmo número de linhas do `terraform -chdir=infra/railway state list`.

Copie o arquivo `.age` para **fora da máquina** ([8.9](#89-onde-fica-o-estado-do-terraform)).

**Se der errado:** `age: command not found` → `brew install age`. Alternativa com `gpg`, se preferir: `terraform -chdir=infra/railway state pull | gpg --symmetric --cipher-algo AES256 -o <destino>.gpg`.

### 5.8 Ligar Wait for CI

Faça **logo depois do primeiro `apply`** (ADR-0002 §7.5). O provider não alcança esse botão: é clique no painel.

1. Painel → projeto `helinho-homologacao` → serviço `helinho-web` → **Settings**, na parte de origem e auto-deploy → ligue **Wait for CI** [F5]. **Confira:** o lugar exato e o nome do botão podem variar; se não achar, procure na documentação [F5] antes de improvisar.
2. Confira de novo a proteção da `main` no GitHub, a mesma do [5.4](#54-apply) (quem confirma é uma pessoa, o ADR-0002 §7.5 deixa isso a você): o ruleset `protect-main` deve exigir PR e os checks `validate`, `semgrep`, `gitleaks` e `pr-size` antes do merge. Em `gh api repos/henriqueluza/universo-do-helinho/rulesets` ou em **Settings → Rules** do repositório.

> **O que o Wait for CI espera** (docs da Railway, "Controlling GitHub Autodeploys" (https://docs.railway.com/guides/github-autodeploys), lidas em 01/12/2026): todas as check suites do GitHub Actions do commit, hoje `validate` (format, build e testes), `security` (gitleaks e semgrep) e qualquer outro workflow que rode em push. Workflow que falha pula o deploy; skipped ou neutral não bloqueia; cancelled só bloqueia se nenhum outro do commit passou; mais de duas horas sem terminar pula o deploy.
>
> **Confira no primeiro merge depois de ligar:** no painel, o deploy do commit aparece em `WAITING` enquanto os workflows rodam e só fica ativo depois de todos verdes (**Actions** do GitHub, filtro pelo commit). Se um workflow falhar, o deploy deve aparecer em **Show Skipped**. Anote o resultado no ADR-0002 §7.5.
>
> Histórico: em 22/11/2026 o Henrique aceitou publicar sem a Railway esperar build e testes. A Issue #225 (01/12/2026) fechou essa lacuna: o `validate` roda no commit que chega à `main`.

**Ligar não basta: aplique com Deploy Changes** (visto em 02/12/2026). O botão entra como mudança pendente: o topo do painel mostra **Apply 1 change** e o serviço ganha a etiqueta **Edited**. Em **Details** a mudança aparece como **Check Suites: `false` → `true`**. Clique em **Deploy Changes**; a Railway publica de novo o mesmo commit, e só então o Wait for CI vale. É configuração só de painel: o Terraform não a lê nem a desfaz.

**Se aparecer "Could not load branches"** na seção **Source**, com o aviso de aceitar as permissões novas do GitHub: confira em `https://github.com/settings/installations` se a Railway App tem pedido pendente e clique em **Retry** na Railway. Em 02/12/2026 o **Retry** resolveu sozinho.

**✔ Confira:** o botão fica ligado, a faixa **Apply 1 change** some, e o ruleset da `main` lista os quatro checks.

**Se der errado:** o ruleset não exige os checks, ou a `main` aceita push direto → **não deixe o auto-deploy ligado**: é a única barreira. Desligue-o ([Deixar a homologação parada](#deixar-a-homologação-parada-para-o-teste-do-jogo)) e avise o Henrique.

---

## Passo 6 — Primeiro deploy e conferências

Com `auto_deploy = true` (decisão D3, 22/11/2026), **todo push na `main` publica sozinho**. O primeiro deploy pode ter saído sozinho do `apply`; o [6.1](#61-ver-em-que-estado-o-helinho-web-ficou) mostra como saber.

> **Aviso:** cada merge na `main` vira deploy em homologação sem ninguém acompanhar; o Wait for CI segura o que falhar em build, testes ou segurança ([5.8](#58-ligar-wait-for-ci)). Se mesmo assim um commit quebrado for publicado, faça o rollback do [8.2](#82-rollback-para-o-deploy-anterior) (Rollback ou Redeploy do deploy anterior, pelo painel da Railway).

### 6.1 Ver em que estado o `helinho-web` ficou

Painel → projeto `helinho-homologacao` → serviço `helinho-web` → aba **Deployments**.

- Deploy **verde** (ativo) → pule para o [6.3](#63-conferir-o-pre-deploy-migrate).
- Deploy que falhou, ou nenhum deploy → siga para o 6.2.

### 6.2 Se não há deploy bom: Deploy Latest Commit

1. Com o serviço `helinho-web` aberto, aperte `Cmd+K`.
2. Escolha **Deploy Latest Commit**. A Railway implanta o último commit da branch conectada, `main` [F5][F6].
3. Acompanhe na aba **Deployments**: build da imagem (o `Dockerfile` da raiz) → pre-deploy → healthcheck → ativo. O primeiro build leva alguns minutos.

**✔ Confira:** o deploy termina **verde** e é o deploy ativo do serviço.

Este é o caminho usado no primeiro deploy, quando o deploy automático não aconteceu e para publicar de novo depois de um restore ou de uma rotação de senha ([8.5](#85-restore-do-banco), [8.7](#87-rotação-das-senhas)). O dia a dia é o [8.1](#81-o-que-dispara-um-deploy-e-como-conferir). Com `auto_deploy = false` a publicação é sempre manual por este comando (e o ADR-0002 §16, item 2, deixa em aberto se ele respeita o watch pattern: se o deploy aparecer como **ignorado** em **Show Skipped** [F5], o plano B é o botão **Disable** do auto-deploy nas configurações do serviço, que é estado só de painel e deve ser registrado em `ambientes.md`).

**Se der errado:**

- **Falha no build.** Abra o deploy → aba **Build Logs** [F9]. A imagem nunca foi construída em `linux/amd64` (só em `arm64`, handoff 94); se a falha for de arquitetura ou de pacote (`tini`), guarde o log e abra uma Issue. Nada do que este runbook faz conserta o `Dockerfile`.
- **Falha no pre-deploy.** Veja o 6.3.
- **Falha no healthcheck** (`Healthcheck failed`, depois de 120 s). Abra os logs do deploy. Causas prováveis: a rota `/health/ready` não existe no commit publicado (PR #104); o banco não está no ar (veja o `Postgres`); a aplicação não escuta na porta 8080 (a variável `PORT=8080` sumiu). **Confira (ADR-0002 §16, item 4):** não se sabe se a requisição do healthcheck traz `X-Forwarded-Proto`. A aplicação deixa `/health` fora do redirecionamento para HTTPS justamente por isso. Se o log mostrar resposta **307** para `/health/ready`, essa exceção não está valendo: abra uma Issue de `fix`.

### 6.3 Conferir o pre-deploy `migrate`

O pre-deploy roda `tini -- dotnet Helinho.Web.dll migrate` em um contêiner separado, na rede privada, com as variáveis do serviço e **sem volume** [F7]. Ele aplica as migrações e, como `Seed__Enabled=true`, roda o seed sintético. Se sair com código diferente de zero, o deploy não prossegue e a versão anterior continua no ar [F7].

1. Clique no deploy, na aba **Deployments**.
2. Abra os logs do deploy (**Deploy Logs**). A documentação não nomeia uma aba só do pre-deploy; a equipe da Railway diz que os logs do pre-deploy que falhou ficam nos logs do deploy [F8]. Se não achar ali, use **Observability**, no topo do projeto, que junta os logs do ambiente [F9].

**✔ Confira:** o deploy passou pela etapa de pre-deploy sem erro e ficou ativo. Nos logs pode haver linhas do EF Core sobre migrações aplicadas (o texto exato pode variar). A prova definitiva de que migração e seed rodaram é o login funcionar ([6.5](#65-login-no-painel) e [6.6](#66-post-apilogin-com-curl)).

**Ruído esperado:** a linha `Cannot load library libgssapi_krb5.so.2` no começo do log é só aviso do driver do PostgreSQL (handoff 94).

**Confira (ADR-0002 §16, item 3): o pre-deploy roda em shell ou em forma exec?** A documentação não diz [F7]. O comando foi escrito para funcionar nos dois casos (não usa expansão de shell, e a aplicação só procura a palavra `migrate` nos argumentos).

- Erro como `tini: not found`, `executable file not found` ou `No such file or directory` → a Railway não está resolvendo o `tini` pelo `PATH`. Troque, **por PR** em `infra/railway/modules/ambiente/main.tf`, o comando para `/usr/bin/tini -- dotnet Helinho.Web.dll migrate`. Não edite o pre-deploy no painel: o próximo `apply` desfaz.
- O pre-deploy **não termina** e estoura os 300 s → o comando não foi reconhecido e a aplicação subiu como servidor web dentro do pre-deploy. Guarde o log e abra uma Issue.

**Se der errado:**

- `Defina a variável de ambiente HELINHO_SEED_PASSWORD…` → a variável não chegou ao serviço; confira a aba **Variables** e o `terraform plan`.
- `A senha de HELINHO_SEED_PASSWORD está fora da política: de 8 a 64 caracteres.` (ou a de `HELINHO_SEED_STUDENT_PASSWORD`) → a senha do seed foi recusada pela política de senha; as senhas de 16 caracteres ou mais deste runbook já cumprem.
- Erro de conexão com o banco (`Failed to connect`, `password authentication failed`) → veja se o `Postgres` está com deploy verde e se `ConnectionStrings__Default` existe no web. A senha é resolvida pela Railway por referência; não a digite no painel.

### 6.4 `/health/ready`

No terminal do Terraform (ou em qualquer terminal com `terraform` e `jq`):

```sh
BASE=$(terraform -chdir=infra/railway output -json url_publica | jq -r .homologacao)
```

```sh
curl -sS -o /dev/null -w '%{http_code}\n' "$BASE/health/ready"
```

**✔ Confira:** imprime `200`. O corpo (`curl -sS "$BASE/health/ready"`) é `{"status":"ok"}`.

**Se der errado:**

| Resposta | Causa provável | O que fazer |
|---|---|---|
| `503`, corpo `{"status":"unavailable"}` | A aplicação está no ar e não alcança o banco | Veja o deploy do `Postgres`; depois, **Redeploy** do web |
| `404` | O commit publicado não tem a rota (PR #104) | Mergeie o PR (o merge publica sozinho) e repita a conferência |
| `502` ou página "Application failed to respond" | Não há deploy ativo, ou a aplicação não escuta em 8080 | Volte ao [6.1](#61-ver-em-que-estado-o-helinho-web-ficou) |
| `307` em laço (`curl: (47) Maximum redirects`) em outras rotas | `Proxy__TrustForwardedHeaders` não chegou ao serviço | Confira a aba **Variables** e o `terraform plan` |

O healthcheck da Railway só é consultado **durante o deploy**; depois que o deploy fica ativo ninguém monitora a rota [F10]. Monitoramento contínuo não existe nesta sprint.

### 6.5 Login no painel

1. Abra no navegador a URL que este comando imprime:

```sh
echo "$BASE/entrar"
```

2. Usuário: `master@helinho.example`. Senha: a do seed, do gerenciador de senhas.

**✔ Confira:** entra no painel, com menu lateral, nome, papel "master" e o Dashboard com dados sintéticos (2 unidades, 10 alunos). O endereço é `https://` e o navegador mostra o cadeado.

**Se der errado:**

- "Usuário ou senha inválidos" → o seed não rodou (volte ao [6.3](#63-conferir-o-pre-deploy-migrate)) ou a senha colada não é a certa: o painel usa `TF_VAR_seed_password`, o jogo usa `TF_VAR_seed_student_password`.
- A conta bloqueou por tentativas erradas → espere 15 minutos.
- Depois de um deploy novo você é deslogado → o commit publicado não persiste as chaves do Data Protection. É esperado enquanto a decisão D4 estiver aberta ou se ela for a opção D ([2.1](#21-conferir-que-a-main-tem-tudo)).

### 6.6 `POST /api/login` com `curl`

O jogo entra por matrícula, usuário ou e-mail no campo `username`. Use o aluno `2026001` (os alunos 03 e 08 estão com a aprovação do responsável pendente e respondem 403).

```sh
read -rs HELINHO_PASS && export HELINHO_PASS
```

Cole a senha do **aluno** (`TF_VAR_seed_student_password`) e aperte Enter. O comando abaixo monta o JSON com o `jq` (a senha tem símbolos e quebraria um JSON montado à mão) e mostra só o tamanho do token. A senha **não entra na linha de comando**: o `jq` a lê da variável de ambiente (`env.HELINHO_PASS`), então ela não aparece na lista de processos nem no histórico.

```sh
jq -n --arg l 2026001 '{username:$l,password:env.HELINHO_PASS}' | curl -sS -X POST "$BASE/api/login" -H 'Content-Type: application/json' --data-binary @- | jq '{user_id, expires_at, token_chars: (.token | length)}'
```

**✔ Confira:** um objeto com `user_id`, `expires_at` cerca de 8 horas à frente (em UTC) e `token_chars` maior que zero.

**Se der errado:**

| Resposta | Causa |
|---|---|
| `401` com `invalid_credentials` | Senha errada, ou o seed não rodou |
| `403` com `forbidden` | Aluno não aprovado (03 ou 08), ou login de administrador ou master: a API do jogo só aceita aluno |
| `429` | Mais de 10 tentativas por minuto do mesmo IP; espere um minuto |
| `jq: error` ou HTML no lugar de JSON | `$BASE` vazio ou errado; refaça o [6.4](#64-healthready) |

```sh
unset HELINHO_PASS
```

### 6.7 Conferir o comportamento atrás do proxy

Estes pontos nunca foram verificados em ambiente real (ADR-0002 §8, handoff 97).

```sh
curl -sS -D - -o /dev/null "$BASE/entrar" | grep -i -e '^HTTP' -e strict-transport-security -e set-cookie
```

**✔ Confira:** status `200`; `strict-transport-security: max-age=31536000`; e todo `set-cookie` traz o atributo `secure`.

Agora o limite de taxa do login, com um IP forjado diferente a cada chamada. O login `nao-existe` não é de ninguém, então nenhuma conta é bloqueada.

```sh
for i in $(seq 1 12); do curl -sS -o /dev/null -w '%{http_code} ' -X POST "$BASE/api/login" -H 'Content-Type: application/json' -H "X-Real-IP: 203.0.113.$i" -d '{"username":"nao-existe","password":"x"}'; done; echo
```

**✔ Confira:** as primeiras respostas são `401` e as últimas são `429` (o limite é de 10 por minuto por IP, e o login do 6.6 conta se foi feito no mesmo minuto). Isso prova que o `X-Real-IP` forjado **não decide** em qual balde a chamada cai: a borda da Railway o sobrescreveu.

**Se der errado:** doze `401` → o cabeçalho forjado chegou à aplicação, e o limite de taxa pode ser burlado. **Não ponha dado real nesse ambiente**, abra uma Issue com a label `security:sensitive` e avise o revisor de segurança. Homologação com dado sintético pode continuar.

O teste acima ainda **não prova que o limite é por cliente**: o resultado seria o mesmo se todas as chamadas do mundo caíssem em um balde só, o do IP do proxy. Para separar os dois casos, **em menos de um minuto** depois do laço (enquanto a sua rede ainda recebe `429`), troque de rede (o 4G do celular como roteador, por exemplo) e faça **uma** chamada:

```sh
curl -sS -o /dev/null -w '%{http_code}\n' -X POST "$BASE/api/login" -H 'Content-Type: application/json' -d '{"username":"nao-existe","password":"x"}'
```

**✔ Confira:** `401`. A outra rede tem o seu próprio balde: o limite é por IP de cliente.

**Se der errado:**

- `429` na outra rede → todos os clientes dividem o mesmo balde (a aplicação está vendo o IP do proxy, não o do cliente). Dez tentativas de qualquer pessoa bloqueiam o login de todo mundo por um minuto. Abra uma Issue com a label `security:sensitive`; homologação pode continuar.
- Você demorou mais de um minuto para trocar de rede → a janela zerou e o `401` não prova nada. Repita o laço e a troca.

### 6.8 No primeiro merge na `main`: o deploy saiu sozinho?

Só dá para conferir depois do próximo merge na `main` (ADR-0002 §7.5 e §16, item 1).

1. Mergeie um PR qualquer, já revisado.
2. Painel → `helinho-web` → aba **Deployments**: um deploy novo deve aparecer sozinho, com o título do commit.

**✔ Confira:** o deploy novo passa por build, pre-deploy e healthcheck e fica ativo; repita o [6.4](#64-healthready).

**Se der errado:** o push não gerou deploy → confira, em **Show Skipped** [F5], se ele foi marcado como ignorado. Se foi, o watch pattern ainda é o de "desligado": reveja o `auto_deploy = true` ([4.1](#41-criar-o-terraformtfvars)) e rode `terraform plan`. Se nem aparece como ignorado, confira a GitHub App ([Passo 3](#passo-3--github-app-da-railway-no-repositório)) e o botão **Wait for CI** ([5.8](#58-ligar-wait-for-ci)) e abra uma Issue.

---

## Passo 7 — URL para o desenvolvedor Unity e registro do ambiente

### 7.1 Pegar a URL base da API

```sh
terraform -chdir=infra/railway output -json url_api | jq -r .homologacao
```

**✔ Confira:** imprime `https://<subdomínio>.up.railway.app/api`, **já com `/api`** e sem barra no fim. É essa a URL base do jogo: `POST <url>/login`, `GET <url>/profile` e as demais rotas de `docs/context/rotas-api.md`.

### 7.2 Preencher `docs/operations/ambientes.md`

Abra o arquivo e preencha os campos marcados com `<a preencher>`: URL do painel, URL da API, data do `apply`, plano da conta e o estado do auto-deploy (ligado, ou o plano B do botão **Disable**, se foi usado). **Não escreva senha, token nem id de workspace** nesse arquivo. Commit em PR `docs` próprio.

**✔ Confira:** `git diff docs/operations/ambientes.md` mostra só URL, datas e texto; nenhuma senha.

### 7.3 Passar a credencial ao desenvolvedor Unity

- **URL base:** a do 7.1.
- **Login de teste:** matrícula `2026001` (ou `2026002`, `2026004`…; evite `2026003` e `2026008`, que respondem 403 de propósito).
- **Senha:** a do **aluno** (`TF_VAR_seed_student_password`), nunca a do master, enviada por **item compartilhado do gerenciador de senhas** ou outro canal cifrado combinado. Nunca por e-mail, chat aberto, Issue ou PR.

**Atenção:** a senha do aluno não abre o painel; nunca entregue a do `master` (`TF_VAR_seed_password`). Se alguém que recebeu a senha deixar o projeto, troque-a ([8.7](#87-rotação-das-senhas)).

**✔ Confira:** o desenvolvedor Unity confirma um `POST /login` com resposta 200 a partir da máquina dele.

---

## Passo 8 — Operação

### 8.1 O que dispara um deploy e como conferir

Com `auto_deploy = true` (D3, decisão do Henrique em 22/11/2026), a publicação é automática. Disparam um deploy do `helinho-web`:

- **Merge (push) na `main`.** Qualquer commit, inclusive só de documentação: o watch pattern está vazio, então nada é filtrado.
- **`terraform apply` com mudança** no serviço ou nas variáveis dele (veja o primeiro item abaixo).
- **Ação manual no painel:** **Deploy Latest Commit** ou **Redeploy** [F6].

O que acontece em cada deploy: build da imagem (`Dockerfile` da raiz) → **pre-deploy `migrate`** (aplica as migrações pendentes e, com `Seed__Enabled=true`, roda o seed sintético, em contêiner separado e sem volume [F7]) → healthcheck em `/health/ready` → deploy ativo. Se o `migrate` sair com código diferente de zero ou o healthcheck falhar, o deploy não prossegue e **a versão anterior continua no ar** [F7]. Por isso toda migração precisa ser compatível com a versão anterior (expand/contract): ela já rodou quando o healthcheck falha, e o rollback não a desfaz.

> **Aviso:** antes do deploy há duas barreiras: a proteção da `main` (checks do PR) e o Wait for CI, que espera `validate` e `security` no commit mesclado ([5.8](#58-ligar-wait-for-ci); Issue #225).

Como ver o resultado, depois de cada merge:

1. Painel → `helinho-web` → aba **Deployments**: o deploy novo aparece sozinho. Acompanhe até **verde** (ativo) ou falha.
2. Repita as conferências [6.3](#63-conferir-o-pre-deploy-migrate) e [6.4](#64-healthready).
3. Se ficou **vermelho**, a versão anterior segue ativa; corrija por PR. Se ficou verde mas **quebrado** (por exemplo `/health/ready` ok e o painel com erro), faça o rollback do [8.2](#82-rollback-para-o-deploy-anterior).

Como desligar o auto-deploy: [Deixar a homologação parada](#deixar-a-homologação-parada-para-o-teste-do-jogo). O caminho de **publicação manual** (**Deploy Latest Commit**, `Cmd+K`) é o usado com `auto_deploy = false`, o padrão da variável e o previsto para produção.

Quatro coisas para lembrar sobre o `terraform apply`:

- **Todo `terraform apply` com mudança é um deploy** do serviço alterado: o provider reimplanta quando muda o serviço ou as variáveis dele. O do `Postgres` tem indisponibilidade curta, porque serviço com volume não troca de versão sem parar [F12]. Rode `apply` em horário combinado.
- Mudou algo no painel à mão? O Terraform não sabe. Rode `terraform plan` e traga a mudança para o código, ou desfaça no painel.
- Em qualquer `plan`: **nunca** aceite `destroy` ou `replace` em `railway_project.this` ou `railway_service.postgres`. O `prevent_destroy` do `Postgres` faz o `plan` falhar em vez de apagar o banco; se falhar por isso, pare e entenda por quê (mudar `workspace_id`, o nome do ambiente ou o `project_id` recria tudo).
- **O `prevent_destroy` não protege o volume.** No provider 0.6.3, remover (ou trocar) o bloco `volume` do serviço `Postgres` aparece no `plan` como **alteração no lugar** (`~ update in-place`), não como destruição, e **apaga o volume com os dados**. Por isso, em todo `plan`, confira que `railway_service.postgres` **não aparece como alterado**. Se a alteração for intencional (trocar `postgres_imagem`, por exemplo), faça antes um `pg_dump` ([8.4](#84-pg_dump-para-fora-da-plataforma)) e um backup de volume ([8.3](#83-backup-de-volume-da-railway)), e leia linha por linha o que muda dentro de `volume`: se o bloco `volume` aparecer no diff, **não aplique**.

### 8.2 Rollback para o deploy anterior

**Quando usar:** um commit quebrado foi publicado (o auto-deploy publica sem testar, [5.8](#58-ligar-wait-for-ci)). O passo mais rápido é **redeploy do deploy anterior pelo painel da Railway**, abaixo. Depois, corrija por PR (reverter o commit é um PR comum); o merge desse PR publica de novo. **Confira:** a documentação não diz se o Rollback pausa o auto-deploy; o próximo merge publica de qualquer forma, então não mergeie nada enquanto o rollback valer.

1. Painel → `helinho-web` → aba **Deployments**.
2. No deploy anterior que estava bom, clique nos **três pontos** no fim da linha → **Rollback** → confirme [F6].

**✔ Confira:** o deploy escolhido volta a ser o ativo e `curl` em `/health/ready` responde 200.

O que o rollback faz e não faz:

- Restaura a **imagem** e as **variáveis** daquele deploy [F6].
- **Não desfaz migração.** O banco fica no esquema novo. Por isso toda migração precisa ser compatível com a versão anterior (expand/contract).
- Só existe enquanto a imagem está guardada: **72 horas no Hobby, 120 no Pro** depois de o deploy ser removido [F17]. Passado o prazo a opção **Rollback** some [F6]; resta **Redeploy**, no mesmo menu, que reconstrói a partir do código [F6].
- Como as variáveis voltam ao valor antigo, o Terraform pode ver diferença: rode `terraform plan` depois e decida se reaplica.

**Se der errado:** a versão antiga não sobe por causa do esquema novo → o caminho é para a frente: corrija por PR e publique (o merge dispara o deploy, [8.1](#81-o-que-dispara-um-deploy-e-como-conferir)). Se os dados estiverem estragados, restaure o banco ([8.5](#85-restore-do-banco)).

### 8.3 Backup de volume da Railway

É o backup rápido, dentro da plataforma. Serve antes de migração arriscada e antes de rotação de senha.

Para voltar a um instante (e não a um dia inteiro), o PITR, depois de ligado, está em [`banco-runbook.md`](banco-runbook.md#parte-1--pitr) (Parte 1).

1. Painel → serviço `Postgres` → aba **Backups** [F11].
2. Crie um backup manual. A documentação diz que o backup manual existe, mas não dá o nome do botão (o nome pode variar) [F11].

**✔ Confira:** o backup aparece na lista da aba **Backups**, com a data e a hora de agora.

**Confira (não confirmado):** a documentação não diz em quais planos a aba **Backups** existe [F11][F17]. **Se ela não aparecer no seu plano**, o `pg_dump` do [8.4](#84-pg_dump-para-fora-da-plataforma) deixa de ser o segundo nível e passa a ser a **salvaguarda obrigatória**: faça-o em todo lugar onde este runbook pede "backup de volume" ([8.5](#85-restore-do-banco) e [8.7](#87-rotação-das-senhas)), e o caminho A do restore não existe para você.

Limites, todos da documentação [F11]:

- Só restaura **no mesmo projeto e ambiente**. Não protege contra apagar o projeto.
- Backup manual é limitado a 50% do tamanho total do volume.
- Apagar o conteúdo do volume ("wipe") apaga **todos** os backups dele.
- É incremental e cobrado como volume.
- A agenda (diária, semanal, mensal) é um clique nessa mesma aba ([Passo 9](#passo-9--o-que-fica-para-depois)).

### 8.4 `pg_dump` para fora da plataforma

Em produção, a rotina semanal, o destino, a retenção e o ensaio estão em [`banco-runbook.md`](banco-runbook.md#parte-2--cópia-externa-semanal-pg_dump) (Parte 2); esta seção é a base dela.

É o backup que sobrevive à perda do projeto e à perda do volume. **Faça um antes de qualquer `apply` cujo plano toque o serviço `Postgres`** ([8.1](#81-o-que-dispara-um-deploy-e-como-conferir)), antes de rotação de senha e antes de destruir. O banco não tem domínio público nem TCP proxy, então a conexão passa por um **túnel SSH** até o contêiner do `Postgres`.

**Caminho escolhido:** `ssh` nativo com redirecionamento de porta, que a documentação da Railway descreve [F13]. A conexão é aberta de dentro do contêiner, e o redirecionamento só alcança o próprio contêiner e a rede privada do projeto [F13].

**Por que não `railway connect Postgres --tunnel-only`:** o ADR-0002 §11 já descarta esse comando neste desenho, pelos mesmos motivos. O código da CLI lê as credenciais da variável `DATABASE_URL` (ou `DATABASE_PUBLIC_URL`) do serviço [F14], e o Terraform deste repositório define `PGHOST`, `PGPORT`, `PGUSER`, `PGPASSWORD` e `PGDATABASE`, **não** `DATABASE_URL`: o comando falharia por variável ausente. Além disso, ele imprime a senha do banco no terminal [F14].

**Por que não um TCP proxy temporário:** expõe o banco à internet e cobra tráfego de saída (ADR-0002 §14). Não crie, nem "só por cinco minutos".

**Riscos do túnel:** quem tem chave SSH registrada e acesso ao workspace vira administrador do banco; a porta local fica aberta na sua máquina enquanto o túnel existir (só em `127.0.0.1`); o arquivo de dump contém hashes de senha e, se a decisão D4 for a opção A, as chaves do Data Protection. Feche o túnel ao terminar e cifre o dump.

#### Preparar (uma vez)

Em um **terminal da CLI** (novo, sem `RAILWAY_TOKEN`):

```sh
echo "${RAILWAY_TOKEN:+RAILWAY_TOKEN esta definida: feche este terminal}"
```

**✔ Confira:** não imprime nada.

```sh
brew install railway libpq
```

```sh
railway login
```

**✔ Confira:** o navegador abre, você autoriza, e `railway whoami` mostra o seu usuário [F3].

```sh
"$(brew --prefix libpq)/bin/pg_dump" --version
```

**✔ Confira:** `pg_dump (PostgreSQL) 17.x` ou maior. O cliente não pode ser mais antigo que o servidor (17).

Registre a sua chave SSH pública na Railway (escolha uma das chaves de `~/.ssh` quando a CLI perguntar) [F13]:

```sh
railway ssh keys add
```

**✔ Confira:** `railway ssh keys` lista a chave.

**Se der errado:** você não tem chave em `~/.ssh` → crie uma com `ssh-keygen -t ed25519` e repita.

#### Abrir o túnel

1. Painel → projeto **`helinho-homologacao`** (confira o nome no topo da página) → serviço `Postgres` → `Cmd+K` → **Copy Service Instance ID**. Atenção: **Copy Service ID** é outro valor e **não** serve como destino de SSH [F13].
2. No terminal da CLI, guarde o id (não é segredo):

```sh
read -r INSTANCIA
```

3. Abra o túnel. A porta local 5433 passa a apontar para a 5432 de dentro do contêiner do `Postgres`:

```sh
ssh -N -L 5433:127.0.0.1:5432 "$INSTANCIA@ssh.railway.com"
```

**✔ Confira:** o comando **fica parado**, sem mensagem de erro. É o túnel aberto; deixe esse terminal assim.

**Se der errado:**

- `Permission denied (publickey)` → a chave não está registrada (`railway ssh keys`) ou o `ssh` está oferecendo outra chave; acrescente `-i ~/.ssh/<sua-chave>`.
- Erro dizendo que o destino não existe → você copiou o Service ID no lugar do Service **Instance** ID.
- **Confira (não executado):** se o `ssh` recusar o redirecionamento de porta, use o plano B no fim desta seção.

#### Conferir que o túnel aponta para a homologação

Todo comando deste runbook que **apaga ou sobrescreve dados** pelo túnel ([8.5](#85-restore-do-banco), caminho B, e [8.7](#87-rotação-das-senhas)) começa por esta conferência. Em **outro** terminal (também sem `RAILWAY_TOKEN`), com o túnel aberto:

```sh
"$(brew --prefix libpq)/bin/psql" -h 127.0.0.1 -p 5433 -U helinho -d helinho -Atc "select current_database(), count(*) filter (where \"Email\" not like '%@helinho.example') from \"AspNetUsers\""
```

**✔ Confira:** imprime `helinho|0`: o banco é o `helinho` e **nenhum** usuário tem e-mail fora do domínio sintético `helinho.example`.

**Se der errado:**

- O número depois da barra **não é `0`** → há usuário que o seed não criou. Ou este não é o banco de homologação, ou alguém cadastrou contas pelo painel. **Pare:** não rode nada destrutivo antes de entender de onde vêm essas contas.
- `relation "AspNetUsers" does not exist` → o banco está vazio (o `migrate` nunca rodou nele). Para um restore isso é esperado; confira no painel que o Service Instance ID veio do `Postgres` do projeto `helinho-homologacao`.
- Pede senha → veja a nota sobre senha, logo abaixo.

Para o `pg_dump`, que só lê, a conferência é opcional.

#### Fazer o dump

No mesmo terminal da conferência (sem `RAILWAY_TOKEN`). O `umask 077` faz todo arquivo criado neste terminal nascer legível só por você:

```sh
umask 077
```

```sh
DUMP="$HOME/.helinho-infra/helinho-homologacao-$(date +%Y%m%d-%H%M).dump"
```

```sh
"$(brew --prefix libpq)/bin/pg_dump" -h 127.0.0.1 -p 5433 -U helinho -d helinho -Fc -f "$DUMP"
```

**Confira:** a imagem oficial do PostgreSQL costuma aceitar conexão local sem senha, então o comando pode nem pedir. **Se pedir senha:** painel → `Postgres` → aba **Variables** → `PGPASSWORD` (o gesto para revelar o valor pode variar [F21]); copie e cole no prompt do `pg_dump`. Não ponha a senha na linha de comando.

```sh
"$(brew --prefix libpq)/bin/pg_restore" --list "$DUMP" | grep -c 'TABLE DATA'
```

**✔ Confira:** imprime um número maior que zero (uma linha por tabela com dados; as do Identity e `__EFMigrationsHistory` estão entre elas). **Anote o número.** `0` ou erro de formato = dump inválido; repita.

Feche o túnel com `Ctrl+C` no primeiro terminal. Cifre o dump:

```sh
age -p -o "$DUMP.age" "$DUMP"
```

**Antes de apagar o original**, prove que o arquivo cifrado existe e abre com a frase que você digitou:

```sh
age -d "$DUMP.age" | "$(brew --prefix libpq)/bin/pg_restore" --list | grep -c 'TABLE DATA'
```

**✔ Confira:** pede a frase-senha e imprime **o mesmo número** de antes.

**Se der errado:** o `age -p` reclamou que as duas frases não conferem, o arquivo `.age` não existe, ou a conferência não imprime o mesmo número → **não apague o dump.** Apague o `.age` defeituoso (`rm "$DUMP.age"`) e cifre de novo.

Só depois da conferência:

```sh
rm "$DUMP"
```

Guarde o `.age` fora da máquina, junto do backup do estado ([8.9](#89-onde-fica-o-estado-do-terraform)).

#### Plano B: dump dentro do contêiner e cópia por `scp`

Use só se o túnel não abrir. Os comandos usam recursos documentados [F13]. Troque `<id do projeto>` pelo `projeto_id` de `terraform output ambientes`.

O terminal em que você leu `INSTANCIA` era o do túnel, que falhou ou foi fechado. **Neste terminal, leia de novo** (cole o Service Instance ID do `Postgres`):

```sh
read -r INSTANCIA
```

```sh
umask 077
```

```sh
DUMP="$HOME/.helinho-infra/helinho-homologacao-$(date +%Y%m%d-%H%M).dump"
```

1. Gere o dump dentro do contêiner:

```sh
railway ssh --project <id do projeto> --environment homologacao --service Postgres -- pg_dump -U helinho -d helinho -Fc -f /tmp/helinho.dump
```

2. Copie para a sua máquina:

```sh
scp "$INSTANCIA@ssh.railway.com:/tmp/helinho.dump" "$DUMP"
```

3. Apague o dump do contêiner. **Rode este comando mesmo se o `scp` falhar:** o dump em claro não pode ficar no contêiner.

```sh
railway ssh --project <id do projeto> --environment homologacao --service Postgres -- rm -f /tmp/helinho.dump
```

```sh
railway ssh --project <id do projeto> --environment homologacao --service Postgres -- ls /tmp/helinho.dump
```

**✔ Confira:** o último comando responde `No such file or directory`.

4. Daqui em diante é igual ao caminho normal: `pg_restore --list "$DUMP"`, `age -p`, a conferência do arquivo cifrado e só então o `rm "$DUMP"`.

### 8.5 Restore do banco

Em produção, depois de qualquer restauração, refaça as exclusões de alunos feitas depois da data da cópia ([`banco-runbook.md`](banco-runbook.md#parte-3--refazer-as-exclusões-lgpd), Parte 3).

Dois caminhos. Antes de qualquer um, faça um backup de volume do estado atual ([8.3](#83-backup-de-volume-da-railway)) ou, se a aba **Backups** não existir no seu plano, um `pg_dump` ([8.4](#84-pg_dump-para-fora-da-plataforma)), para poder voltar atrás. Nos dois, confira no painel que o projeto aberto é o **`helinho-homologacao`** antes de restaurar.

#### A. Restaurar um backup de volume (mesmo projeto e ambiente)

1. Painel → `Postgres` → aba **Backups** → ache o backup pela data → **Restore** [F11].
2. A Railway prepara a mudança como alteração pendente: clique em **Details**, no topo do projeto, para revisar, e em **Deploy** para concluir [F11][F20].
3. O serviço é reimplantado com um **volume novo** montado no mesmo caminho; o volume antigo continua existindo, desmontado [F11].

**✔ Confira:** o `Postgres` volta com deploy verde; faça **Redeploy** do `helinho-web` e repita [6.4](#64-healthready) e [6.5](#65-login-no-painel).

**Confira (não confirmado): o Terraform depois do restore.** O volume novo recebe como nome a data do backup, e o código declara o volume `postgres-dados` [F11]. Rode `terraform plan` **sem aplicar**. Se ele mostrar **qualquer** mudança em `railway_service.postgres`, inclusive só o nome do volume, **não aplique**: alteração no bloco `volume` pode apagar o volume restaurado ([8.1](#81-o-que-dispara-um-deploy-e-como-conferir)). Guarde a saída e abra uma Issue para alinhar o código ao que está na Railway.

#### B. `pg_restore` de um dump (qualquer banco vazio ou o próprio)

O `--clean` **apaga os objetos existentes** antes de recriá-los. Entre o passo 1 e o passo 7 o painel e a API ficam fora do ar.

1. **Tire o `helinho-web` do ar primeiro:** painel → `helinho-web` → aba **Deployments** → três pontos do deploy ativo → **Remove** [F6]. Com a aplicação conectada, o `pg_restore --clean` tende a ficar **parado**, esperando as travas das tabelas em uso, em vez de dar erro.

**✔ Confira:** o serviço `helinho-web` fica sem deploy ativo e `curl` em `/health/ready` deixa de responder `200`.

2. Decifre o dump (o `umask 077` deixa o arquivo decifrado legível só por você):

```sh
umask 077
```

```sh
age -d -o "$HOME/.helinho-infra/<arquivo>.dump" "$HOME/.helinho-infra/<arquivo>.dump.age"
```

3. Abra o túnel como no [8.4](#84-pg_dump-para-fora-da-plataforma), conferindo no painel que o Service Instance ID é o do `Postgres` do projeto **`helinho-homologacao`**.
4. **Confira o alvo** com o comando de "Conferir que o túnel aponta para a homologação" ([8.4](#84-pg_dump-para-fora-da-plataforma)). Só siga com `helinho|0` (ou com o banco vazio, se o restore é em banco novo).
5. Restaure por cima:

```sh
"$(brew --prefix libpq)/bin/pg_restore" -h 127.0.0.1 -p 5433 -U helinho -d helinho --clean --if-exists --no-owner "$HOME/.helinho-infra/<arquivo>.dump"
```

**✔ Confira:** o `pg_restore` termina sozinho, sem linhas `error:`.

6. Feche o túnel. Confira que o cifrado continua lá e apague o dump decifrado:

```sh
ls -l "$HOME/.helinho-infra/<arquivo>.dump.age"
```

```sh
rm "$HOME/.helinho-infra/<arquivo>.dump"
```

7. Publique de novo: `helinho-web` → `Cmd+K` → **Deploy Latest Commit**.

**✔ Confira:** deploy verde; `/health/ready` responde `200` ([6.4](#64-healthready)); login no painel funciona ([6.5](#65-login-no-painel)).

**Se der errado:**

- O `pg_restore` fica parado → ainda há conexão da aplicação: confira que o deploy do `helinho-web` foi mesmo removido, interrompa com `Ctrl+C` e repita o passo 5.
- O dump é **mais antigo** que o código publicado → o banco fica no esquema do dump, e o `migrate` do deploy do passo 7 traz o esquema para a frente.

Homologação só tem dado sintético: se o restore complicar, destruir e recriar ([8.8](#88-destruir-o-ambiente)) é um caminho legítimo.

### 8.6 Rotação do token da Railway

Quando: suspeita de vazamento (o valor apareceu em tela compartilhada, histórico, log ou chat), troca de máquina, saída de alguém com acesso, e antes de ligar produção.

1. Crie um token novo, como no [2.5](#25-criar-o-token-de-workspace).
2. No terminal do Terraform:

```sh
read -rs RAILWAY_TOKEN && export RAILWAY_TOKEN
```

3. Prove que o token novo funciona:

```sh
terraform -chdir=infra/railway plan
```

**✔ Confira:** `No changes. Your infrastructure matches the configuration.`

4. Em `https://railway.com/account/tokens`, **apague o token antigo** (o nome do botão pode variar) [F1].
5. Atualize a entrada do gerenciador de senhas.

**Se der errado:** o `plan` falha com erro de autenticação → o token novo é de outro workspace ou de projeto; **não apague o antigo** antes de o `plan` passar.

### 8.7 Rotação das senhas

#### Senhas do seed (usuários sintéticos)

**Fato conferido no código** (`PeopleSeeder.EnsureUserAsync`): o seed **não regrava** a senha de usuário que já existe. Trocar `TF_VAR_seed_password` ou `TF_VAR_seed_student_password` e reimplantar muda só a variável; os usuários continuam com a senha antiga. Para a senha nova valer, os usuários precisam ser recriados, e o jeito simples em homologação é zerar o banco:

1. Gere a senha nova no gerenciador ([4.2](#42-gerar-as-senhas-do-seed)).
2. No terminal do Terraform, exporte a nova (`read -rs TF_VAR_seed_password && export TF_VAR_seed_password`), rode `plan` (esperado: 1 mudança, em `railway_variable_collection.web`) e `apply`. O `apply` reimplanta o web.
3. Faça um backup de volume ([8.3](#83-backup-de-volume-da-railway)) ou, se a aba não existir no seu plano, um `pg_dump` ([8.4](#84-pg_dump-para-fora-da-plataforma)).
4. Abra o túnel do [8.4](#84-pg_dump-para-fora-da-plataforma), conferindo no painel que o Service Instance ID é o do `Postgres` do projeto **`helinho-homologacao`**, e **confira o alvo** com o comando de "Conferir que o túnel aponta para a homologação". Só siga com `helinho|0`.
5. Zere o esquema. **Isso apaga todos os dados do banco em que o túnel está ligado, sem pedir confirmação:**

```sh
"$(brew --prefix libpq)/bin/psql" -h 127.0.0.1 -p 5433 -U helinho -d helinho -c 'DROP SCHEMA public CASCADE; CREATE SCHEMA public;'
```

6. Feche o túnel e faça **Deploy Latest Commit** no `helinho-web`: o `migrate` recria as tabelas e o seed recria os usuários com a senha nova.
7. Repita [6.5](#65-login-no-painel) e [6.6](#66-post-apilogin-com-curl) com a senha nova; repasse-a a quem usa ([7.3](#73-passar-a-credencial-ao-desenvolvedor-unity)); faça o backup do estado ([5.7](#57-backup-cifrado-do-estado)).

**✔ Confira:** a senha antiga responde `401` e a nova entra.

Isso só é aceitável porque o dado é sintético. Nunca faça em ambiente com dado real.

#### Senha do banco

A senha é gerada pelo Terraform. Trocar tem uma armadilha: a imagem oficial do PostgreSQL só lê `POSTGRES_PASSWORD` **na criação do volume**. Mudar a variável não muda a senha do usuário que já existe. **Este procedimento nunca foi executado**; ele tem alguns minutos de indisponibilidade.

1. Backup de volume ([8.3](#83-backup-de-volume-da-railway)) e `pg_dump` ([8.4](#84-pg_dump-para-fora-da-plataforma)).
2. Gere a senha nova no Terraform:

```sh
terraform -chdir=infra/railway plan -replace='module.ambiente["homologacao"].random_password.postgres' -out="$HOME/.helinho-infra/rotacao.tfplan"
```

**✔ Confira:** o plano substitui `random_password.postgres` e altera `railway_variable_collection.postgres`. `railway_service.postgres` e `railway_project.this` **não aparecem** no plano, nem como alteração, e todos os endereços começam por `module.ambiente["homologacao"]`. O `apply` do passo 3 usa esse plano salvo e **não pede confirmação**.

3. Aplique (`terraform -chdir=infra/railway apply "$HOME/.helinho-infra/rotacao.tfplan"`) e apague o arquivo de plano. O `Postgres` reinicia, mas a senha **de dentro do banco continua a antiga**. Um deploy novo do web falharia agora, no pre-deploy, porque já receberia a senha nova.

   **Confira (não confirmado):** o esperado é que o web que está no ar siga funcionando com a senha antiga, porque o Terraform não muda nenhuma variável **dele** (a connection string só faz referência à do `Postgres`). Não se sabe se a Railway reimplanta o web sozinha quando muda uma variável referenciada. Olhe a aba **Deployments** do `helinho-web`: se aparecer um deploy novo que **falhou no pre-deploy**, é esse caso; a versão anterior continua no ar [F7] e o procedimento segue igual, a partir do passo 4. Se o web cair, siga também: ele volta no passo 6.
4. Leia a senha nova no painel (`Postgres` → **Variables** → `POSTGRES_PASSWORD`) e copie.
5. Abra o túnel do [8.4](#84-pg_dump-para-fora-da-plataforma), conferindo no painel que o Service Instance ID é o do `Postgres` do projeto **`helinho-homologacao`**. Confira o alvo com o comando de "Conferir que o túnel aponta para a homologação" (só siga com `helinho|0`) e troque a senha dentro do banco. O `\password` pede a senha duas vezes sem mostrar na tela:

```sh
"$(brew --prefix libpq)/bin/psql" -h 127.0.0.1 -p 5433 -U helinho -d helinho -c '\password helinho'
```

6. Feche o túnel e faça **Deploy Latest Commit** no `helinho-web`. Entre o passo 5 e o fim deste deploy, o painel e a API ficam fora do ar.
7. Repita [6.4](#64-healthready) e [6.5](#65-login-no-painel); faça o backup do estado ([5.7](#57-backup-cifrado-do-estado)).

**Se der errado**, ou se você preferir não arriscar: em homologação, destruir e recriar o ambiente ([8.8](#88-destruir-o-ambiente)) gera senha nova do banco sem armadilha.

### 8.8 Destruir o ambiente

Destruir apaga o banco e o volume. Antes: `pg_dump` ([8.4](#84-pg_dump-para-fora-da-plataforma)) se algum dado importar, e backup do estado ([5.7](#57-backup-cifrado-do-estado)).

O banco também pode ser apagado **sem** você pedir uma destruição: uma alteração no bloco `volume` do serviço `Postgres` apaga o volume, e o `prevent_destroy` não impede ([8.1](#81-o-que-dispara-um-deploy-e-como-conferir)).

**Só quer parar de gastar por umas semanas?** Não destrua: remova o deploy dos dois serviços (três pontos do deploy → **Remove** [F6]). Sem deploy ativo, só o volume é cobrado (`docs/operations/custos.md`). Para voltar, publique de novo.

#### Antes de qualquer um dos dois caminhos: conferir o alvo

Os dois caminhos apagam **tudo o que está no estado**, sem volta. No terminal do Terraform:

```sh
terraform -chdir=infra/railway output -json ambientes | jq -c 'keys'
```

**✔ Confira:** imprime exatamente `["homologacao"]`.

```sh
terraform -chdir=infra/railway state list
```

**✔ Confira:** sete linhas, **todas** começando por `module.ambiente["homologacao"]`.

**Se der errado:** aparece `producao`, ou qualquer endereço fora de `module.ambiente["homologacao"]` → **pare.** Este procedimento destruiria também o que não é homologação; ele só vale para um estado que contém apenas a homologação.

Confira também que o backup cifrado do estado de **agora** existe e abre ([5.7](#57-backup-cifrado-do-estado)): depois da destruição ele é a única cópia das senhas e dos ids antigos.

#### A. Pelo Terraform (preferido: o estado fica coerente)

O serviço `Postgres` tem `prevent_destroy`. Destruir de propósito exige tirar essa proteção. Isso é feito em um **commit, numa branch local que nunca vai para a `main` nem para o GitHub**: com a mudança commitada, o `git switch main` do passo 6 devolve o `prevent_destroy` sem deixar nada pendente, e a remoção não fica esquecida como edição solta no arquivo.

1. Comece na `main`, sem nada pendente, e crie a branch:

```sh
git status --short
```

**✔ Confira:** não imprime nada.

```sh
git switch -c chore/destruir-homologacao
```

2. Em `infra/railway/modules/ambiente/main.tf`, apague o bloco `lifecycle { prevent_destroy = true }` do recurso `railway_service.postgres` (as três linhas) e faça o commit:

```sh
git commit -am "chore(infra): remove prevent_destroy para destruir a homologação"
```

```sh
grep -c prevent_destroy infra/railway/modules/ambiente/main.tf
```

**✔ Confira:** imprime `0`. **Não faça `git push` dessa branch.**

3. Planeje a destruição:

```sh
terraform -chdir=infra/railway plan -destroy -out="$HOME/.helinho-infra/destruir.tfplan"
```

**✔ Confira:** `Plan: 0 to add, 0 to change, 7 to destroy.`, e os sete endereços começam por `module.ambiente["homologacao"]`. Qualquer outro número ou endereço: **não aplique**.

4. Destrua. **Atenção:** aplicar um plano salvo **não pede confirmação**. Ao apertar Enter, o banco, o volume e o projeto são apagados.

```sh
terraform -chdir=infra/railway apply "$HOME/.helinho-infra/destruir.tfplan"
```

**✔ Confira:** `Apply complete! Resources: 0 added, 0 changed, 7 destroyed.`; o projeto `helinho-homologacao` sumiu do painel.

5. Confira que o estado ficou vazio:

```sh
terraform -chdir=infra/railway state list
```

**✔ Confira:** não imprime nada.

6. Volte para a `main` e apague a branch local. O `-D` é necessário porque o commit, de propósito, não foi mergeado:

```sh
git switch main
```

```sh
git branch -D chore/destruir-homologacao
```

```sh
grep -c prevent_destroy infra/railway/modules/ambiente/main.tf
```

**✔ Confira:** imprime `1`: a proteção voltou.

7. Limpe o que ficou em claro, seguindo "Nada fica em claro", abaixo.

**Se der errado:**

- `Instance cannot be destroyed` → o `prevent_destroy` ainda está no arquivo (o `grep` do passo 2 não imprimiu `0`).
- O `destroy` para no meio (o provider reimplanta o serviço ao apagar uma coleção de variáveis, e isso pode falhar) → **não apague o estado**. Faça um `plan -destroy` novo e aplique de novo; se insistir, use o caminho B.
- Erro de permissão ao apagar projeto ou serviço → o seu papel não é Admin [F16].
- O `grep` do passo 6 imprime `0` → você ainda está na branch errada ou editou o arquivo na `main`: `git status` e `git checkout -- infra/railway/modules/ambiente/main.tf`.

#### B. Pelo painel (se o Terraform não conseguir)

1. Confira o alvo: o id do projeto que o Terraform conhece precisa ser o do projeto aberto no painel (configurações do projeto → aba **General** [F15]), e o nome precisa ser `helinho-homologacao`.

```sh
terraform -chdir=infra/railway output -json ambientes | jq -r '.homologacao.projeto_id'
```

**✔ Confira:** o id impresso é igual ao da aba **General** do projeto que você vai apagar.

2. Painel → configurações do projeto `helinho-homologacao` → aba **Danger** → **Delete Project** [F15]. Isso apaga todos os serviços, ambientes e deploys do projeto [F15].

**✔ Confira:** o projeto sumiu da lista de projetos do workspace.

3. O estado no bucket ficou apontando para recursos que não existem, e continua com as senhas antigas. Cifre uma cópia:

```sh
terraform -chdir=infra/railway state pull | age -p -o "$HOME/.helinho-infra/tfstate-destruido-$(date +%Y%m%d-%H%M).age"
```

4. Prove que o cifrado abre, trocando `<arquivo>`:

```sh
age -d "$HOME/.helinho-infra/<arquivo>.age" | jq '.resources | length'
```

**✔ Confira:** pede a frase-senha e imprime um número (`7`, se o estado estava completo).

5. Esvazie o estado do bucket, para o próximo `apply` não procurar recursos que não existem e para as senhas antigas saírem dele (só remove do estado; não fala com a Railway):

```sh
terraform -chdir=infra/railway state rm 'module.ambiente["homologacao"]'
```

**✔ Confira:** `terraform -chdir=infra/railway state list` não imprime nada.

6. Só então apague os arquivos em claro, seguindo "Nada fica em claro", abaixo.

#### Nada fica em claro

Vale para os dois caminhos, **só depois** de: o projeto ter sumido do painel, e o backup cifrado do estado ter sido aberto com sucesso. No caminho A, também só depois de o `state list` não imprimir nada.

Com o estado no bucket (ADR-0008), os dois arquivos abaixo só existem se sobraram de antes da migração ou de um `state pull` para arquivo. O `terraform.tfstate.backup` é a cópia automática do estado **anterior**: é ele que guarda a senha do banco e a do seed em texto. Apague os dois, se existirem:

```sh
rm -f infra/railway/terraform.tfstate infra/railway/terraform.tfstate.backup
```

Apague os planos salvos, que também têm os segredos em texto:

```sh
find "$HOME/.helinho-infra" -name '*.tfplan' -delete
```

Confira que não sobrou nada em claro:

```sh
find infra/railway -maxdepth 1 -name 'terraform.tfstate*'
```

```sh
find "$HOME/.helinho-infra" -type f ! -name '*.age'
```

**✔ Confira:** os dois comandos não imprimem nada. Em `~/.helinho-infra/` só ficam arquivos `.age`.

**Se der errado:** o segundo `find` lista um `.dump` ou outro arquivo → é um dump ou um estado decifrado que ficou para trás. Confira que existe o `.age` correspondente e apague o arquivo em claro.

**Depois de destruir (os dois caminhos):**

- **Confira:** a documentação diz que um volume apagado fica na fila por 48 horas e pode ser restaurado pelo link enviado por e-mail; depois disso é definitivo [F12]. Não foi confirmado se isso vale quando o volume some junto com o projeto inteiro. Não conte com essa janela: o seu backup é o `pg_dump`.
- O subdomínio `helinho-homologacao` é liberado; se outra pessoa o pegar antes de você recriar, use `subdominio` ([4.1](#41-criar-o-terraformtfvars)).
- Para recriar: [Passo 5](#passo-5--init-plan-e-apply) de novo. A senha do banco será outra; a URL só é a mesma se o subdomínio ainda estiver livre.
- Atualize `docs/operations/ambientes.md`.

### 8.9 Onde fica o estado do Terraform

ADR-0008 (01/12/2026, Issue #317): um Storage Bucket da Railway por ambiente, com lock e chave próprios. Substitui a decisão D2 do ADR-0002 (estado local). **Só você roda o `init` com backend, a migração, o `plan` e o `apply`;** nenhum agente faz isso.

| O quê | Onde | Observação |
|---|---|---|
| Estado de homologação | Objeto `infra/railway/terraform.tfstate` no bucket do projeto `helinho-estado-homologacao` | Texto com a senha do banco, as do seed e, depois das Sprints 3 e 4, as chaves da Brevo e de IA. O bucket cifra em repouso [F23]; quem tem a chave do bucket lê tudo |
| Lock | Objeto `terraform.tfstate.tflock`, ao lado do estado | Existe só enquanto um `plan` ou `apply` roda. Nunca use `-lock=false` |
| Estado de produção (quando houver) | O mesmo caminho, no bucket do projeto `helinho-estado-producao` | Nunca no bucket de homologação, nunca com a chave de homologação |
| Configuração do backend | `infra/railway/estado/<ambiente>.s3.tfbackend` | Fora do git (o `.gitignore` cobre `*.tfbackend`); sem segredo |
| Chave do bucket | Gerenciador de senhas, uma entrada por ambiente; no uso, `AWS_ACCESS_KEY_ID` e `AWS_SECRET_ACCESS_KEY` no terminal do Terraform ([4.3](#43-exportar-os-segredos-sem-deixá-los-no-histórico)) | Nunca em arquivo |
| Arquivos de plano | `~/.helinho-infra/*.tfplan` | Têm os segredos em texto. O `.gitignore` bloqueia `*.tfplan` e `tfplan` (PR #116); ficam fora do repositório e são apagados depois do `apply` |
| Backups cifrados (o histórico do estado) | `~/.helinho-infra/tfstate-<data>.age` | Um por `apply` ([5.7](#57-backup-cifrado-do-estado)). O bucket não guarda versões [F23] |
| Cópia fora da máquina | Um lugar que só você acessa: anexo cifrado no gerenciador de senhas ou disco externo cifrado | Sempre o arquivo `.age`, nunca o estado em texto. Não use drive compartilhado sem combinar com a contratante |
| Frase-senha do `age` | Gerenciador de senhas | Sem ela o backup não abre |

Cuidados:

- Não deixe o repositório em pasta sincronizada com nuvem (iCloud Drive, Dropbox): o `.s3.tfbackend` não tem segredo, mas planos e estados puxados para arquivo teriam.
- Não grave o estado em arquivo (`state pull > arquivo`). Quando precisar dele, use o pipe para o `age` ou para o `jq`.

#### Conferir o lock (uma vez, no primeiro `apply` com mudança)

O lock usa escrita condicional, que a documentação da Railway não cita (ADR-0008 §3.2). Confira na primeira vez que houver algo a aplicar, por exemplo no primeiro `apply`.

1. No terminal do Terraform, rode o `apply` **sem** arquivo de plano. Ele mostra o plano e para em `Enter a value:`. **Não digite `yes`.**

```sh
terraform -chdir=infra/railway apply
```

2. Abra um segundo terminal, exporte **só** os dois `AWS_*` de homologação (`read -rs`, como no [4.3](#43-exportar-os-segredos-sem-deixá-los-no-histórico)) e rode:

```sh
terraform -chdir=infra/railway plan -lock-timeout=0s
```

**✔ Confira:** o segundo terminal falha com `Error acquiring the state lock` e mostra, em `Lock Info`, o `Operation` `OperationTypeApply` do primeiro.

3. No primeiro terminal, digite `no`. No segundo, `unset AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY` e feche-o.

**Se der errado:** o segundo terminal passa do lock e falha por outra coisa (senha do seed ausente, token) ou mostra um plano → **o lock não funciona neste bucket.** O estado continua remoto e cifrado, mas sem lock: continue com um operador só, nunca dois `apply` ao mesmo tempo, registre no `ambientes.md` e abra uma Issue (ADR-0008 §5). Se o primeiro terminal mostrar `Error releasing the state lock`, rode `terraform -chdir=infra/railway force-unlock <ID>` com o `ID` da mensagem, só depois de confirmar que nenhum outro `plan` ou `apply` está rodando.

#### Migrar um estado local para o bucket (só se você rodou `apply` antes do ADR-0008)

Se `infra/railway/terraform.tfstate` não existe, pule esta parte: o [5.1](#51-init) já começa no bucket.

1. Backup cifrado do estado local, antes de tudo:

```sh
age -p -o "$HOME/.helinho-infra/tfstate-antes-da-migracao-$(date +%Y%m%d-%H%M).age" infra/railway/terraform.tfstate
```

2. Anote a versão e o número de recursos do estado local:

```sh
jq '.serial, (.resources | length)' infra/railway/terraform.tfstate
```

3. Crie o bucket, exporte a chave e rode o `init -migrate-state` do [5.1](#51-init). À pergunta `Do you want to copy existing state to the new backend?`, responda `yes`.
4. **Conferência depois da migração**, na ordem:

```sh
terraform -chdir=infra/railway state pull | jq '.serial, (.resources | length)'
```

**✔ Confira:** os mesmos dois números do passo 2.

```sh
terraform -chdir=infra/railway state list
```

**✔ Confira:** as mesmas linhas de antes (sete, depois de um `apply` completo), todas começando por `module.ambiente["homologacao"]`.

```sh
terraform -chdir=infra/railway plan
```

**✔ Confira:** `No changes. Your infrastructure matches the configuration.`

5. Faça o primeiro backup a partir do bucket ([5.7](#57-backup-cifrado-do-estado)) e teste a volta dele.

**Se der errado:** algum número difere, o `state list` mudou ou o `plan` quer criar recursos → **não rode `apply` e não apague nada.** O estado local e o backup do passo 1 continuam valendo. Abra uma Issue com a saída (sem valores de variável).

#### Destino das cópias locais: apagar com segurança

Só depois de a conferência acima passar inteira e de o backup do bucket abrir. Elas guardam os mesmos segredos do bucket, em texto ou cifrados com a frase antiga.

1. Estado local, cópia automática e planos salvos:

```sh
rm -f infra/railway/terraform.tfstate infra/railway/terraform.tfstate.backup
```

```sh
find "$HOME/.helinho-infra" -name '*.tfplan' -delete
```

2. Backups `.age` anteriores à migração, inclusive o `tfstate-antes-da-migracao-*` e as cópias fora da máquina: apague-os quando o primeiro backup feito a partir do bucket tiver aberto. Ficam só os backups feitos depois da migração.
3. **O `rm` não sobrescreve o disco.** Em SSD com APFS nenhum comando garante isso; o que protege o que sobra no disco é o FileVault:

```sh
fdesetup status
```

**✔ Confira:** `FileVault is On.` Se estiver desligado, ligue-o (Ajustes do Sistema → Privacidade e Segurança → FileVault) e trate o Mac como guarda do segredo até ligar.

4. Se o Time Machine copia a pasta do repositório, os backups dele têm o estado antigo. Confira se o disco do Time Machine é cifrado (**Ajustes do Sistema → Geral → Time Machine**, opção "Criptografar backup"). Se não for, apague dos backups do Time Machine as versões de `infra/railway/terraform.tfstate*` ou siga o [8.10](#810-se-o-estado-ou-um-plano-vazar).

```sh
find infra/railway -maxdepth 1 -name 'terraform.tfstate*'
```

```sh
find "$HOME/.helinho-infra" -type f ! -name '*.age'
```

**✔ Confira:** os dois comandos não imprimem nada.

#### Produção (quando for ligada)

Mesmo desenho, nada compartilhado com homologação: projeto `helinho-estado-producao`, bucket próprio, entrada própria no gerenciador de senhas, `estado/producao.s3.tfbackend` (a partir do `.example`) e `ambientes` só com `producao`. O Terraform recusa os dois ambientes no mesmo estado (`Declare exatamente um ambiente…`). O roteiro completo de produção é do ADR de produção.

- Para trocar de ambiente, abra um **terminal novo** só com a chave do outro bucket e rode `init -reconfigure -backend-config=estado/<ambiente>.s3.tfbackend`. **Nunca `-migrate-state` entre ambientes:** copiaria o estado de um para o outro.
- Antes de qualquer `plan`, confira o alvo: `terraform -chdir=infra/railway state list` mostra só endereços do ambiente que você quer.

#### Recuperar o estado de um backup

```sh
age -d "$HOME/.helinho-infra/<arquivo>.age" | terraform -chdir=infra/railway state push -
```

```sh
terraform -chdir=infra/railway plan
```

**✔ Confira:** `No changes.` (ou só as mudanças feitas depois daquele backup).

**Se der errado:** o `state push` recusa por `serial` ou `lineage` → o bucket tem um estado mais novo que o backup. Só use `state push -force` se tiver certeza de que o do bucket está errado, e depois de fazer backup dele ([5.7](#57-backup-cifrado-do-estado)).

**Perdeu o estado e não tem backup:** os recursos continuam na Railway, mas o Terraform não os conhece, e um `apply` tentaria criar tudo de novo. Em homologação, o caminho curto é apagar o projeto pelo painel ([8.8](#88-destruir-o-ambiente), caminho B) e recriar. A senha do banco gerada antes está perdida junto com o estado, mas continua legível no painel (variável `PGPASSWORD`).

### 8.10 Se o estado ou um plano vazar

**Quando:** o estado (o objeto do bucket, um `state pull` gravado em arquivo, um `terraform.tfstate` ou `.backup` antigo), um plano salvo (`*.tfplan`), a chave do bucket, ou um backup `.age` **junto com** a frase-senha apareceu fora do lugar: commit ou PR, chat, log, tela compartilhada, drive, máquina perdida ou backup sem cifra.

Considere conhecido **tudo** o que ele guarda. Apagar o arquivo não basta: no git, o histórico guarda o arquivo para sempre; em chat ou log, há cópias que você não controla. A saída é trocar cada segredo.

1. **Conter.** Tire o arquivo de onde ele apareceu. Se a chave do bucket vazou, troque-a primeiro (abaixo), para o vazamento não se repetir com o estado novo.
2. **Trocar, nesta ordem** (cada troca é um `apply`, e cada `apply` reimplanta o web: avise o desenvolvedor Unity):

| Segredo no estado | Como trocar |
|---|---|
| Senha do PostgreSQL (`random_password.postgres`, `POSTGRES_PASSWORD`) | [8.7](#87-rotação-das-senhas), "Senha do banco" |
| `seed_password` e `seed_student_password` | [8.7](#87-rotação-das-senhas), "Senhas do seed": as duas, mesmo que só uma pareça exposta |
| `brevo_api_key` (se definida) | Painel da Brevo: crie uma chave nova e apague a antiga; `read -rs TF_VAR_brevo_api_key`, `plan` e `apply` (`docs/operations/brevo-runbook.md`) |
| `brevo_webhook_secret` (se definido) | Gere um novo, com 32 caracteres ou mais; `TF_VAR_brevo_webhook_secret`, `plan`, `apply`; atualize o cabeçalho do webhook no painel da Brevo (`brevo-runbook.md`, Passo 6) |
| `ai_api_key` (se definida) | Console da Anthropic: crie uma chave nova e revogue a antiga; `TF_VAR_ai_api_key`, `plan` e `apply` |
| Chave do bucket do estado | Abaixo |

O `RAILWAY_TOKEN` não fica no estado: troque-o só se vazou junto ([8.6](#86-rotação-do-token-da-railway)). Os ids de projeto, ambiente e serviço não são segredo e não mudam.

3. Faça um backup novo ([5.7](#57-backup-cifrado-do-estado)) e apague os anteriores ao vazamento: eles guardam segredos que já não valem.
4. Registre em `docs/operations/ambientes.md` a data, o que vazou e o que foi trocado, **sem nenhum valor**.

**✔ Confira:** a senha antiga do seed responde `401` ([6.5](#65-login-no-painel), [6.6](#66-post-apilogin-com-curl)); `/health/ready` responde 200 com a senha nova do banco; as chaves antigas aparecem como revogadas nos painéis da Brevo e da Anthropic; `terraform -chdir=infra/railway plan` termina em `No changes.`

**Trocar a chave do bucket do estado.** Se a aba **Credentials** do bucket tiver opção de gerar chave nova (a documentação não diz [F23]), use-a, exporte a nova e rode `terraform -chdir=infra/railway plan` (esperado: `No changes.`). Se não tiver, troque de bucket:

1. No mesmo projeto do estado, crie um bucket novo e guarde a chave dele numa entrada nova do gerenciador de senhas.
2. Ainda com a chave **antiga** exportada, faça o backup: `terraform -chdir=infra/railway state pull | age -p -o "$HOME/.helinho-infra/tfstate-troca-de-bucket.age"`.
3. Troque `bucket` (e, se for o caso, `use_path_style`) no `estado/<ambiente>.s3.tfbackend`, exporte a chave **nova** com `read -rs` e rode `terraform -chdir=infra/railway init -reconfigure -backend-config=estado/<ambiente>.s3.tfbackend`.
4. Envie o estado ao bucket novo: `age -d "$HOME/.helinho-infra/tfstate-troca-de-bucket.age" | terraform -chdir=infra/railway state push -`.
5. `terraform -chdir=infra/railway plan` → `No changes.` Só então apague o bucket antigo no painel e a entrada antiga do gerenciador.

### 8.11 Certificado do Data Protection (chaves cifradas em repouso)

**O que é.** As chaves que assinam o cookie do painel, o antiforgery e os links de convite e de troca de senha ficam na tabela `DataProtectionKeys`. Com o certificado configurado, a aplicação grava essas chaves **cifradas**. Assim, quem tiver uma cópia do banco (backup, PITR, `pg_dump`) e não tiver o certificado não consegue forjar sessão nem link (ADR-0011 §5.6, #474 e #476). O certificado protege as cópias, não quem já tem acesso ao projeto da Railway.

**Regras:**

- **Um certificado por ambiente**, gerado separadamente. Assim, quem tem acesso ao projeto de homologação não decifra as chaves de produção.
- **Em `producao` ele é obrigatório:** sem ele, o `plan` recusa (`producao exige data_protection_certificados.producao`) e a aplicação não sobe em `Production`. Na homologação (`Staging`) é opcional; sem ele, as chaves ficam em claro como antes.
- O certificado precisa ser RSA de 2048 bits ou mais e ter a chave privada dentro do PFX. A aplicação confere isso na subida e, se algo estiver errado, a mensagem cita só o nome da variável.
- **Validade proposta: 2 anos.** Comece a rotação quando faltarem **120 dias** para o vencimento: são 90 dias de vida de cada chave do Data Protection, mais uma folga. Anote o vencimento no gerenciador de senhas e na agenda. Certificado vencido **não derruba** a aplicação (a cifra não confere validade); a rotação é higiene, não emergência.
- Guarde o PFX (anexo) e a senha numa entrada do gerenciador de senhas por ambiente: `Hélinho — Data Protection <ambiente> — vence <data>`. Não deixe cópia em disco depois do `apply`.

#### Gerar o certificado

Use o OpenSSL 3 do Homebrew. O `openssl` do macOS é LibreSSL e gera PFX com cifras antigas.

No terminal do Terraform ([4.3](#43-exportar-os-segredos-sem-deixá-los-no-histórico)), escolha o ambiente e prepare uma pasta só sua:

```sh
AMBIENTE=producao   # ou homologacao
OPENSSL="$(brew --prefix openssl@3)/bin/openssl"
"$OPENSSL" version
umask 077 && mkdir -p "$HOME/.helinho-infra/dp" && cd "$HOME/.helinho-infra/dp"
```

**✔ Confira:** `version` começa por `OpenSSL 3.`. Se o comando não existir, rode `brew install openssl@3`.

Gere a chave e o certificado autoassinado (RSA 3072, SHA-256, 730 dias):

```sh
"$OPENSSL" req -x509 -newkey rsa:3072 -sha256 -days 730 -noenc \
  -subj "/CN=helinho-data-protection-$AMBIENTE-$(date +%Y%m)" \
  -keyout "dp-$AMBIENTE.key" -out "dp-$AMBIENTE.crt"
```

Gere a senha do PFX sem mostrá-la, empacote chave e certificado no PFX e apague a chave solta:

```sh
export SENHA_PFX="$("$OPENSSL" rand -base64 32)"
"$OPENSSL" pkcs12 -export -inkey "dp-$AMBIENTE.key" -in "dp-$AMBIENTE.crt" -out "dp-$AMBIENTE.pfx" -passout env:SENHA_PFX
rm "dp-$AMBIENTE.key"
```

Confira o PFX:

```sh
"$OPENSSL" pkcs12 -in "dp-$AMBIENTE.pfx" -passin env:SENHA_PFX -nokeys | "$OPENSSL" x509 -noout -subject -enddate
```

**✔ Confira:** aparecem `subject=CN=helinho-data-protection-<ambiente>-<aaaamm>` e `notAfter=` com a data de daqui a 2 anos. Anote essa data.

Guarde no gerenciador: anexe `dp-<ambiente>.pfx` e copie a senha com `printf %s "$SENHA_PFX" | pbcopy`. Cole a senha na entrada e depois limpe a área de transferência com `pbcopy </dev/null`.

#### Preencher a variável e aplicar

A variável `data_protection_certificados` é um mapa por ambiente. O comando abaixo monta o JSON só com o ambiente desta execução e lê os valores de variáveis de ambiente, para que eles não apareçam na linha de comando:

```sh
export AMBIENTE
export PFX_B64="$(base64 < "dp-$AMBIENTE.pfx" | tr -d '\n')"
export TF_VAR_data_protection_certificados="$(jq -cn '{(env.AMBIENTE): {pfx_base64: env.PFX_B64, senha: env.SENHA_PFX}}')"
echo "certificado: ${#PFX_B64} caracteres em base64 | senha: ${#SENHA_PFX} | variável: ${#TF_VAR_data_protection_certificados}"
```

**✔ Confira:** o `echo` mostra só **tamanhos**: o do base64 entre 4000 e 5000 (cerca de 4600 com RSA 3072) e o da senha igual a 44.

Rode `terraform -chdir=infra/railway plan` com o backend do ambiente ([5.3](#53-plan)).

**✔ Confira:** a única mudança é em `railway_variable_collection.web`, que passa a listar `DataProtection__CertificatePfxBase64` e `DataProtection__CertificatePassword`. Os valores aparecem como `(sensitive value)`. Rode `apply`. O `apply` reimplanta o web.

Apague os arquivos locais: `rm -P "dp-$AMBIENTE.pfx" "dp-$AMBIENTE.crt" 2>/dev/null || rm "dp-$AMBIENTE.pfx" "dp-$AMBIENTE.crt"`.

**Confira na subida:**

1. `/health/ready` responde 200 ([6.4](#64-healthready)) e o login no painel funciona ([6.5](#65-login-no-painel)).
2. Com o túnel do [8.4](#84-pg_dump-para-fora-da-plataforma) aberto **no projeto do ambiente** (abra `/Dashboard` uma vez antes, para a aplicação criar uma chave):

```sh
"$(brew --prefix libpq)/bin/psql" -h 127.0.0.1 -p 5433 -U helinho -d helinho -Atc "select \"Id\", position('encryptedSecret' in \"Xml\") > 0 as cifrada from \"DataProtectionKeys\" order by \"Id\""
```

**✔ Confira:** a linha mais nova termina em `|t`, ou seja, a chave está cifrada.

**Se der errado:**

- Deploy falha no healthcheck e o log mostra `DataProtection:CertificatePfxBase64 ...` → a mensagem diz o que falta (base64 inválido, senha que não abre o PFX, PFX sem chave privada ou RSA curta). Gere de novo e repita. O deploy anterior continua ativo.
- `plan` recusa com `producao exige data_protection_certificados.producao` → a variável não foi exportada, ou foi montada com outro `AMBIENTE`.
- `plan` recusa com `pfx_base64 ... base64 padrão numa linha` → faltou o `tr -d '\n'`.

**Chaves gravadas em claro antes do certificado.** Elas continuam legíveis e só deixam de ser usadas quando vencem (90 dias). Em `producao`, cadastre o certificado **antes do primeiro deploy**, e então não haverá chave em claro. Na homologação, se quiser só chaves cifradas, apague as linhas em claro e reimplante. Isso desloga todos e invalida convites e links de troca de senha em aberto. Primeiro rode a conferência do [8.4](#84-pg_dump-para-fora-da-plataforma) (`helinho|0`) e depois:

```sh
"$(brew --prefix libpq)/bin/psql" -h 127.0.0.1 -p 5433 -U helinho -d helinho -c "delete from \"DataProtectionKeys\" where position('encryptedSecret' in \"Xml\") = 0"
```

Em seguida, **Redeploy** do `helinho-web` no painel.

#### Rotação (a cada 2 anos, começando 120 dias antes do vencimento)

1. Gere o certificado novo com os mesmos comandos de "Gerar o certificado", trocando `dp-$AMBIENTE` por `dp-$AMBIENTE-novo` nos nomes de arquivo. Depois guarde a senha nova: `export SENHA_PFX_NOVA="$SENHA_PFX"`.
2. Pegue no gerenciador o PFX e a senha **atuais**. Eles viram o "anterior":

```sh
read -rs SENHA_PFX_ANTERIOR && export SENHA_PFX_ANTERIOR
export PFX_B64="$(base64 < "dp-$AMBIENTE-novo.pfx" | tr -d '\n')" SENHA_PFX="$SENHA_PFX_NOVA"
export PFX_B64_ANTERIOR="$(base64 < "<caminho do PFX atual baixado do gerenciador>" | tr -d '\n')"
export TF_VAR_data_protection_certificados="$(jq -cn '{(env.AMBIENTE): {pfx_base64: env.PFX_B64, senha: env.SENHA_PFX, anterior_pfx_base64: env.PFX_B64_ANTERIOR, anterior_senha: env.SENHA_PFX_ANTERIOR}}')"
```

3. `plan`. **✔ Confira:** `railway_variable_collection.web` passa a listar também `DataProtection__PreviousCertificatePfxBase64` e `DataProtection__PreviousCertificatePassword`. Rode `apply`.
4. A partir daí, as chaves novas saem cifradas com o certificado novo, e as antigas continuam legíveis pelo anterior. Ninguém é deslogado.
5. **Mantenha o anterior por pelo menos 90 dias**, a vida da última chave cifrada com ele. Depois, exporte a variável só com `pfx_base64` e `senha` (sem `anterior_*`), rode `plan` e `apply` e apague as chaves vencidas, que estavam cifradas com o anterior:

```sh
"$(brew --prefix libpq)/bin/psql" -h 127.0.0.1 -p 5433 -U helinho -d helinho -c "delete from \"DataProtectionKeys\" where (xpath('/key/expirationDate/text()', \"Xml\"::xml))[1]::text::timestamptz < now()"
```

6. No gerenciador, a entrada nova passa a ser a atual. Marque a antiga como encerrada e apague-a depois do passo 5.

**Certificado vazado (troca imediata).** Gere um novo **sem** `anterior_*`, faça `plan` e `apply`, apague **todas** as linhas de `DataProtectionKeys` (`delete from "DataProtectionKeys"`, depois da conferência do túnel) e faça **Redeploy**. Todos são deslogados e os links em aberto deixam de valer. Registre em `docs/operations/ambientes.md` a data e o que foi trocado, **sem nenhum valor**.

Ao terminar: `unset SENHA_PFX SENHA_PFX_NOVA SENHA_PFX_ANTERIOR PFX_B64 PFX_B64_ANTERIOR TF_VAR_data_protection_certificados` e `cd -`.

**Não confirmado:** a documentação da Railway não informa o tamanho máximo do valor de uma variável. Um PFX RSA 3072 rende cerca de 4,6 KB em base64 (medido com estes comandos). Se o `apply` recusar o tamanho, registre na #476.

---

## Deixar a homologação parada para o teste do jogo

Decisão do Henrique em 22/11/2026: depois de subir tudo, a homologação fica parada para o desenvolvedor Unity testar com estabilidade. Com o auto-deploy ligado, "parada" depende de quem mergeia.

**O que não mexer enquanto o jogo é testado:**

- **Não mergeie na `main`** sem avisar o desenvolvedor Unity: cada merge publica e reinicia o `helinho-web` (e o pre-deploy pode rodar migração).
- **Não rode o `apply` do Terraform com mudança** (é um deploy; o do `Postgres` tem indisponibilidade curta).
- **Não zere o banco, não troque a senha do seed** ([8.7](#87-rotação-das-senhas)) **nem destrua o ambiente** ([8.8](#88-destruir-o-ambiente)): o desenvolvedor perde o progresso e a credencial.
- **Não mude nada pelo painel** (variáveis, rede, domínios): o Terraform não vê e o próximo `apply` desfaz.
- O domínio próprio do painel entra **depois** (`dominio_proprio`, exemplo `paineladm.example.org`); preencher reimplanta o serviço.

**Congelar de vez (estabilidade total):** desligue o auto-deploy. Com ele desligado, merges não publicam e a publicação passa a ser manual ([6.2](#62-se-não-há-deploy-bom-deploy-latest-commit)).

1. No `infra/railway/terraform.tfvars`, troque para `auto_deploy = false` (ou comente a linha: o padrão é `false`).
2. Exporte os segredos no terminal do Terraform ([4.3](#43-exportar-os-segredos-sem-deixá-los-no-histórico)) e rode o `plan`:

```sh
terraform -chdir=infra/railway plan -out="$HOME/.helinho-infra/homologacao.tfplan"
```

**✔ Confira:** `Plan: 0 to add, 1 to change, 0 to destroy.`, a mudança em `railway_service.web` e só o `watch_patterns` indo de `[]` para `["/.auto-deploy-desligado"]`. Qualquer outra mudança, ou alteração no `Postgres`: **não aplique**.

3. Aplique o plano, como no [5.4](#54-apply), e apague o arquivo do plano (`rm "$HOME/.helinho-infra/homologacao.tfplan"`).

Esse `apply` é uma mudança no serviço e, pela regra do [8.1](#81-o-que-dispara-um-deploy-e-como-conferir), reimplanta o web uma vez: faça-o em horário combinado. Depois, faça um backup do estado ([5.7](#57-backup-cifrado-do-estado)).

**Confira (ADR-0002 §16, item 1):** o contorno do watch pattern nunca foi validado em ambiente real. No primeiro merge depois do congelamento, a aba **Deployments**, com **Show Skipped** ligado [F5], deve mostrar o push como **ignorado**, e o deploy ativo continua o mesmo. Se publicou sozinho, use o plano B: botão **Disable** do auto-deploy nas configurações do serviço [F5] (o lugar exato pode variar), e registre em `ambientes.md`.

Para voltar ao auto-deploy: `auto_deploy = true`, `plan` (esperado: 1 mudança, `watch_patterns` de volta para `[]`) e o mesmo `apply`. Se usou o **Disable** do painel, religue-o também no painel.

---

## Passo 9 — O que fica para depois

Nada disto é feito agora. Cada item tem dono e condição.

| Item | Por que fica para depois | Como será feito |
|---|---|---|
| **Domínio próprio e DNS** | O domínio de produção é decisão da contratante (C15, pendência M5, ainda sem resposta no repositório). O Henrique decidiu em 22/11/2026 que o domínio entra depois do primeiro deploy | Variável `dominio_proprio` dentro de `ambientes` (já na `main`, PR #330), exemplo `paineladm.example.org`; os registros DNS saem em `terraform output dns_dominio_proprio`; passo a passo em `docs/operations/railway-dominio.md`. HSTS com `includeSubDomains` e `preload` só então |
| **Ambiente de produção** | Decisão D1 do Henrique (22/11/2026): só homologação por enquanto. Pré-requisitos de produção: Issue #222 (primeiro master sem o seed) e `auto_deploy` por ambiente (ADR-0002 §7.5). Lista em [`ambientes.md`](ambientes.md#o-que-falta-para-ligar-a-produção). Exige também ADR próprio para dado real, resposta sobre região e fornecedores (C14, Issue #39), teto de gasto (C04), estado separado e `Seed__Enabled=false` (ADR-0002 §5.2) | Acrescentar `producao` em `ambientes` cria um **segundo projeto** (`helinho-producao`). **Não acrescente agora.** **Confira (ADR-0002 §16, item 5):** nunca crie um segundo ambiente **dentro** do projeto de homologação, nem pelo painel: o provider só lê serviço e volume do ambiente padrão, e o comportamento com dois ambientes não foi testado |
| **Brevo (Sprint 3)** | `Email__Provider = "Fake"`: o adaptador da Brevo já está na `main`, mas o envio real espera a conta, a chave e a medição do link; as variáveis de e-mail do Terraform já estão na `main` (Issue #229, PR #333) | `TF_VAR_brevo_api_key` + `variaveis_web` (`Email__Provider`, `Brevo__SenderEmail`, `Brevo__SenderName`, `App__PublicBaseUrl`); runbook próprio. A chave passa a ficar em texto no estado |
| **IA (Sprint 4)** | `Ai__Provider = "Fake"`: o adaptador da Anthropic já está na `main`, mas falta a chave e o aval da contratante; as variáveis de IA do Terraform já estão na `main` (Issues #229 e #182, PR #344) | `TF_VAR_ai_api_key` + `Ai__Provider`, `Ai__Model`; runbook próprio. A chave passa a ficar em texto no estado |
| **`railway connect` para o banco** | O ADR-0002 §11 descarta o comando neste desenho: ele exige `DATABASE_URL` no serviço `Postgres`, que o Terraform não define, e imprime a senha ([8.4](#84-pg_dump-para-fora-da-plataforma)) | Só com ADR e Issue em `infra/`, se um dia fizer falta |
| ~~Senha própria para o aluno de teste~~ | Feito (Issue #115): os alunos usam `TF_VAR_seed_student_password`, diferente da do master ([4.2](#42-gerar-as-senhas-do-seed)) | Nada a fazer |
| ~~Chaves do Data Protection~~ | Feito: D4 aceita em 22/11/2026, PR #120 na `main` ([2.1](#21-conferir-que-a-main-tem-tudo)) | Nada a fazer |
| **Wait for CI que espera build e testes** | Feito em 01/12/2026 (Issue #225): o `validate` roda no commit que chega à `main` | Conferir no primeiro merge ([5.8](#58-ligar-wait-for-ci)) |
| ~~**Estado remoto com lock**~~ | Feito em 01/12/2026 (Issue #317, ADR-0008): bucket da Railway com lock, um por ambiente | Produção: bucket e chave próprios no projeto `helinho-estado-producao` ([8.9](#89-onde-fica-o-estado-do-terraform)) |

**Cliques só de painel** (o provider 0.6.3 não configura; faça quando a homologação estiver estável e registre em `ambientes.md`):

1. **Agenda de backup do volume:** `Postgres` → aba **Backups** → escolha a agenda. Diário fica 6 dias, semanal 27, mensal 89 [F11]. Sugestão para homologação: diário.
2. **Alerta de gasto por e-mail:** página de uso do workspace (confira no seletor do canto superior esquerdo que é o workspace da contratante) → **Set Usage Limits** → alerta por e-mail (sugestão de `custos.md`: US$ 10) [F18]. Exige Admin do workspace. **Não defina o limite rígido** sem o Igor: ele tira do ar todos os serviços do workspace, e o mínimo é US$ 10 [F18].
3. **Limite de CPU e memória por réplica:** configurações do serviço → **Deploy** → **Replica Limits** [F18]. Limite baixo demais derruba o serviço; meça uma semana antes.

**Medir na primeira semana** (ADR-0002 §16, item 9): o consumo real de CPU e memória não é conhecido; os números de `docs/operations/custos.md` são premissas. Depois de sete dias, veja o uso na página de uso do workspace e corrija a tabela de premissas em PR `docs`.

---

## Fatos não confirmados e onde cada um é tratado

| # | Fato não confirmado | Origem | Passo |
|---|---|---|---|
| 1 | Conectar o repositório no primeiro `apply` dispara um deploy? Ele respeita o watch pattern? | ADR §16.1; handoff 107, surpresa 2 | [5.4](#54-apply), [6.1](#61-ver-em-que-estado-o-helinho-web-ficou), [6.8](#68-no-primeiro-merge-na-main-o-deploy-saiu-sozinho) |
| 2 | "Deploy Latest Commit" ignora o watch pattern? | ADR §16.2; handoff 107, surpresa 8 | [6.2](#62-se-não-há-deploy-bom-deploy-latest-commit) |
| 3 | O pre-deploy substitui o `ENTRYPOINT` da imagem e roda em forma exec? | ADR §16.3 | [6.3](#63-conferir-o-pre-deploy-migrate) |
| 4 | O healthcheck traz `X-Forwarded-Proto`? | ADR §16.4 | [6.2](#62-se-não-há-deploy-bom-deploy-latest-commit) |
| 5 | Comportamento do provider com um segundo ambiente no mesmo projeto | ADR §16.5 | [Passo 9](#passo-9--o-que-fica-para-depois) |
| 6 | A API da Railway aceita variável com valor vazio? | ADR §16.6 | [5.3](#53-plan), item 6 |
| 7 | Plano da conta da contratante e o que mais roda no workspace | ADR §16.7 | [Passo 1](#passo-1--o-que-pedir-ao-igor) |
| 8 | Versão do PostgreSQL do template da Railway | ADR §16.8 | Desde a #471 o banco é a imagem `postgres-ssl:17` do template da Railway; desde a #527, pela tag da versão maior, sem digest (o PITR recusa digest), conferida no [5.3](#53-plan), item 5. A minor muda a cada reimplantação do banco: confira com `SELECT version();` ([README do Terraform](../../infra/railway/README.md#atualizar-a-imagem-do-postgresql)) |
| 9 | Consumo real de CPU e memória | ADR §16.9 | [Passo 9](#passo-9--o-que-fica-para-depois) |
| 10 | O `Postgres` nasce sem variáveis: um deploy vermelho e depois um verde | handoff 107, surpresa 1 | [5.4](#54-apply) |
| 11 | Reimplantar sem deploy anterior (`Unable to redeploy service…`) | handoff 107, surpresa 3 | [5.5](#55-se-o-apply-falhar-no-meio) |
| 12 | Leitura das regiões sem manifesto (`serviceManifest is not found`) | handoff 107, surpresa 4 | [5.5](#55-se-o-apply-falhar-no-meio) |
| 13 | Serviço órfão quando a criação falha no meio | handoff 107, surpresa 5 | [5.5](#55-se-o-apply-falhar-no-meio) |
| 14 | Subdomínio ocupado | handoff 107, surpresa 6 | [5.5](#55-se-o-apply-falhar-no-meio) |
| 15 | Todo `apply` com mudança é um deploy | handoff 107, surpresa 7 | [8.1](#81-o-que-dispara-um-deploy-e-como-conferir) |
| 16 | Trocar `seed_password` regrava a senha dos usuários? | handoff 107, surpresa 9 | [8.7](#87-rotação-das-senhas): conferido no código, **não regrava** |
| 17 | A borda sobrescreve `X-Real-IP`; o limite de taxa separa os clientes por IP; cookie `Secure` e HSTS em ambiente real | ADR §8; handoff 97 | [6.7](#67-conferir-o-comportamento-atrás-do-proxy) |
| 18 | Token de workspace consegue conectar repositório privado de conta pessoal? | este runbook | [Passo 3](#passo-3--github-app-da-railway-no-repositório), [5.5](#55-se-o-apply-falhar-no-meio) |
| 19 | Onde aparecem os logs do pre-deploy no painel | este runbook | [6.3](#63-conferir-o-pre-deploy-migrate) |
| 20 | O túnel `ssh -L` até o contêiner do `Postgres` funciona como a documentação descreve | este runbook | [8.4](#84-pg_dump-para-fora-da-plataforma) |
| 21 | Nome do volume depois de restaurar um backup, visto pelo Terraform | este runbook | [8.5](#85-restore-do-banco) |
| 22 | Janela de 48 h do volume quando o projeto inteiro é apagado | este runbook | [8.8](#88-destruir-o-ambiente) |
| 23 | Qual papel pode criar token de workspace | este runbook | [2.5](#25-criar-o-token-de-workspace). O id do workspace deixou de ser dúvida: `railway whoami --json` ([5.5](#55-se-o-apply-falhar-no-meio)) |
| 24 | Alterar o bloco `volume` do `Postgres` apaga o volume no lugar, sem o `prevent_destroy` impedir | `infra/railway/README.md` (lido no código do provider; nunca executado) | [8.1](#81-o-que-dispara-um-deploy-e-como-conferir), [8.5](#85-restore-do-banco), [8.8](#88-destruir-o-ambiente) |
| 25 | A aba **Backups** existe no plano Hobby? | este runbook | [8.3](#83-backup-de-volume-da-railway) |
| 26 | A Railway reimplanta o web quando muda uma variável do `Postgres` que ele referencia? | este runbook | [8.7](#87-rotação-das-senhas) |
| 27 | Rótulo do botão que apaga um serviço na seção de perigo do projeto; `terraform import` do projeto | este runbook | [5.5](#55-se-o-apply-falhar-no-meio) |
| 28 | ~~Wait for CI com o único workflow do push sendo o `security`~~ Respondido em 01/12/2026: espera todas as check suites do Actions do commit (docs da Railway) | ADR §16.10 | [5.8](#58-ligar-wait-for-ci) |
| 29 | Local e nome exatos do botão **Wait for CI**; se o Rollback pausa o auto-deploy | este runbook | [5.8](#58-ligar-wait-for-ci), [8.2](#82-rollback-para-o-deploy-anterior) |
| 30 | O lock do backend S3 (`use_lockfile`, escrita condicional) funciona no bucket da Railway; o estilo de URL do bucket | ADR-0008 §3.2 | [5.1](#51-init), [8.9](#89-onde-fica-o-estado-do-terraform) |
| 31 | A aba **Credentials** do bucket permite gerar chave nova | ADR-0008; a documentação não diz [F23] | [8.10](#810-se-o-estado-ou-um-plano-vazar) |

Quando um desses pontos for resolvido na prática, troque o "Confira:" pelo fato, em PR `docs`.

## Fontes

Consultadas em **18/11/2026**; F4, F15 e F22 foram lidas de novo ou acrescentadas em **19/11/2026**. A interface da Railway muda com frequência: se o painel não bater com o texto, vale o painel, e o runbook é corrigido.

| # | Assunto | Fonte |
|---|---|---|
| F1 | Tipos de token, página de criação, seletor de workspace, cabeçalhos | https://docs.railway.com/integrations/api |
| F2 | Autenticação do provider (`RAILWAY_TOKEN`, token de conta ou de workspace); `projectDelete` no `destroy`; `terraform import` de projeto e de serviço pelo id | https://registry.terraform.io/providers/terraform-community-providers/railway/0.6.3/docs e o código da tag `v0.6.3` em https://github.com/terraform-community-providers/terraform-provider-railway (`docs/index.md`, `docs/resources/service.md`, `examples/resources/railway_project/import.sh`, `internal/provider/resource_project.graphql`) |
| F3 | CLI: instalação, `railway login`, `RAILWAY_TOKEN` (projeto) e `RAILWAY_API_TOKEN` (conta ou workspace) | https://docs.railway.com/cli |
| F4 | Serviço a partir de repositório do GitHub, link da GitHub App, apagar serviço | https://docs.railway.com/services |
| F5 | Auto-deploy: botão Disable, Deploy Latest Commit, Show Skipped, Wait for CI, diagnóstico da GitHub App | https://docs.railway.com/deployments/github-autodeploys |
| F6 | Rollback, Redeploy, Remove, Deploy Latest Commit | https://docs.railway.com/deployments/deployment-actions |
| F7 | Pre-deploy command: contêiner separado, sem volume, falha interrompe o deploy | https://docs.railway.com/deployments/pre-deploy-command |
| F8 | Logs do pre-deploy que falhou ficam nos logs do deploy (resposta de funcionário da Railway, 17/09/2025) | https://station.railway.com/questions/predeploy-failed-but-no-error-logs-1461d570 |
| F9 | Logs: Build Logs, logs do deploy, Observability, retenção por plano | https://docs.railway.com/observability/logs |
| F10 | Healthcheck: só durante o deploy, host `healthcheck.railway.app`, porta `PORT` | https://docs.railway.com/deployments/healthchecks |
| F11 | Backups de volume: aba Backups, agendas e retenção, Restore, limites | https://docs.railway.com/volumes/backups |
| F12 | Volumes: indisponibilidade no redeploy, exclusão em 48 horas | https://docs.railway.com/volumes/reference |
| F13 | `railway ssh`: chaves, Service Instance ID, redirecionamento de porta, `scp` | https://docs.railway.com/cli/ssh |
| F14 | `railway connect`: opções e o que o comando lê (`DATABASE_URL`) | https://docs.railway.com/cli/connect e https://github.com/railwayapp/cli/blob/master/src/commands/connect.rs |
| F15 | Projeto: aba Danger, Delete Project, id do projeto | https://docs.railway.com/projects |
| F16 | Workspace: convite na aba People, papéis Admin, Member e Deployer | https://docs.railway.com/projects/workspaces |
| F17 | Planos: preço, uso incluído, retenção de imagem para rollback, membros | https://docs.railway.com/pricing/plans |
| F18 | Controle de custo: Set Usage Limits, alerta e limite rígido, Replica Limits | https://docs.railway.com/pricing/cost-control |
| F19 | Terraform: versão estável 1.17.2 e instalação pelo Homebrew | https://developer.hashicorp.com/terraform/install |
| F20 | Alterações pendentes no painel (Details e Deploy) | https://docs.railway.com/deployments/staged-changes |
| F21 | Variáveis de serviço: aba Variables, variáveis seladas | https://docs.railway.com/variables |
| F22 | `railway whoami --json`: lista os workspaces com id e nome | https://docs.railway.com/cli/whoami |
| F23 | Storage Buckets: criação, aba Credentials, credencial por ambiente, região fixa, criptografia em repouso, sem versionamento, preço (lida em 01/12/2026) | https://docs.railway.com/guides/storage-buckets |
| F24 | Backend S3 do Terraform: `use_lockfile`, `endpoints.s3`, `use_path_style`, credencial por `AWS_*`; `init -migrate-state` e `-reconfigure` (lidas em 01/12/2026) | https://developer.hashicorp.com/terraform/language/backend/s3 e https://developer.hashicorp.com/terraform/cli/commands/init |

Documentos do repositório usados como especificação: `docs/architecture/ADR-0002-hospedagem-railway.md`, `infra/railway/README.md`, `docs/handoff/107.md`, `docs/handoff/94.md`, `docs/handoff/95.md`, `docs/handoff/97.md`, `docs/operations/custos.md` e o `README.md` da raiz.
