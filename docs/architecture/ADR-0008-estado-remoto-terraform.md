# ADR-0008 — Estado remoto do Terraform: um bucket da Railway por ambiente

**Data:** 01/12/2026 · **Status:** aceito · **Decisor:** Henrique (decisão delegada em 01/12/2026, ADR-0007: "tome todas as decisões"; tomada pelo agente da Issue #317)
**Issue:** #317 · **Base:** ADR-0002 §10.3 (decisão D2) e §13; ADR-0007 §6 (fornecedor novo exige ADR)

**Nível de arquitetura:** `clean`. Este ADR não muda o nível; trata só de `infra/railway/`.

**Substitui:** a decisão A do ADR-0002 §10.3 (estado local com backup cifrado) e a linha "Nunca usar estado local" do ADR-0002 §13. O resto do ADR-0002 continua valendo.

---

## 1. Contexto

O estado do Terraform guarda em texto puro, sem cifra, a senha do PostgreSQL (`random_password.postgres`), `seed_password`, `seed_student_password` e, quando definidas, `brevo_api_key`, `brevo_webhook_secret` e `ai_api_key`, além dos ids do projeto, do ambiente e dos serviços. O `sensitive = true` só esconde os valores na tela. O `terraform.tfstate.backup` e todo plano salvo com `plan -out` guardam os mesmos valores.

O ADR-0002 aceitou o estado local (D2, 22/11/2026) como exceção à regra da casa, só com um operador e só em homologação. O arquivo local não tem lock nem histórico, fica no disco de quem roda o Terraform e some num `git clean -x`. A revisão do PR #100 pediu backend remoto antes de produção, de um segundo operador ou de `apply` em CI. Nenhum `apply` foi feito até a data deste ADR (`docs/operations/ambientes.md` ainda está "a preencher").

## 2. Opções

| Opção | Lock | Criptografia em repouso | Versões do estado | Quem acessa | Custo | Contra |
|---|---|---|---|---|---|---|
| **A. Bucket S3-compatível da Railway, um por ambiente** (escolhida) | `use_lockfile` (arquivo `.tflock` criado com `If-None-Match: *`, aceito pelo armazenamento da Railway) | sim, sempre ligada [F1, F2] | não: a Railway ainda não oferece versionamento de objeto [F1]; o backup cifrado do `age` cobre | quem é membro do workspace e enxerga o projeto do estado; quem tem a chave do bucket | US$ 0,015 por GB-mês, operações e egress grátis [F1]: o estado tem poucos KB, menos de US$ 0,01 por mês | lock e estilo de URL não testados contra a Railway (conferidos no primeiro `init`, runbook 8.9) |
| B. HCP Terraform, plano gratuito | sim | sim | sim | quem tem conta na organização | zero até 500 recursos | fornecedor novo (HashiCorp) guardando os segredos do projeto, sem resposta da contratante sobre fornecedores (C14); separar produção de homologação pede duas organizações, e o token de usuário fica em `~/.terraform.d/credentials.tfrc.json`, em texto; usa bloco `cloud`, não `backend` |
| C. Bucket S3 da AWS | sim (`use_lockfile`) | sim | sim | política IAM por bucket | centavos | conta e fornecedor novos (AWS), com a mesma falta de resposta (C14) |
| D. Continuar local | não | não (só o backup) | só os backups | o disco de quem roda | zero | não serve para produção nem para dois operadores |

## 3. Decisão

**Opção A: estado no Storage Bucket da Railway, um bucket por ambiente, cada um num projeto Railway próprio, criado à mão pelo Henrique e fora deste Terraform.** Vale já para homologação, antes do primeiro `apply`: com o bloco `backend` no código, o `init` sem configuração de backend deixa de funcionar, e começar no remoto evita uma migração depois.

Por que A:

- **Nenhum fornecedor novo.** Todos os segredos que o estado guarda já estão nas variáveis dos serviços da Railway; guardar o estado na Railway não acrescenta quem os pode ler. A Railway roda os buckets na Tigris [F1], que passa a ser subprocessadora dos segredos do estado, como já é de qualquer bucket da Railway; ela não recebe dado pessoal (o estado não tem dado de aluno). B e C trariam um fornecedor que a contratante ainda não aprovou (ADR-0007 §6).
- **Separação por ambiente sem esforço:** cada bucket tem credencial própria [F1], e projetos diferentes não dividem nada.
- **Custo** praticamente zero.

### 3.1 Desenho

| Item | Homologação | Produção (quando for ligada) |
|---|---|---|
| Projeto Railway do estado | `helinho-estado-homologacao` | `helinho-estado-producao` |
| Bucket | um, no ambiente padrão desse projeto | um, no ambiente padrão desse projeto |
| Credencial | chave do bucket de homologação | chave do bucket de produção; nunca a de homologação |
| Configuração do backend | `infra/railway/estado/homologacao.s3.tfbackend` (fora do git; modelo `.example` versionado) | `infra/railway/estado/producao.s3.tfbackend` (idem) |
| Objeto do estado | `infra/railway/terraform.tfstate` no bucket de homologação | o mesmo caminho, no bucket de produção |
| `ambientes` no Terraform | só `homologacao` | só `producao` |

- **Projeto do estado fora do Terraform que ele guarda.** O bucket precisa existir antes do `init`, e não pode morar no projeto `helinho-<ambiente>`: um `destroy` desse projeto apagaria o estado junto. Por isso o projeto do estado é criado à mão, pelo painel, e nenhum `.tf` o declara.
- **Um estado por ambiente** (critério da #317). A variável `ambientes` passa a aceitar **exatamente uma** chave; o `plan` recusa as duas juntas (`tests/validacoes.tftest.hcl`, `recusa_dois_ambientes_no_mesmo_estado`). Não há mudança de recurso nem de endereço: homologação continua em `module.ambiente["homologacao"]`.
- **Bloco `backend "s3"` parcial** em `infra/railway/backend.tf`: `key`, `region = "auto"`, `use_lockfile = true` e os `skip_*` de endpoint que não é da AWS. Bucket, endpoint e `use_path_style` vêm do arquivo `.s3.tfbackend` do ambiente (`init -backend-config=…`). Nenhuma credencial em arquivo versionado.
- **Credencial** só em `AWS_ACCESS_KEY_ID` e `AWS_SECRET_ACCESS_KEY`, exportadas com `read -rs` no shell do Terraform, como o `RAILWAY_TOKEN`; guardada no gerenciador de senhas, uma entrada por ambiente.
- **CI sem credencial:** o `infra.yml` roda `init -backend=false`, que ignora o bloco; `validate`, `terraform test` (estado em memória) e `tflint` não falam com o bucket. Nada muda no workflow.

### 3.2 Os cinco pontos pedidos pela Issue

| Ponto | Como fica |
|---|---|
| Lock | `use_lockfile = true`: o Terraform cria `terraform.tfstate.tflock` ao lado do estado com escrita condicional. A DynamoDB está obsoleta no backend S3 [F3]. A Tigris aceita `If-None-Match: *` no `PutObject` [F2]; a Railway não documenta isso. **Conferência obrigatória** no primeiro `init` (runbook 8.9): dois `plan` ao mesmo tempo, o segundo precisa falhar com `Error acquiring the state lock` |
| Criptografia em repouso | sempre ligada no armazenamento [F1, F2]. Os cabeçalhos de SSE do pedido não se aplicam (a Railway lista "Server-side encryption" como não suportada, no sentido de SSE pedida pelo cliente); por isso o bloco não usa `encrypt` nem `kms_key_id`. Em trânsito, HTTPS |
| Quem tem acesso | quem tem a chave do bucket e quem é membro do workspace com acesso ao projeto do estado. Hoje: só o Henrique. Segundo operador recebe a chave do ambiente que vai operar, pelo gerenciador de senhas; a de produção só quem opera produção |
| Versionamento do estado | o bucket da Railway não versiona objetos [F1]. Continua o backup cifrado com `age` depois de cada `apply`, agora a partir de `terraform state pull` (runbook 5.7), guardado fora da máquina. É o histórico do estado |
| Custo | US$ 0,015 por GB-mês, operações e egress sem cobrança [F1]; estado de poucos KB. Ver `docs/operations/custos.md` |

### 3.3 Limites de execução

Nenhum agente cria o projeto do estado, o bucket ou a chave; nenhum agente roda `init` com backend, `plan`, `apply`, `destroy` ou `init -migrate-state`. Tudo isso é do Henrique, pelo runbook (`docs/operations/railway-runbook.md`, 5.1 e 8.9). `apply` em CI continua fora (ADR-0002 §13).

## 4. Consequências

**Positivas**
- Fim da exceção "estado local": o estado sai do disco, ganha lock e não some num `git clean -x`.
- Produção nasce com estado e credencial próprios, sem tocar no de homologação.
- O scanner de configuração continua sem gatilho (ADR-0002 §13, #328): o bucket não é declarado no Terraform.

**Negativas e riscos**
- **O segredo continua em texto dentro do estado.** O bucket cifra em repouso, mas quem tem a chave do bucket lê tudo. Se a chave, o estado ou um plano salvo vazar, vale o procedimento de vazamento do runbook (8.10): trocar a senha do banco, as do seed e todas as chaves.
- **Sem versões no bucket:** um estado sobrescrito por engano só volta pelo último backup `age`. Manter o backup depois de cada `apply` é obrigatório.
- **Lock e endereçamento não testados** contra a Railway: se o lock não funcionar, a regra "um operador, nunca dois `apply` ao mesmo tempo" continua valendo até haver correção (Issue nova).
- **Mais um passo antes do primeiro `apply`:** criar o projeto do estado, o bucket e guardar a chave (runbook 5.1).
- Dois projetos a mais no workspace (um agora). Projeto só com bucket não tem serviço em execução: o custo é o do armazenamento.

## 5. Gatilhos de revisão

- A Railway passar a versionar objetos: ligar o versionamento no bucket e rever a obrigatoriedade do backup `age`.
- O lock falhar na conferência: Issue própria (alternativa: opção B ou C, com ADR).
- A contratante aprovar outro fornecedor de estado, ou `apply` passar a rodar em CI (exige ADR e credencial no CI).

## 6. Fontes (consultadas em 01/12/2026)

- [F1] Railway, Storage Buckets: https://docs.railway.com/guides/storage-buckets ("Each environment gets its own separate bucket instance with isolated credentials"; "encrypted at rest"; "Not yet supported: … Object versioning"; preço US$ 0,015 por GB-mês, operações e egress grátis; endpoint `https://t3.storageapi.dev`, região `auto`, URL virtual-hosted, path-style em buckets antigos)
- [F2] Tigris, compatibilidade S3 e escrita condicional: https://www.tigrisdata.com/docs/api/s3/ e https://www.tigrisdata.com/docs/objects/conditionals/ (`PutObject` com `If-None-Match: *`; criptografia em repouso sempre ligada)
- [F3] Terraform, backend S3: https://developer.hashicorp.com/terraform/language/backend/s3 (`use_lockfile`; DynamoDB obsoleta; `endpoints.s3`, `use_path_style`, `skip_*`; credencial por `AWS_ACCESS_KEY_ID`/`AWS_SECRET_ACCESS_KEY`)
- [F4] Terraform, `init`: https://developer.hashicorp.com/terraform/cli/commands/init (`-backend=false`, `-backend-config`, `-migrate-state`, `-reconfigure`)
