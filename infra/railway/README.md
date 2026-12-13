# Infra da Railway (Terraform)

Root module do Terraform que descreve a hospedagem do backend na Railway, conforme o ADR-0002 (`docs/architecture/ADR-0002-hospedagem-railway.md`, PR #101). Um `apply` cria, por ambiente: o projeto, o PostgreSQL 17 com volume, o serviço web ligado ao repositório, as variáveis dos dois serviços e o domínio `*.up.railway.app`. O domínio próprio é opcional (seção [Domínio próprio](#domínio-próprio)).

**`terraform plan`, `apply` e `destroy` são executados só pelo Henrique.** Agentes e o CI ficam em `fmt`, `init -backend=false`, `validate`, `terraform test` (providers simulados) e `tflint`, que não falam com a Railway e não precisam de token. O workflow `.github/workflows/infra.yml` roda os cinco em todo PR que toca `infra/**`. O passo a passo de operação (token, bucket do estado, primeiro `apply`, rollback, backup) está no runbook `docs/operations/railway-runbook.md`.

## Arquivos

| Arquivo | Conteúdo |
|---|---|
| `backend.tf` | Backend `s3` do estado remoto (ADR-0008), em configuração parcial: sem bucket nem credencial |
| `estado/*.s3.tfbackend.example` | Modelos da configuração do backend por ambiente (bucket, endpoint, estilo de URL). O arquivo real, sem `.example`, é ignorado pelo git |
| `versions.tf` | Versão do Terraform e dos providers `terraform-community-providers/railway` (exata) e `hashicorp/random` |
| `providers.tf` | Provider da Railway, sem token em arquivo |
| `variables.tf` | Entradas, com as validações (seed, senha, provedores) |
| `main.tf` | Uma instância do módulo `ambiente` por chave de `var.ambientes` |
| `outputs.tf` | URLs e ids por ambiente; nenhuma saída com segredo |
| `modules/ambiente/` | Os recursos de um ambiente: projeto, `Postgres`, `helinho-web`, variáveis e domínio |
| `tests/validacoes.tftest.hcl` | `terraform test` das validações, com providers simulados |
| `tests/provedores.tftest.hcl` | `terraform test` dos provedores de e-mail e de IA (Fake, Brevo, Off, Anthropic) |
| `tests/push.tftest.hcl` | `terraform test` do push (ADR-0010 §9): padrão por ambiente, precedência, validações e o JSON da conta de serviço só com `Fcm` |
| `tests/auto_deploy.tftest.hcl` | `terraform test` da trava que mantém `producao` sem auto-deploy |
| `tests/sensiveis.tftest.hcl` | `terraform test` do `nonsensitive()` de `local.nomes_web`: as saídas trazem só os nomes das variáveis, nenhum segredo |
| `terraform.tfvars.example` | Modelo de `terraform.tfvars` (o arquivo real é ignorado pelo git) |
| `.terraform.lock.hcl` | Hashes dos providers para `linux_amd64`, `darwin_arm64` e `darwin_amd64`; fica versionado |
| `.tflint.hcl` | Configuração do `tflint` (ruleset `terraform`, preset `recommended`) |

## O que é criado, por ambiente

| Recurso | O que é |
|---|---|
| `railway_project.this` | Projeto `helinho-<ambiente>`, privado, sem PR deploys, com o ambiente padrão renomeado para `<ambiente>` |
| `random_password.postgres` | Senha do banco (32 letras e dígitos), gerada no `apply`; fica só no estado e na Railway |
| `railway_service.postgres` | Serviço `Postgres`, imagem `ghcr.io/railwayapp-templates/postgres-ssl:17` da Railway pela tag da versão maior, sem digest (a que liga o PITR, ADR-0011 §5.2, #527), volume `postgres-dados` em `/var/lib/postgresql/data`. Sem domínio público e sem TCP proxy: só rede privada |
| `railway_variable_collection.postgres` | `POSTGRES_DB`, `POSTGRES_USER`, `POSTGRES_PASSWORD`, `PGDATA` e os espelhos `PGHOST`, `PGPORT`, `PGDATABASE`, `PGUSER`, `PGPASSWORD`. Só esses nomes: as variáveis do PITR ficam fora ([abaixo](#pitr-e-as-variáveis-que-a-railway-grava-no-banco)) |
| `railway_service.web` | Serviço `helinho-web`: repositório GitHub, branch `main`, Dockerfile da raiz; pre-deploy `tini -- dotnet Helinho.Web.dll migrate` (300 s); healthcheck `/health/ready` (120 s); restart `ON_FAILURE` com 5 tentativas |
| `railway_service_domain.web` | Domínio `<subdomínio>.up.railway.app` apontando para a porta 8080 |
| `railway_custom_domain.web` | **Só com `dominio_proprio` preenchido:** o domínio próprio do serviço web, na porta 8080 |
| `railway_variable_collection.web` | Variáveis do serviço web (tabela abaixo) |

O Dockerfile não é indicado por atributo: havendo `Dockerfile` na raiz, a Railway sempre usa ele (ADR-0002 §4.2). Não existe `railway.toml`.

## Validar localmente

```sh
terraform -chdir=infra/railway fmt -check -recursive
terraform -chdir=infra/railway init -backend=false -lockfile=readonly
terraform -chdir=infra/railway validate
(cd infra/railway && tflint --init && tflint --recursive)
terraform -chdir=infra/railway test
```

O lockfile cobre `linux_amd64`, `darwin_arm64` e `darwin_amd64`. Num contêiner Linux em Mac com Apple Silicon (`linux_arm64`), o `init -lockfile=readonly` falha: rode o contêiner com `--platform linux/amd64`.

O `terraform test` roda os arquivos de `tests/` com os dois providers simulados (`mock_provider`): só planeja em memória, sem token e sem falar com a Railway. É ele que exercita as validações de `variables.tf`, o caso com produção ligada e os provedores de e-mail e de IA. Chaves e segredos dos testes são sintéticos.

O CI (`.github/workflows/infra.yml`, primeiro parágrafo) roda também o `terraform test`, desde a #318. Ele não roda scanner de configuração (`trivy`/`checkov`), porque os dois não têm regras conhecidas para o provider da Railway. A exceção está no ADR-0002 §13 (Issue #328) e é revista quando o Terraform declarar recurso de nuvem coberto por eles. O bucket do estado remoto (#317, ADR-0008) não conta: é criado à mão, fora do Terraform.

Requer Terraform `>= 1.16.0, < 1.18.0` e, para o lint, `tflint` `>= 0.66`. O `--recursive` inclui `modules/ambiente`.

O `validate` não recebe valores de variável: as validações de `variables.tf` só rodam no `plan`. Por construção, a configuração é a mesma com produção ligada ou desligada, porque `producao` é só outra chave do mesmo `for_each`, em outro estado.

O `init -backend=false` ignora o bloco `backend`: o CI, o `validate`, o `terraform test` (estado em memória) e o `tflint` não falam com o bucket e não precisam de credencial.

## Variáveis de entrada

Tudo tem padrão, menos `seed_password` e `seed_student_password`. Valores sem segredo vão em `terraform.tfvars` (copie de `terraform.tfvars.example`); segredo vai em variável de ambiente, só no shell do Terraform.

| Variável | Obrigatória? | Sensível? | De onde vem | Padrão |
|---|---|---|---|---|
| `RAILWAY_TOKEN` (ambiente, não é variável do Terraform) | sim | sim | token de **workspace** criado no painel da Railway | — |
| `seed_password` | sim, enquanto algum ambiente tiver `seed_enabled` | sim | `TF_VAR_seed_password`; você escolhe (16+ caracteres, com minúscula, maiúscula, dígito e símbolo) | sem padrão |
| `seed_student_password` | sim, enquanto algum ambiente tiver `seed_enabled` | sim | `TF_VAR_seed_student_password`; mesma regra de força da `seed_password` e **diferente** dela. É a senha dos alunos, a que vai para o desenvolvedor Unity | sem padrão |
| `workspace_id` | só se o token enxergar mais de um workspace | não | painel da Railway | `null` |
| `ambientes` | não | não | `terraform.tfvars` | só `homologacao`, com seed ligado |
| `repositorio` | não | não | `terraform.tfvars` | este repositório |
| `branch` | não | não | `terraform.tfvars` | `main` |
| `auto_deploy` | não | não | `terraform.tfvars` | `false` |
| `regiao` | não | não | `terraform.tfvars` | `us-east4-eqdc4a` (não mude com o banco criado, ver abaixo) |
| `serverless` | não | não | `terraform.tfvars` | `false` |
| `postgres_imagem` | não | não | `terraform.tfvars` | `ghcr.io/railwayapp-templates/postgres-ssl:17` (só a tag da versão maior, sem digest: o PITR recusa digest, #527) |
| `variaveis_web` | não | não | `terraform.tfvars` | tabela abaixo |
| `brevo_api_key` | só com `Email__Provider = "Brevo"`; só é enviada com ele | sim | `TF_VAR_brevo_api_key`; painel da Brevo | vazio |
| `brevo_webhook_secret` | não; preenchido, exige 32 caracteres ou mais | sim | `TF_VAR_brevo_webhook_secret`; você gera | vazio (webhook desligado) |
| `ai_api_key` | só com provedor de IA efetivo `Anthropic`; só é enviada ao ambiente com esse provedor | sim | `TF_VAR_ai_api_key`; console da Anthropic | vazio |
| `fcm_service_account_json` | só com provedor de push efetivo `Fcm`; só é enviado ao ambiente com esse provedor | sim | `TF_VAR_fcm_service_account_json`; JSON da chave da conta de serviço do Firebase, numa linha (`docs/operations/push-runbook.md`) | vazio |

A senha do banco não é variável: o Terraform gera.

Mudar `regiao` com o banco já criado é aplicado no lugar e reimplanta o `Postgres`; o efeito sobre o volume não foi verificado. Não mude sem backup.

### E-mail, IA e push em `variaveis_web`

Nenhuma destas é segredo. Valor vazio não é enviado à Railway, e a aplicação usa o padrão dela.

| Chave | Padrão | Obrigatória quando | Regra |
|---|---|---|---|
| `Email__Provider` | `Fake` | — | `Fake` ou `Brevo` |
| `Email__DailyLimit` | `300` | — | 0 a 100000; `0` = sem teto (ADR-0003 D7) |
| `Brevo__SenderEmail` | vazio | `Email__Provider = "Brevo"` | e-mail válido |
| `Brevo__SenderName` | vazio | `Email__Provider = "Brevo"` | até 70 caracteres |
| `App__PublicBaseUrl` | vazio | `Email__Provider = "Brevo"`, em ambiente sem `dominio_proprio` | `https://<host>`, sem caminho nem barra final |
| `Ai__Provider` | `Fake` em `homologacao`, `Off` em `producao` (ADR-0004 D9) | — | `Off`, `Fake` ou `Anthropic`; `ambientes.<nome>.ai_provider` vence este valor, e em `producao` `Anthropic` só liga por ele |
| `Ai__Model` | vazio | provedor de IA efetivo `Anthropic` | identificador exato do modelo, sem apelido `latest` |
| `Ai__TimeoutSeconds` | `90` | — | 5 a 300 |
| `Ai__DailyQuotaPerAdmin` | `60` | — | 1 a 10000 |
| `Ai__DailyGlobalLimit` | `300` | — | 1 a 100000 |
| `Push__Provider` | `Fake` em `homologacao`, `Off` em `producao` (ADR-0010 §9) | — | `Off`, `Fake` ou `Fcm`; `ambientes.<nome>.push_provider` vence este valor, e em `producao` `Fcm` só liga por ele |
| `Push__Fcm__ProjectId` | vazio | provedor de push efetivo `Fcm` | id do projeto Firebase: `^[a-z][a-z0-9-]{4,28}[a-z0-9]$` |

Os limites inferiores e o prazo de 5 a 300 s vêm dos ADRs; os tetos de 10000 e 100000 só barram erro de digitação.

### Variáveis que o serviço web recebe

| Variável na Railway | Valor | Origem |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Staging` em `homologacao`, `Production` em `producao` | fixo pelo nome do ambiente (`main.tf`); não há como pedir `Development` |
| `PORT` | `8080` | fixo; é a porta do domínio e do healthcheck |
| `Proxy__TrustForwardedHeaders` | `true` | fixo |
| `ConnectionStrings__Default` | `Host=${{Postgres.PGHOST}};Port=…;Database=…;Username=…;Password=${{Postgres.PGPASSWORD}};Timeout=5;Command Timeout=30` | montada no módulo por referência; a Railway resolve no deploy. O valor resolvido contém a senha do banco. O pool (`Maximum Pool Size=40`) e `No Reset On Close=true` vêm do código (`WithPoolDefaults`, ADR-0011 §6); valor explícito aqui prevalece |
| `Seed__Enabled` | `true` | só quando `seed_enabled`; só é aceito em `homologacao` |
| `HELINHO_SEED_PASSWORD` | `seed_password` (master e administradores) | idem |
| `HELINHO_SEED_STUDENT_PASSWORD` | `seed_student_password` (alunos) | idem |
| `Api__Auth__TokenLifetime`, `…MaxFailedAttempts`, `…LockoutDuration`, `…LoginRateLimit`, `…LoginRateWindow` | `08:00:00`, `5`, `00:15:00`, `10`, `00:01:00` | `variaveis_web` |
| `Email__Provider`, `Email__DailyLimit` | `Fake`, `300` | `variaveis_web` |
| `Ai__Provider` | `Fake` em `homologacao`, `Off` em `producao` | `ambientes.<nome>.ai_provider`, se preenchido; senão `variaveis_web`; senão o padrão do ambiente (`main.tf`) |
| `Ai__TimeoutSeconds`, `Ai__DailyQuotaPerAdmin`, `Ai__DailyGlobalLimit` | `90`, `60`, `300` | `variaveis_web` |
| `Push__Provider` | `Fake` em `homologacao`, `Off` em `producao` | `ambientes.<nome>.push_provider`, se preenchido; senão `variaveis_web`; senão o padrão do ambiente (`main.tf`) |
| `Push__Fcm__ProjectId` | não enviada enquanto vazia | `variaveis_web` |
| `Push__Fcm__ServiceAccountJson` | só com o provedor de push efetivo `Fcm`; nunca vazia | `fcm_service_account_json`. Exportado com outro provedor, o JSON fica no shell e não vai à Railway |
| `Brevo__SenderEmail`, `Brevo__SenderName`, `Ai__Model` | não enviadas enquanto vazias | `variaveis_web` |
| `App__PublicBaseUrl` | `https://<dominio_proprio>` quando o ambiente tem domínio próprio; não enviada sem domínio | `variaveis_web`, se preenchida (vence o domínio); senão `ambientes.<nome>.dominio_proprio` |
| `Brevo__WebhookSecret` | não enviada enquanto vazia | `brevo_webhook_secret` |
| `DataProtection__CertificatePfxBase64`, `DataProtection__CertificatePassword` | certificado X.509 que cifra em repouso as chaves do Data Protection (ADR-0011 §5.6); obrigatório em `producao`, não enviado sem ele na homologação | `data_protection_certificados.<ambiente>` (`pfx_base64`, `senha`): só o do ambiente desta execução. Geração e rotação em `docs/operations/railway-runbook.md` 8.11 |
| `DataProtection__PreviousCertificatePfxBase64`, `DataProtection__PreviousCertificatePassword` | só durante a rotação: o certificado anterior, que só decifra | `data_protection_certificados.<ambiente>` (`anterior_pfx_base64`, `anterior_senha`) |
| `Brevo__ApiKey`, `Ai__ApiKey` | só com `Email__Provider = "Brevo"` e só com o provedor de IA efetivo `Anthropic`, respectivamente; nunca vazias | `brevo_api_key`, `ai_api_key`. Exportada com outro provedor, a chave fica no shell e não vai à Railway (Issue #350) |

`variaveis_web` é um objeto fechado: só as chaves declaradas em `variables.tf` chegam à Railway. Chave fora da lista não dá erro: o Terraform a descarta em silêncio, inclusive um nome com erro de digitação (`{ AllowedHosts = "*" }` planeja sem erro e não chega ao serviço), então confira no `plan` os nomes enviados. Variável nova entra por PR. De propósito, **não** são definidas `ASPNETCORE_FORWARDEDHEADERS_ENABLED` nem `AllowedHosts` (o healthcheck da Railway chega com `Host: healthcheck.railway.app`).

O provider marca todo valor de variável como sensível: o `plan` mostra os nomes e esconde os valores, inclusive os que não são segredo.

### Validações

O `plan` falha, antes de falar com a Railway, quando:

- algum ambiente diferente de `homologacao` tem `seed_enabled = true`;
- o nome do ambiente não é `homologacao` nem `producao`;
- `dominio_proprio` não é só um nome de host em minúsculas (tem `https://`, barra, porta, curinga, maiúscula ou um rótulo só);
- o seed está ligado e `seed_password` ou `seed_student_password` está ausente ou é fraca, ou as duas são iguais;
- `Email__Provider` não é `Fake` nem `Brevo`;
- `Email__Provider` é `Brevo` e falta `brevo_api_key`, `Brevo__SenderEmail`, `Brevo__SenderName` ou a `App__PublicBaseUrl` efetiva (a explícita ou, na falta dela, o `dominio_proprio` de **cada** ambiente);
- `Brevo__SenderEmail` não é um e-mail, `Brevo__SenderName` passa de 70 caracteres ou `App__PublicBaseUrl` não é `https://<host>` (tem `http://`, caminho, barra final, query, usuário ou maiúscula), mesmo com `Fake`;
- `brevo_webhook_secret` está preenchido com menos de 32 caracteres;
- `Ai__Provider` ou `ambientes.<nome>.ai_provider` não é `Off`, `Fake` nem `Anthropic`;
- o provedor de IA efetivo do ambiente é `Anthropic` e falta `ai_api_key` ou `Ai__Model`, ou o modelo contém `latest` (em qualquer caixa e posição);
- o ambiente é `producao`, `variaveis_web.Ai__Provider` é `Anthropic` e `ambientes.producao.ai_provider` não está preenchido (a IA paga em produção só liga pelo campo do ambiente);
- `Push__Provider` ou `ambientes.<nome>.push_provider` não é `Off`, `Fake` nem `Fcm`;
- o provedor de push efetivo do ambiente é `Fcm` e falta `Push__Fcm__ProjectId` ou `fcm_service_account_json`;
- `Push__Fcm__ProjectId` está preenchido fora do formato de id de projeto Firebase (6 a 30 caracteres, minúsculas, dígitos e hífen, começando por letra e sem hífen no fim);
- `fcm_service_account_json` está preenchido e não é um objeto JSON com `"type": "service_account"`, `client_email` e `private_key` (a mensagem nunca mostra o valor);
- o ambiente é `producao`, `variaveis_web.Push__Provider` é `Fcm` e `ambientes.producao.push_provider` não está preenchido (como a IA paga);
- `Email__DailyLimit`, `Ai__TimeoutSeconds`, `Ai__DailyQuotaPerAdmin` ou `Ai__DailyGlobalLimit` não é inteiro ou está fora da faixa;
- uma chave ou segredo tem espaço, quebra de linha ou caractere fora do ASCII visível (erro comum ao colar);
- `postgres_imagem` não é exatamente `ghcr.io/railwayapp-templates/postgres-ssl:17` (imagem oficial `postgres`, outra major, tag com minor ou digest: a Railway recusa o PITR com digest, #527).

As regras de e-mail repetem no `plan` o que a aplicação recusa na subida (`EmailOptions`, PR #211): sem elas o erro só apareceria como deploy derrubado. `Off` e `Fake` nunca exigem nem recebem chave.

`null` explícito vale o padrão da variável (`nullable = false`) e passa pelas mesmas validações. Só `workspace_id`, `seed_password` e `seed_student_password` aceitam `null`, que neles quer dizer "não definido".

### Atualizar a imagem do PostgreSQL

A imagem é a `postgres-ssl` da Railway (feita sobre a oficial, com TLS e o pgBackRest do PITR), pela tag da versão maior `17`, **sem digest**. Até 13/12/2026 ela era fixada também por digest (#471); ao ligar o PITR, a Railway recusou: *"Point-in-time recovery needs the image on its major version tag so it keeps receiving Railway's updates"* (#527). A tag `17` é reconstruída pela Railway com frequência; com ela, a versão menor do PostgreSQL 17 e as correções da imagem chegam quando o serviço `Postgres` reimplanta, sem mudança no repositório.

- **Versão menor:** atualiza sozinha dentro da 17 a cada reimplantação do `Postgres`, **qualquer que seja o motivo** (mudança de variável, ligar o PITR, restart). Faça backup de volume antes de toda reimplantação planejada do banco, não só antes de trocar a imagem, e anote a versão em uso depois (`SELECT version();`) no `ambientes.md`. Confira a versão em uso na aba de deploy do serviço ou com `SELECT version();`.
- **Outra major** (18 ou acima) é Issue própria (ADR-0011 §5.7): a validação de `postgres_imagem` só aceita a tag `17`.
- O `plan` não detecta reconstrução da tag: a referência no estado é a mesma. Trocar a imagem de lugar (outra major) reimplanta o serviço `Postgres`: `pg_dump` e backup de volume antes (`railway-runbook.md` 8.4 e 8.3), `plan` conferido e só então `apply`. Só o Henrique roda `plan` e `apply`.

### PITR e as variáveis que a Railway grava no banco

Ligar o PITR no painel grava no serviço `Postgres` as variáveis do bucket (`WAL_ARCHIVE_BUCKET`, `WAL_ARCHIVE_ENDPOINT`, `WAL_ARCHIVE_REGION`, `WAL_ARCHIVE_PATH`, `WAL_ARCHIVE_KEY`, `WAL_ARCHIVE_SECRET` e afins); a restauração usa `WAL_RECOVER_FROM_*` e `POSTGRES_RECOVERY_TARGET_*`. Os nomes vêm dos scripts da imagem (repositório `railwayapp-templates/postgres-ssl`); a lista exata é conferida no ensaio da homologação (ADR-0011 §13, item 3).

O Terraform não apaga nem reescreve essas variáveis, conferido no código da tag `v0.6.3` do provider (`internal/provider/resource_variable_collection.go`):

- a leitura guarda só os nomes que já estão no estado, então variável criada fora não aparece no `plan`;
- a atualização grava só os nomes da configuração (sem o `replace`, que apagaria as demais) e apaga só os nomes que saíram da configuração;
- destruir a coleção apaga só os nomes dela.

A garantia depende de o Terraform nunca declarar um desses nomes: `tests/postgres.tftest.hcl` falha se a coleção do banco tiver qualquer nome além dos nove `POSTGRES_*` e `PG*`. Atualizar o provider (L7) exige conferir de novo esse comportamento.

Nenhuma credencial do bucket do PITR passa pelo Terraform: ela nasce e fica na Railway, fora do estado e do `plan`. Se um dia passar, entra como variável `sensitive`, na lista de [Estado](#estado) e na rotação do runbook (8.7 e 8.10).

## Saídas

| Saída | Conteúdo |
|---|---|
| `url_publica` | `https://<subdomínio>.up.railway.app`, por ambiente |
| `url_api` | a URL pública com `/api`, por ambiente |
| `dns_dominio_proprio` | por ambiente: os registros a cadastrar no DNS (`tipo`, `nome`, `zona`, `valor`); lista vazia sem domínio próprio |
| `ambientes` | por ambiente: `projeto_id`, `ambiente_id`, nome e id dos serviços, os nomes das variáveis enviadas ao web, `url_base_app` (o valor de `App__PublicBaseUrl`; vazio = não enviada), `provedor_email`, `provedor_ia` e `provedor_push` |

Nenhuma saída carrega segredo: das chaves, do segredo do webhook e do JSON do Firebase só aparece o **nome** da variável, quando enviada. A senha do banco se lê no painel (variável `PGPASSWORD` do serviço `Postgres`) quando o runbook precisar dela.

## Para ligar a Brevo

Hoje o e-mail sobe em `Fake` e nada é enviado. Para ligar o envio real (ADR-0003; conta, domínio e chave no runbook `docs/operations/brevo-runbook.md`, PR #208):

1. Na Brevo: autentique o domínio do remetente e crie a chave de API.
2. Em `terraform.tfvars`, preencha o remetente e a URL pública e, por último, troque o provedor:

   ```hcl
   variaveis_web = {
     Email__Provider    = "Brevo"
     Brevo__SenderEmail = "nao-responda@example.org" # remetente de um domínio autenticado na Brevo
     Brevo__SenderName  = "Universo do Hélinho · FUNDHAS" # proposta M4 do runbook da Brevo; até 70 caracteres
     App__PublicBaseUrl = "https://paineladm.example.org" # dispensável se o ambiente tiver dominio_proprio
   }
   ```

3. No shell do Terraform, exporte a chave sem deixá-la no histórico:

   ```sh
   read -rs TF_VAR_brevo_api_key && export TF_VAR_brevo_api_key
   ```

4. `terraform plan` e `terraform apply`. O `apply` muda `railway_variable_collection.web` e **reimplanta o serviço web** (L4); a aplicação valida as opções na subida.
5. Confira com `terraform output ambientes`: `provedor_email = "Brevo"` e `Brevo__ApiKey` na lista de variáveis.

`Email__DailyLimit` já vai com `300`, o teto do plano gratuito (D7); ao contratar um plano pago, mude para o novo teto. **`"0"` tira o teto do nosso lado:** o volume, e o custo num plano pago, passam a depender só da Brevo. `variaveis_web` é um objeto só: mantenha no mesmo bloco as chaves que já tiver preenchido.

**Webhook (opcional, depois).** Gere um segredo de 32 caracteres ou mais (por exemplo `openssl rand -hex 32`), exporte-o em `TF_VAR_brevo_webhook_secret` do mesmo jeito e aplique. Na Brevo, cadastre-o como cabeçalho próprio `X-Helinho-Webhook-Secret` do webhook (ADR-0003 §12). Sem a variável, a rota do webhook não existe na aplicação.

Para voltar atrás: `Email__Provider = "Fake"` e `apply`. A chave pode ficar exportada; com `Fake` ela sai de `railway_variable_collection.web`; depois do `apply`, confira no painel da Railway que `Brevo__ApiKey` não está mais no serviço.

## Para ligar o Claude Haiku

Hoje a IA sobe em `Fake` na homologação (sugestões fictícias, sem chave) e em `Off` na produção. Para ligar o provedor real (ADR-0004), depois do aval da contratante (D8):

1. No console da Anthropic: crie a chave de API e defina o limite de gasto mensal.
2. Em `terraform.tfvars`, ligue o provedor **no bloco do ambiente** e ponha o modelo em `variaveis_web`:

   ```hcl
   ambientes = {
     homologacao = { seed_enabled = true, ai_provider = "Anthropic" }
   }
   variaveis_web = {
     Ai__Model = "claude-haiku-5-5" # exemplo de 22/11/2026; confira o identificador no dia
   }
   ```

3. No shell do Terraform:

   ```sh
   read -rs TF_VAR_ai_api_key && export TF_VAR_ai_api_key
   ```

4. `terraform plan` e `terraform apply`. O `apply` **reimplanta o serviço web**.
5. Confira com `terraform output ambientes`: `provedor_ia = "Anthropic"`, com `Ai__ApiKey` e `Ai__Model` na lista de variáveis.

`ambientes.<nome>.ai_provider` vale só para aquele ambiente: trocar o bloco para `ambientes = { producao = {} }` no mesmo arquivo deixa a produção em `Off` e sem a chave, mesmo com `TF_VAR_ai_api_key` exportada. `variaveis_web.Ai__Provider = "Anthropic"` ainda funciona na homologação, mas o `plan` o recusa em `producao`: lá a IA paga só liga por `ambientes.producao.ai_provider = "Anthropic"`. Prazo e cotas já vão com os padrões da D6 (`90`, `60`, `300`). Para desligar a IA: `ai_provider = "Off"` no ambiente, que não exige chave; a chave deixa de ser enviada no `apply`.

As duas chaves ficam em texto no estado do Terraform (seção [Estado](#estado)). O estado fica em bucket cifrado, com acesso restrito e separado por ambiente (ADR-0008); quem tem a chave do bucket lê as chaves.

## Para ligar o push (FCM)

Hoje o push sobe em `Fake` na homologação (nada sai do servidor) e em `Off` na produção (ADR-0010 §9). O passo a passo do Firebase, da conta de serviço e da chave do APNs está em `docs/operations/push-runbook.md`; aqui fica só a parte do Terraform.

1. Em `terraform.tfvars`, ligue o provedor **no bloco do ambiente** e ponha o id do projeto em `variaveis_web`:

   ```hcl
   ambientes = {
     homologacao = { seed_enabled = true, push_provider = "Fcm" }
   }
   variaveis_web = {
     Push__Fcm__ProjectId = "projeto-sintetico" # id do projeto Firebase, não o nome de exibição
   }
   ```

2. No shell do Terraform, copie o JSON do gerenciador de senhas e exporte-o numa linha. O `jq -c` junta as linhas (o `\n` da chave privada continua escapado dentro do texto); `read -rs` não é usado aqui porque a entrada do terminal do macOS pode cortar uma linha colada com mais de 1024 caracteres, e o JSON passa disso:

   ```sh
   export TF_VAR_fcm_service_account_json="$(pbpaste | jq -c .)" && pbcopy </dev/null
   jq -r .type <<<"$TF_VAR_fcm_service_account_json" # deve imprimir service_account
   ```

3. `terraform plan` e `terraform apply`. O `apply` **reimplanta o serviço web**, e a aplicação valida as opções `Push` na subida.
4. Confira com `terraform output ambientes`: `provedor_push = "Fcm"`, com `Push__Fcm__ProjectId` e `Push__Fcm__ServiceAccountJson` na lista de variáveis.

`ambientes.<nome>.push_provider` vale só para aquele ambiente: com `ambientes = { producao = {} }` no mesmo arquivo, a produção fica em `Off` e sem o JSON, mesmo com `TF_VAR_fcm_service_account_json` exportada. `variaveis_web.Push__Provider = "Fcm"` é recusado em `producao`. Para desligar: `push_provider = "Fake"` ou `"Off"` no ambiente; o JSON deixa de ser enviado no `apply`.

## Domínio próprio

Opcional e desligado por padrão. Em `terraform.tfvars`:

```hcl
ambientes = {
  homologacao = { seed_enabled = true, dominio_proprio = "paineladm.example.org" }
}
```

Com o campo preenchido, o módulo cria `railway_custom_domain.web` e `App__PublicBaseUrl` passa a valer `https://paineladm.example.org`. Para outro valor, defina `variaveis_web.App__PublicBaseUrl`: o valor explícito vence. Quem lê essa variável são as opções de e-mail da aplicação (PR #211), que a exigem com `Email__Provider = "Brevo"`. O domínio `*.up.railway.app` continua existindo, e `url_publica` e `url_api` continuam apontando para ele.

Depois do `apply`, `terraform output dns_dominio_proprio` traz os dois registros que a Railway exige: o `CNAME` do host e o `TXT` de verificação de posse. O `TXT` vai para o DNS público e não é segredo. `nome` é relativo à `zona`. O passo a passo (ordem em relação ao primeiro deploy, DNS, `dig`, certificado) está em `docs/operations/railway-dominio.md`.

Schema do `railway_custom_domain` no provider 0.6.3, conferido com `terraform providers schema -json` e no código da tag `v0.6.3` (`internal/provider/resource_custom_domain.go`):

| Atributo | Tipo | Observação |
|---|---|---|
| `domain`, `environment_id`, `service_id` | obrigatórios | mudar qualquer um **recria** o recurso; os registros DNS mudam junto |
| `target_port` | opcional | atualizado no lugar; aqui é sempre 8080 |
| `host_label`, `zone`, `dns_record_value` | computados | o registro que aponta o host para a Railway. O provider não devolve o tipo: a documentação da Railway diz `CNAME` |
| `verification_host_label`, `verification_record_value` | computados | o registro `TXT` de verificação |
| `id`, `project_id` | computados | |

Acrescentar o domínio a um ambiente que já existe muda `railway_variable_collection.web` (entra `App__PublicBaseUrl`): pelo L4, esse `apply` reimplanta o serviço web. A aplicação não restringe o host (`AllowedHosts` é `*`) e nada precisa mudar nela.

## Deploy contínuo (`auto_deploy`)

O provider não tem atributo para ligar ou desligar o auto-deploy. Com `auto_deploy = false` (padrão), o serviço web recebe o watch pattern `/.auto-deploy-desligado`, que nenhum arquivo do repositório casa: a Railway ignora os pushes e a publicação é manual, pelo painel (`Cmd+K` → **Deploy Latest Commit**). Não crie arquivo com esse nome na raiz do repositório.

Com `auto_deploy = true` a lista fica vazia e todo push em `main` implanta, menos em `producao` (seção Produção, abaixo). Ative também **Wait for CI** nas configurações do serviço, que o provider não alcança: com ele a Railway só publica depois de `validate` e `security` verdes no commit (o `validate.yml` roda também em push na `main`, Issue #225; passo a passo no runbook, 5.8). Não é uma barreira contra o código ruim que já entrou: quem segura isso antes do merge é a proteção da `main` (ADR-0002 §7.5).

A homologação roda com `auto_deploy = true` no `terraform.tfvars` (ADR-0002 §7.5, decisão D3). O padrão da variável continua `false`.

## Produção

`producao` existe no código e nasce desligada: o padrão de `ambientes` só tem `homologacao`. Declarar a chave `producao`, no estado de produção, cria outro projeto Railway (`helinho-producao`) com o mesmo módulo. Produção é um estado à parte: `ambientes` só com `producao`, `estado/producao.s3.tfbackend` e a chave do bucket de produção (ADR-0008); o `plan` recusa os dois ambientes no mesmo estado. Antes disso o ADR-0002 §5.2 exige ADR próprio para dado real, resposta sobre região e fornecedores e teto de gasto. O seed é recusado em produção.

`auto_deploy` é uma variável única do root, e o `true` que a homologação usa não vale para a produção: em `producao` o Terraform nunca liga o auto-deploy, qualquer que seja o valor da variável (`main.tf`), e a publicação é manual. A trava só cobre o que o Terraform controla: o que for ligado à mão no painel da Railway fica fora dela. Ligar auto-deploy em produção exige ADR e mudança de código (ADR-0002 §7.5 e §12, D1, item 6). O caso está em `tests/auto_deploy.tftest.hcl`.

Provedores em produção: a IA nasce em `Off` e só liga com `ambientes.producao.ai_provider = "Anthropic"` (o `Anthropic` de `variaveis_web` é recusado ali). O push nasce em `Off` e só liga com `ambientes.producao.push_provider = "Fcm"`, e só depois do contrato de tratamento com a FUNDHAS (ADR-0010 §11). **O e-mail nasce em `Fake` e o Terraform não barra isso:** com `Fake`, convite e redefinição de senha não chegam a ninguém (ADR-0003 §7). Ligue a Brevo antes de abrir a produção a usuários.

Antes de produção, com dado real: o `migrate` do pre-deploy usa a mesma connection string do serviço, com `Command Timeout=30`. Uma migração com um comando acima de 30 s falha, mesmo com os 300 s do pre-deploy. Não pesa com dado sintético; ajuste o timeout ou divida a migração.

## Limitações do provider comunitário e contornos

Provider `terraform-community-providers/railway` 0.6.3, conferido no código da tag `v0.6.3` e com `terraform providers schema -json`.

| # | Limitação | Contorno |
|---|---|---|
| L1 | Não cria PostgreSQL gerenciado nem por template | Serviço com a imagem `postgres-ssl:17` da Railway e volume, declarado aqui |
| L2 | Não tem atributo de auto-deploy; conectar o repositório cria o gatilho da branch | Watch pattern que nunca casa (seção acima). Plano B: botão **Disable** de auto-deploy no painel |
| L3 | `railway_service` não tem `environment_id`: configuração e volume são lidos e gravados só no ambiente padrão do projeto | Um projeto por ambiente, com o ambiente padrão renomeado. `railway_environment` não é usado |
| L4 | Criar ou mudar `railway_variable_collection`, ou mudar o `railway_service`, **reimplanta** o serviço | Todo `apply` com mudança é um deploy; rode em horário combinado |
| L5 | Só aceita token de conta ou de workspace (`Authorization: Bearer`) | Token de workspace em `RAILWAY_TOKEN`. A CLI da Railway usa esse mesmo nome para token de projeto: não rode a CLI no shell do Terraform |
| L6 | Tamanho do volume é somente leitura | Vale o padrão do plano da conta |
| L7 | Versão 0.x, com remoções entre versões | Versão exata em `versions.tf` e lockfile versionado |
| L8 | O serviço só entra no estado no fim da criação. Se o `apply` falhar no meio (volume, conexão do repositório, leitura), o serviço fica criado na Railway e fora do estado | Apague o serviço órfão no painel antes de repetir o `apply` |
| L9 | Mudar `workspace_id` ou o nome do ambiente recria o projeto; mudar `project_id` recria os serviços | O `prevent_destroy` do serviço `Postgres` faz o `plan` falhar em vez de apagar o banco |
| L10 | `subdomain` é obrigatório e único em toda a Railway | Padrão `helinho-<ambiente>`; se já existir, defina `ambientes.<nome>.subdominio` |
| L11 | Não configura limite de CPU e memória, agenda de backup do volume, alerta de gasto nem Wait for CI | Cliques no painel, descritos no runbook |
| L12 | `railway_custom_domain` só lê o primeiro registro DNS que a Railway devolve e falha na leitura (`Unable to find custom domain`) se o domínio for apagado pelo painel | Não apague o domínio pelo painel; para tirá-lo, esvazie `dominio_proprio` e aplique. Curinga (`*.`) é recusado pela validação, porque exige registros que o provider não expõe |

O serviço `Postgres` tem `prevent_destroy`. Destruir a homologação de propósito exige remover essa linha em um commit; o runbook descreve.

**O `prevent_destroy` não protege o volume contra edição do serviço.** No provider 0.6.3 o volume é um bloco do `railway_service`, não um recurso próprio: remover o bloco `volume` do serviço `Postgres` é uma atualização no lugar, e nela o provider apaga o volume (e os dados do banco) sem recriar o serviço. No `plan` isso aparece como atualização no lugar do serviço, com o `volume` removido, e não como destruição. Nunca aplique um plano que remova esse bloco.

## Antes do primeiro `apply`

O healthcheck do serviço web aponta para `/health/ready`, rota criada pelo PR #104. **Esse PR precisa estar na `main` antes do primeiro `apply`** (está desde 19/11/2026): sem ele a rota não existe, o healthcheck não recebe 200 dentro dos 120 s e todo deploy do `helinho-web` falha.

O pre-deploy `tini -- dotnet Helinho.Web.dll migrate` depende do Dockerfile (PR #105) e do comando `migrate` (PR #102), que já estão na `main`.

## Estado

O estado (`terraform.tfstate`) guarda **em texto**:

- a senha do PostgreSQL (`random_password.postgres` e a variável `POSTGRES_PASSWORD`);
- as senhas do seed (`HELINHO_SEED_PASSWORD` e `HELINHO_SEED_STUDENT_PASSWORD`);
- as chaves da Brevo e do provedor de IA e o segredo do webhook (`Brevo__ApiKey`, `Ai__ApiKey`, `Brevo__WebhookSecret`), quando enviados (as duas chaves, só com o provedor que as usa);
- o JSON da conta de serviço do Firebase (`Push__Fcm__ServiceAccountJson`), só com o push em `Fcm`.

Quem lê o estado lê todos esses segredos. Desde o ADR-0008 (Issue #317) ele fica num **Storage Bucket da Railway, um por ambiente**, com lock (`use_lockfile`) e criptografia em repouso:

- **Um estado por ambiente.** `ambientes` aceita exatamente uma chave; o `plan` recusa `homologacao` e `producao` juntas. Cada ambiente tem projeto Railway de estado, bucket, chave e `estado/<ambiente>.s3.tfbackend` próprios. Produção nunca usa o bucket nem a chave de homologação.
- **Sem credencial em arquivo.** A chave do bucket vem só de `AWS_ACCESS_KEY_ID` e `AWS_SECRET_ACCESS_KEY`, no shell do Terraform. O `.s3.tfbackend` só tem bucket, endpoint e estilo de URL, e é ignorado pelo git.
- **Init com backend** (só o Henrique): `terraform -chdir=infra/railway init -backend-config=estado/homologacao.s3.tfbackend`. Com `-migrate-state`, copia para o bucket um estado local de antes do ADR-0008.
- **Sem versões no bucket:** o backup cifrado com `age` depois de cada `apply` é o histórico do estado.

Criar o bucket, migrar, conferir a migração e o lock, apagar as cópias locais e o que fazer se o estado ou um plano vazar: runbook, seções 5.1, 5.7, 8.9 e 8.10.

O plano salvo com `terraform plan -out=<arquivo>` guarda os mesmos valores. O `.gitignore` bloqueia `*.tfplan` e `tfplan`: use um desses nomes e apague o arquivo depois do `apply`.

## Atualizar um provider

PR `chore` próprio, sem recurso junto: mude a versão em `versions.tf` (e em `modules/ambiente/versions.tf`), rode `terraform init -upgrade -backend=false` e regenere o lockfile com

```sh
terraform -chdir=infra/railway providers lock \
  -platform=linux_amd64 -platform=darwin_arm64 -platform=darwin_amd64
```
