# Runbook — geração de rascunhos de questões por IA

**Para quem:** Henrique, sozinho, no navegador e na própria máquina (macOS). **Escrito em:** 22/11/2026 (Issue #253).
**Descreve:** o ADR-0004 (`docs/architecture/ADR-0004-ia-geracao-questoes.md`, aceito em 22/11/2026), o Terraform de `infra/railway/` da `main` (conferido em 25/11/2026, já com as variáveis de IA da Issue #229, PR #344) e o código do núcleo da IA, **todo já na `main`**: porta, opções, gerador desligado, gerador fake, prompt v1, analisador, validador, adaptador da Anthropic com repetição e registro (PRs #230, #254, #262, #264, #273, #282, #284, #296 e #302). Também já estão na `main` a migração e as regras do domínio (PR #345), o pedido em lote, o tratador e a leitura do pedido (PR #349), a revisão das sugestões e a sugestão avulsa (PR #351), as telas de `/questoes/ia` (PRs #352, #353, #355, #357 e #409), o campo Assunto no Sugerir (PR #417), a purga de 30 dias (PR #401), o limite de gasto como `ProviderUnavailable` (PR #390) e o provedor e a chave por ambiente no Terraform (PR #410). **Conferido contra a `main` em 02/12/2026 (Issue #375): não sobra pendência de código**; veja [O que só o Henrique faz](#o-que-só-o-henrique-faz). Formato e terminal do Terraform: o mesmo do [runbook da Railway](railway-runbook.md) e do [runbook da Brevo](brevo-runbook.md).

> **Nada deste runbook foi executado.** Nenhum agente criou conta, chave ou limite de gasto, nem chamou a API da Anthropic, nem rodou `terraform plan` ou `apply`. Os passos do console da Anthropic **não foram conferidos na tela**: vêm do ADR-0004 (fontes lidas em 19/11/2026) e estão marcados **Confira**. O console muda; se a tela não bater com o texto, vale a tela.

Só dados sintéticos fora da produção. Nenhum exemplo traz chave, e-mail ou domínio reais.

## O que só o Henrique faz

Decisões do ADR-0007 já valem: Claude Haiku, na conta da contratante, com limite de gasto de **US$ 10 por mês** (IA-4); a funcionalidade está pronta e `Ai__Provider` fica `Fake` na homologação e `Off` na produção até a chave existir (IA-7); o assunto e o texto descartado são apagados em 30 dias (IA-2).

1. **Criar a conta e a chave da Anthropic** em nome da contratante, uma chave por ambiente. → [2.1](#21-criar-a-chave)
2. **Definir o limite de gasto de US$ 10 por mês** no console, antes da primeira chamada. → [2.2](#22-limite-de-gasto)
3. **Anotar o identificador do modelo** (Claude Haiku) no dia, para `Ai__Model`. → [2.3](#23-identificador-do-modelo)
4. **Ligar pelo Terraform** (`ambientes.<nome>.ai_provider = "Anthropic"`, `TF_VAR_ai_api_key`, `plan` e `apply` são seus). → [3](#3-ligar-pelo-terraform)
5. **Conferir** a subida e fazer o primeiro pedido de teste na tela. → [4](#4-conferir-que-funcionou)
6. **Validar as regras de conteúdo do prompt com a equipe pedagógica (IA-5)** e a amostra de 100 questões, antes de abrir a produção a usuários.

## Resumo

**O que existe hoje.** O produto inteiro: o gerador fake, o adaptador do Claude Haiku (Anthropic, testado só com cliente falso, nunca com a API real), os casos de uso e as telas, atrás de `Ai__Provider`. O Terraform da `main` já tem todas as variáveis `Ai__*` e as validações do ADR-0004 §14 (Issues #229 e #182, PR #344). A aplicação sobe com a IA `Off` (padrão do código), `Fake` ou `Anthropic`.

**O que falta (só configuração).** A chave da Anthropic e o aval da contratante (ADR-0004 D8, o Marcos). Hoje a homologação sobe em `Fake` (sugestões fictícias, com o aviso "Modo de demonstração" na tela) e a produção em `Off`. Ligar `Anthropic` é só configuração: as telas já pedem a geração. Ver [O que ainda não existe](#o-que-ainda-não-existe) (agora só o que não é código).

**A ordem das ações, quando a chave chegar:**

1. Conferir os [pré-requisitos](#1-antes-de-ligar-o-provedor-real) (aval da contratante, conta, privacidade).
2. [Criar a chave e o limite de gasto](#2-console-da-anthropic-chave-limite-e-modelo) no console, e anotar o identificador exato do modelo no dia.
3. [Ligar pelo Terraform](#3-ligar-pelo-terraform) (`variaveis_web` + `TF_VAR_ai_api_key`, `plan` e `apply` por você).
4. [Conferir](#4-conferir-que-funcionou) a subida, o log e, um pedido de teste na tela.
5. Operar: [cotas e custo](#5-cotas-e-custo), [desligar](#6-desligar-trocar-e-revogar-a-chave), avisos.

## Variável → onde pegar → onde colocar

| Variável | Onde pegar | Onde colocar | Segredo? | Padrão |
|---|---|---|---|---|
| `Ai__Provider` | Não vem da Anthropic: `Off`, `Fake` ou `Anthropic` | `infra/railway/terraform.tfvars`, em `variaveis_web` | não | `Fake` em `homologacao`, `Off` em `producao` |
| `Ai__ApiKey` | Console da Anthropic, ao criar a chave ([2.1](#21-criar-a-chave)) | Gerenciador de senhas; no uso, `read -rs TF_VAR_ai_api_key` (variável `ai_api_key`). Nunca em `tfvars`, arquivo, chat, Issue ou PR | **sim** | vazio |
| `Ai__Model` | Documentação de modelos da Anthropic, no dia ([2.3](#23-identificador-do-modelo)) | `terraform.tfvars`, em `variaveis_web` | não | vazio |
| `Ai__TimeoutSeconds` | Não vem do provedor | `variaveis_web` | não | `90` (5 a 300) |
| `Ai__DailyQuotaPerAdmin` | Não vem do provedor | `variaveis_web` | não | `60` |
| `Ai__DailyGlobalLimit` | Não vem do provedor | `variaveis_web` | não | `300` |

As três últimas linhas (`Ai__TimeoutSeconds` e as duas cotas) estão em `variaveis_web` desde o PR #344 e vão para a Railway com os padrões da tabela.

`Ai:Fake:DelayMilliseconds` e `Ai:Fake:Failure` são chaves **só de desenvolvimento e teste**; não entram no Terraform e não se usam em ambiente publicado.

---

## 1. Antes de ligar o provedor real

Ligar o provedor real exige **todos** os itens abaixo (ADR-0004 §14). Sem eles, o sistema continua em `Fake` ou `Off`.

- [ ] **Aval da contratante (D8).** O ADR-0004 §16 tem as sete perguntas para levar ao Marcos. Respostas que mudam o que você faz aqui: IA-4 (qual provedor, de quem é a conta, quem paga, teto mensal), IA-6 (os enunciados do banco podem ir ao provedor como lista do que não repetir) e IA-7 (o contrato cobre IA no produto). Detalhe em `docs/context/pendencias-ia.md`.
- [ ] **Conta em nome da contratante**, com o e-mail institucional como dono (é para ele que o provedor manda os avisos de cobrança e de limite). Combine quem lê essa caixa.
- [ ] **Regras de conteúdo do prompt validadas** pela equipe pedagógica (IA-5), e a amostra de 100 questões prevista no ADR-0004 §6.5 combinada. Pode ser depois da primeira chamada de teste, mas **antes de abrir a produção a usuários**.
- [ ] **Limite de gasto configurado no console antes da primeira chamada** ([2.2](#22-limite-de-gasto)).
- [ ] Homologação no ar pelo runbook da Railway.

**Privacidade, para você saber o que sai do sistema.** Vão ao provedor: tipo de quiz, faixa etária, quantidade, o assunto digitado e até 80 enunciados de questões do mesmo tipo e faixa. **Nenhum dado de aluno, de administrador ou de unidade vai ao provedor**: o desenho do ADR-0004 §11 prevê isso pelo tipo da requisição, pelo caso de uso e por testes. Na `main` já existem o teste da forma da requisição (`QuestionDraftRequestTests`) e o do envelope montado sobre o seed (`AiPromptPrivacyTests`); o caso de uso (Sugerir do criador) também já está na `main` (PRs #349 e #351). O campo "assunto" é texto livre: quem digita é orientado a não escrever nome de pessoa, mas o sistema só recusa e-mail e sequências de 6 ou mais dígitos. Se alguém digitou um nome, ele saiu do sistema; trate como incidente de privacidade e avise a contratante. O provedor processa fora do Brasil (global por padrão) e guarda entradas e saídas por até 30 dias; o conteúdo sinalizado pelos sistemas de segurança dele pode ficar até 2 anos (as pontuações de classificação, até 7 anos); não usa dados da API para treinar por padrão (ADR-0004 §6.1). **Confira** esses prazos com a Anthropic antes de afirmá-los à contratante (ADR-0004 §18, item 4).

## 2. Console da Anthropic: chave, limite e modelo

O console é `https://platform.claude.com`. **Confira** os nomes de menu e botão na tela; o ADR só registra os endereços e as regras abaixo.

### 2.1 Criar a chave

1. Entre no console com a conta da contratante e abra a área de **API keys** (**Confira:** o ADR-0004 não registra o caminho exato do menu; costuma ser Settings → API keys).
2. Crie uma chave com nome que diga o uso, por exemplo `helinho-homologacao` (uma por ambiente: revogar uma não derruba a outra). Se o console oferecer **workspace**, use um workspace só do projeto, para o limite de gasto valer só para ele.
3. **Copie o valor na hora, direto para o gerenciador de senhas.** **Confira:** o console costuma mostrar o valor uma única vez; se for o caso, perdeu, crie outra.
4. Não cole a chave em arquivo, `tfvars`, chat, Issue ou PR. O formato da chave não é repetido aqui de propósito.

A aplicação exige que a chave tenha só caracteres ASCII visíveis, sem espaço nem quebra de linha (ela vai num cabeçalho HTTP). Chave colada com espaço no fim faz a aplicação **não subir**.

### 2.2 Limite de gasto

Faça **antes da primeira chamada** (ADR-0004 §14).

1. Abra `https://platform.claude.com/settings/spend-limits` (endereço do ADR-0004 §6.1, F8). **Confira:** o caminho pode ter mudado.
2. Defina o limite mensal da organização. Sugestão do ADR: **US$ 10 por mês**. Defina também o do workspace, se usar um.
3. Quando o limite é atingido, o provedor recusa as chamadas: o adaptador devolve o motivo `ProviderUnavailable` (veja [a tabela do passo 4](#43-o-que-cada-motivo-de-falha-significa)). **Esse limite é o único teto firme de custo**: a cota do sistema pode ser ultrapassada em um pedido por concorrência (ADR-0004 §13).
4. Todo ambiente começa numa camada de uso do provedor com teto próprio (a Start tem US$ 500 por mês, segundo o ADR; **confira** a camada da conta). O seu limite deve ficar bem abaixo.

### 2.3 Identificador do modelo

O modelo vem **sempre** de `Ai__Model`; o código não tem nome de modelo.

- **Exemplo de 22/11/2026:** `claude-haiku-5-5` (Claude Haiku 5.5, lançado em 07/10/2026, aposentadoria "não antes de 07/10/2027", ADR-0004 §6.1). Esse é um valor **datado**, não uma instrução.
- **No dia de ligar:** abra a página de modelos da Anthropic (`https://platform.claude.com/docs/en/about-claude/models/overview`), confira o identificador exato do Haiku atual e use-o letra por letra.
- **Nunca use apelido `latest`** nem identificador que termine em `latest`: o Terraform recusa no `plan`, e o modelo trocaria sozinho sob a aplicação. Modelos são aposentados; a troca é mudança de configuração, anotada.
- O modelo que respondeu fica gravado em cada pedido (na tabela de pedidos), então dá para saber depois qual rodou.

## 3. Ligar pelo Terraform

> **Conferido contra a `main` em 02/12/2026** (PRs #344 e #410, Issues #229, #182 e #350): as variáveis, as validações e a saída `provedor_ia` desta seção estão em `infra/railway/variables.tf` e `infra/railway/README.md`. Antes do `plan`, abra os dois; se divergirem deste texto, vale o código.

Terminal do Terraform, na raiz do repositório, como no [runbook da Railway, 4.3](railway-runbook.md#43-exportar-os-segredos-sem-deixá-los-no-histórico). **Você** roda `plan` e `apply`; nenhum agente roda.

1. Em `infra/railway/terraform.tfvars` (fora do git), no bloco `variaveis_web`:

   ```hcl
   variaveis_web = {
     Ai__Model = "claude-haiku-5-5" # exemplo de 22/11/2026; confira o identificador no dia
   }

   ambientes = {
     homologacao = { ai_provider = "Anthropic" } # o provedor vale só para este ambiente (PR #410)
   }
   ```

   Mantenha os outros campos que o seu bloco `ambientes` já tem (por exemplo `seed_enabled`).

   Se o bloco já tem outras chaves (e-mail, por exemplo), acrescente estas duas sem apagar as outras.

2. Leia a chave sem deixá-la no histórico:

   ```sh
   read -rs TF_VAR_ai_api_key && export TF_VAR_ai_api_key
   ```

   Cole a chave e tecle Enter (nada aparece na tela).

3. `terraform plan` e leia o resultado. O `plan` recusa: `Ai__Provider` fora de `Off`/`Fake`/`Anthropic`; `Anthropic` sem chave ou sem `Ai__Model`; modelo terminado em `latest`; prazo e cotas fora da faixa. A chave não aparece na saída.
4. `terraform apply`. **O `apply` reimplanta o serviço `helinho-web`.** Depois, backup cifrado do estado ([5.7 do runbook da Railway](railway-runbook.md#57-backup-cifrado-do-estado)).
5. `terraform output ambientes`.

**Atenção: o provedor é por ambiente.** `ambientes.<nome>.ai_provider` vale só para aquele ambiente, e o `plan` recusa `Anthropic` em `producao` por `variaveis_web`: lá a IA paga só liga com `ambientes.producao.ai_provider = "Anthropic"` (ADR-0004 D9: produção em `Off` até a chave e o aval).

A chave pode ficar exportada no terminal enquanto ele estiver aberto; com `Off` ou `Fake` o Terraform não a envia à Railway (PR #410).

## 4. Conferir que funcionou

### 4.1 A subida

1. `terraform output ambientes`: `provedor_ia = "Anthropic"`, e `Ai__ApiKey` e `Ai__Model` na lista de variáveis do web. **A chave não aparece na saída**, só o nome da variável.
2. Painel da Railway → `helinho-web` → aba **Deployments**: o deploy novo fica ativo. Se a aplicação **não sobe**, abra os **Deploy Logs**: a mensagem de configuração começa pelo nome da variável (`Ai:ApiKey`, `Ai:Model`, `Ai:Provider`, `Ai:TimeoutSeconds`, `Ai:DailyQuotaPerAdmin`, `Ai:DailyGlobalLimit`) e **nunca traz o valor**. Corrija a variável e rode `apply` de novo.
3. `/health/ready` responde 200.
4. Não deve existir a linha de aviso `Ai:Provider=Anthropic ignorado em Development: a geração usa o Fake.` Ela só aparece em `Development`, nunca num ambiente publicado; se aparecer, o ambiente está em `Development` e **não está chamando o provedor**.

Com isso você sabe que a configuração foi aceita. A primeira chamada real é o teste do [4.2](#42-pedido-de-teste-na-tela).

### 4.2 Pedido de teste na tela

Com um administrador de teste, em **Questões → Gerar com IA** (`/Questoes/Ia`):

1. Em **Pedir sugestões**, escolha tipo e faixa, **5** questões, sem assunto, e clique em **Gerar sugestões**. Com `Fake` aparece o aviso "Modo de demonstração: sugestões fictícias."; com `Anthropic` ele **não** deve aparecer.
2. O pedido aparece na lista e a página acompanha o andamento sozinha (PR #409). Ao terminar, abra o pedido: cada sugestão vira um cartão para **revisar**, com o aviso de que o texto veio de uma IA e deve ser conferido.
3. Aprove uma, descarte outra, edite uma terceira. Em **Questões**, a aprovada tem o selo "IA" (e "· editada" se foi alterada), e nenhuma sugestão aparece no jogo sem aprovação.
4. No criador de questões, **Sugerir com IA** (com o campo Assunto) devolve uma sugestão avulsa.
5. Confira no log a linha de conclusão ([4.4](#44-o-que-olhar-no-log)) e, no console da Anthropic, que o gasto subiu poucos centavos.

**Cota.** Ao passar da cota, a tela diz de quem é o limite (seu ou de toda a equipe), quanto sobra e a que horas o saldo volta.

### 4.3 O que cada motivo de falha significa

O adaptador classifica toda falha num motivo fechado (`QuestionDraftFailure`, já na `main`). A classificação por código HTTP vem do adaptador, já na `main` (`AnthropicQuestionDraftGenerator.cs`; PRs #284 e #296). Na fila, o motivo vira `ai_timeout`, `ai_unavailable` etc. (ADR-0004 §10.2). O que cada um pede de quem opera:

| Motivo | Quando acontece | O que fazer |
|---|---|---|
| `Timeout` | Passou `Ai__TimeoutSeconds` (90 s) contando tentativas e esperas | Pedir de novo. Se for constante com 20 questões, pedir menos por vez; só depois pensar em subir o prazo (máximo 300) |
| `RateLimited` | O provedor respondeu 429 de limite de taxa e as 2 repetições não resolveram | Esperar alguns minutos e pedir de novo. Se repetir, ver a camada de uso da conta no console |
| `ProviderUnavailable` | 5xx ou 529 do provedor, erro de conexão, 429 de **teto de gasto da camada** (sem `retry-after`), 402 (**conta sem crédito**) ou 400 de **limite de gasto do console** | Ver a página de status do provedor (**Confira** o endereço). Se for 5xx, esperar. Se o log não mostrar queda do provedor, ver **uso e faturamento** no console: limite atingido ou crédito esgotado se resolve subindo o limite (com aval de quem paga) ou esperando o mês virar |
| `Refused` | O modelo recusou (`stop_reason = refusal`). A chamada é cobrada. Repetir a mesma requisição costuma recusar de novo | Tentar outro assunto. Recusa frequente sem assunto estranho: avisar o desenvolvedor |
| `InvalidOutput` | Saída cortada (`max_tokens`), fora do formato ou fora das regras | Pedir de novo; se for frequente, avisar o desenvolvedor (ajuste de prompt ou de tamanho) |
| `Misconfigured` | 401, 403, 404 e **qualquer outro 4xx (400 sem limite de gasto, 413, 422)**: chave inválida, revogada ou sem permissão, modelo inexistente ou aposentado, pedido malformado | Ver [diagnóstico](#diagnóstico-de-misconfigured). Pedir de novo **não adianta** |
| `Disabled` | `Ai__Provider` é `Off` ou vazio | É o esperado com a IA desligada; as telas de `/questoes/ia` dão 404 e o botão "Gerar com IA" não aparece |

A tela mostra uma mensagem amigável por motivo (`IaTexto.Failure`): `Timeout` → "A IA demorou demais. Tente de novo."; `RateLimited` e `ProviderUnavailable` → "A IA está indisponível agora. Tente de novo em alguns minutos."; `Refused` → "A IA não gerou sugestões para este assunto. Tente outro assunto."; `InvalidOutput` → "As sugestões vieram com problema e foram descartadas. Tente de novo."; `Misconfigured` → "A IA não está configurada. Avise o responsável técnico."; pedido que não terminou a tempo → "O pedido não terminou a tempo. Tente de novo." O motivo exato só está no log e na linha da fila.

#### Diagnóstico de `Misconfigured`

O motivo é o mesmo para causas diferentes e o log só traz o `request-id`. Percorra na ordem:

1. **A chave** ainda existe e está ativa no console? Se foi revogada, [troque](#62-trocar-ou-revogar-a-chave).
2. **O modelo** em `Ai__Model` ainda existe? Compare com a página de modelos ([2.3](#23-identificador-do-modelo)). Modelo aposentado dá 404.
3. **Console → uso e faturamento:** se o provedor mudou o texto do erro de limite de gasto, ele volta a cair aqui (ver "Diferenças", item 1). Limite atingido ou crédito esgotado? Suba o limite (com aval de quem paga) ou espere o mês virar.
4. Nada disso: guarde o `request-id` do log e abra um chamado no suporte da Anthropic.

### 4.4 O que olhar no log

Logs do deploy do `helinho-web` na Railway (aba **Deployments** → **Deploy Logs**; ou **Observability**, como no [runbook da Railway](railway-runbook.md)). O adaptador escreve **uma linha por geração** e uma por repetição. Os textos abaixo vêm do adaptador (Issue #250, PR #302, já na `main`); **confira contra o código**: se divergirem, vale o código.

| Linha (texto da aplicação) | Nível | Quer dizer |
|---|---|---|
| `Geração por IA concluída: tentativas=…, tokens de entrada=…, de saída=…, duração=… ms, request-id=…` | Information | Chamada bem-sucedida e o que ela custou em tokens |
| `Geração por IA será repetida: motivo=…, tentativa=…` | Information | 429 ou 5xx; o adaptador tenta de novo (no máximo 2 repetições) |
| `Geração por IA falhou: motivo=…, tentativas=…, request-id=…` | Warning | Falhou; `motivo` é um da tabela acima |

**O log nunca traz** chave, prompt, assunto, enunciados, texto gerado nem a mensagem de erro do provedor (que poderia trazer cabeçalho ou corpo). Se você achar qualquer um desses no log, é defeito de segurança: **revogue a chave** ([6.2](#62-trocar-ou-revogar-a-chave)) e abra uma Issue sem colar o trecho. O `request-id` é o que se entrega ao suporte da Anthropic.

## 5. Cotas e custo

Quatro controles do nosso lado (ADR-0004 §13): três limites configuráveis e o máximo por pedido, fixo no código. Acima deles fica o limite de gasto do console:

| Limite | Variável | Padrão | O que faz |
|---|---|---|---|
| Por administrador | `Ai__DailyQuotaPerAdmin` | 60 | Sugestões pedidas por pessoa em 24 h |
| Global | `Ai__DailyGlobalLimit` | 300 | Sugestões pedidas, somando todos, em 24 h |
| Prazo por chamada | `Ai__TimeoutSeconds` | 90 | Teto de cada geração, tentativas incluídas (5 a 300). O botão "Sugerir" do criador usa o menor entre esse valor e 20 s |
| Máximo por pedido | fixo no código | 20 | A tela oferece 5, 10 e 20 |

Regras (ADR-0004 §13): a unidade é a **sugestão pedida**, não a requisição (um pedido de 20 gasta 20); a janela é **deslizante de 24 horas**, apesar do nome "Daily"; **todo pedido conta, inclusive o que falhou**. Pedido acima da cota é recusado antes de criar o job, com a mensagem do saldo.

**Como mudar:** em `terraform.tfvars`, no `variaveis_web` (por exemplo `Ai__DailyQuotaPerAdmin = "40"`), `plan` e `apply`. O `apply` reimplanta o web. Valores fora da faixa fazem o `plan` falhar. Os valores padrão são **PROPOSTA** (IA-1) até a contratante responder.

**Estimativa do ADR (premissas não medidas, ADR-0004 §6.5 e §13):**

- Haiku 5.5: US$ 0,10 por milhão de tokens de entrada e US$ 0,50 por milhão de saída.
- ≈ **US$ 0,51 por mil questões aprovadas** (faixa de US$ 0,30 a US$ 0,80), contando 30% de descarte.
- Pior caso com as cotas padrão (300 por dia, todo dia): ≈ 9.000 sugestões por mês ≈ **US$ 3,20 por mês**. O limite sugerido de US$ 10 cobre isso com folga.
- Sem impostos, IOF nem câmbio. Esforço e raciocínio do modelo ainda não foram medidos: só a primeira semana com a chave mostra o custo real. Compare o gasto no console com essa estimativa e avise se passar do dobro.

Custo do provedor não entra em `docs/operations/custos.md` (que é da Railway); anote lá quando a conta existir.

## 6. Desligar, trocar e revogar a chave

### 6.1 Desligar (emergência ou fim de uso)

1. `terraform.tfvars`: `ambientes.<nome>.ai_provider = "Off"` (em produção é o único caminho: o `ai_provider` do ambiente vence `Ai__Provider` de `variaveis_web`, então mexer só em `variaveis_web` não desliga quem ligou por ali). **`Off` não exige chave**, então não precisa exportar `TF_VAR_ai_api_key`.
2. `terraform plan` e `terraform apply` (reimplanta o web).
3. Conferir: `terraform output ambientes` com `provedor_ia = "Off"` no ambiente.

Com `Off`, os botões e avisos de IA somem, as rotas de IA respondem 404, nenhum trabalho de IA roda e a porta recusa com `Disabled` sem tocar a rede. Sugestões já guardadas continuam no banco. Para voltar à demonstração sem provedor real: `ambientes.<nome>.ai_provider = "Fake"` (aparece o aviso "Modo de demonstração: sugestões fictícias").

**Desligar pelo Terraform leva alguns minutos (reimplantação).** Se houver gasto descontrolado agora, **revogue a chave no console primeiro** (a chamada passa a falhar com `Misconfigured`) e depois desligue pelo Terraform.

### 6.2 Trocar ou revogar a chave

- **Troca de rotina** (ou chave vazou): crie a chave nova no console ([2.1](#21-criar-a-chave)); `read -rs TF_VAR_ai_api_key && export TF_VAR_ai_api_key` com o valor novo; `plan` e `apply`; confira a geração; **só então apague a chave antiga no console.** Se **vazou**, inverta: apague a antiga primeiro (a IA falha com `Misconfigured` até o `apply`), depois troque.
- **Rotacione também qualquer chave que tenha aparecido em log, chat, Issue, PR ou captura de tela**, mesmo que por um instante: trate como vazada.
- **Se vazou:** além de apagar, olhe o gasto do período no console. O que for gasto por terceiros é incidente a registrar e a levar à contratante.
- O valor antigo continua no estado do Terraform (`terraform.tfstate`) e nos backups dele. Por isso o estado fica cifrado e fora do git ([runbook da Railway](railway-runbook.md)).
- Sem uso, o provedor pode desativar chaves antigas. **Confira** a política atual no console.

## 7. Avisos

- **Não defina `ANTHROPIC_LOG=debug` em produção** (nem em homologação com texto real). **Confira** na documentação do SDK C# (`https://platform.claude.com/docs/en/cli-sdks-libraries/sdks/csharp`) o que esse nível registra; o risco é gravar requisições com cabeçalhos e texto no log. O adaptador por si só nunca grava nada disso (item 4.4).
- **`ANTHROPIC_BASE_URL` não é usado** pelo adaptador. O endereço da API é fixo no código, em HTTPS. Também não valem `ANTHROPIC_API_KEY` nem `ANTHROPIC_AUTH_TOKEN`: endereço e chave são passados na construção do cliente (handoff 249). Há teste para `ANTHROPIC_BASE_URL` e `ANTHROPIC_AUTH_TOKEN` (`AnthropicQuestionDraftGeneratorTests`); para `ANTHROPIC_API_KEY`, **ainda não há teste**. Não existe `Ai__BaseUrl`. A chave só vale vinda de `Ai__ApiKey`.
- **Em `Development` o provedor efetivo nunca é o real:** `Anthropic` vira `Fake` com aviso no log. Teste local não chama a API mesmo com chave no ambiente.
- **O cliente HTTP do adaptador não segue redirecionamento**, para que uma resposta 307 não reenvie a chave a outro endereço (`AllowAutoRedirect = false` em `Composition/Areas/Ia.cs`, coberto por `AiProviderTests`; PR #302).
- **Não cadastre chave real em máquina de desenvolvimento nem em CI.** Nenhum teste chama a API; se um teste pedir chave real, é defeito.

## O que ainda não existe

Conferido contra a `main` em 02/12/2026 (Issue #375). **Não sobra peça de código pendente**; a tabela é o rastro do que entrou e em qual PR (ADR-0004 §19):

| Peça | Estado em 02/12/2026 | Efeito no runbook |
|---|---|---|
| Porta, opções `Ai__*`, gerador desligado, gerador `Fake` e prompt v1 (#224, #227, #231, #232) | Na `main` | Valem no próximo deploy |
| Analisador e validador da saída (#236, #246; PRs #273 e #282) | **Na `main`** | — |
| Adaptador da Anthropic, repetição e registro na porta (#249, #251, #250; PRs #284, #296 e #302) | **Na `main`**; **nunca falaram com a API real** | A primeira chamada real é o teste de fumaça deste runbook ([4.2](#42-pedido-de-teste-na-tela)) |
| Variáveis `Ai__*` no Terraform (Issue #229, PR #344) | **Na `main`** | — |
| `Ai__Provider=Off` sem chave no Terraform (Issue #182, PR #344) | **Na `main`** | — |
| Ajuste do limite de gasto para `ProviderUnavailable` (Issue #256) | **Na `main`** (PR #390) | O 400 do console é reconhecido pelo texto da mensagem (item 1 de "Diferenças") |
| **Migração** (`AiGenerationJobs`, `AiQuestionSuggestions`, proveniência em `Question`) e regras do domínio (Issues #257 e #263) | **Na `main`** (PR #345) | — |
| **Casos de uso** (`RequestAiDrafts`, tratador na fila, aprovar, descartar, editar, "Sugerir") | **Na `main`:** pedir em lote, tratador e leitura do pedido (Issues #258, #259 e #275; PR #349); revisão e sugestão avulsa (Issues #260 e #261; PR #351); assunto e resposta JSON no Sugerir (Issue #341; PR #417) | As cotas da seção 5 valem a cada pedido feito na tela |
| **Fila** (`QueueJobs`) e trabalhador (ADR-0003, #223 e #228) | **Na `main`:** tabela, porta, contratos, processador e limites (#304, #310, #311, #314, #316, #321, #325) e o `BackgroundService` (Issue #228, PR #331) | — |
| **Telas `/questoes/ia`**, selo "IA", filtro de origem, botão "Gerar com IA", 404 com `Off` | **Na `main`** (Issues #286, #288, #289, #294, #295, #297, #298, #299, #300 e #340; PRs #352, #353, #355, #357 e #409) | A conferência de ponta a ponta está em [4.2](#42-pedido-de-teste-na-tela) |
| Purga das sugestões descartadas (30 dias) e retenção do "assunto" (IA-2) | Existe (#337): `AiRetention` no laço diário do `JobWorker`, também com a IA desligada | 30 dias após a decisão (texto descartado) e após o pedido (assunto) |

**Ainda não escrito:** a seção 5 não diz em que tela se vê o uso por pedido; hoje a tela só informa a cota ao estourá-la. O custo real continua sendo o do console da Anthropic.

## Diferenças entre o ADR-0004, o Terraform e o código (22/11/2026)

O runbook segue o **código** onde ele difere do ADR, e diz isso aqui.

1. **Limitação conhecida: o 400 do limite de gasto é reconhecido por texto.** O código segue o ADR-0004 §6.2: o limite de gasto próprio do console (HTTP 400) e a falta de crédito (402) viram `ProviderUnavailable`. O 402 é reconhecido pelo status. O 400 vem como `invalid_request_error`, sem código estável: o adaptador casa o texto da mensagem ("usage limits", "credit balance is too low") num único ponto do código (`IsConsoleSpendLimit`). Se o provedor mudar o texto, esse 400 volta a `Misconfigured`: o passo 3 do [diagnóstico](#diagnóstico-de-misconfigured) cobre isso, e o teste de unidade avisa o desenvolvedor.
2. **Faixas de cota.** O código só exige cotas maiores que zero. O Terraform é mais estrito (`Ai__DailyQuotaPerAdmin` de 1 a 10000 e `Ai__DailyGlobalLimit` de 1 a 100000). O Terraform manda no ambiente; as duas coisas não conflitam.
3. **Atraso do fake.** O ADR sugere 1500 ms na demonstração; o código padrão é 0 (o ADR e o handoff da #232 dizem que quem liga é o ambiente ou `scripts/demo.sh`). `Ai:Fake:DelayMilliseconds` não está no Terraform.
4. **`Timeout` no fake.** Não lança `Timeout`: espera até o prazo de quem chamou. Só importa para quem testa localmente.
5. **SDK.** O ADR §6.4 diz "SDK oficial" (D4) e o código usa o pacote `Anthropic` 13.10.0 (`Directory.Packages.props` e handoff 249); a tentativa do SDK é desligada (`MaxRetries = 0`, em `AnthropicQuestionDraftGenerator.cs`; handoffs 249 e 251) e a repetição é nossa, só para 429 e 5xx. Tudo isso já está na `main`. Não há diferença para quem opera.
6. **Terraform e o ADR §14.** Os dois ajustes que o ADR pedia ao Terraform (chave só com `Anthropic`; `Fake`/`Off` sem chave) estão na `main` desde o PR #344 (Issues #229 e #182), junto com a exigência de `Ai__Model` e a recusa de `latest`. Não há diferença para quem opera.

## Fontes

- ADR-0004, seções 6.1 (fatos da API na data), 11, 13, 14, 16 e 18; `docs/context/pendencias-ia.md`.
- `infra/railway/README.md` da `main`, com o PR #344: variáveis, padrões, validações, `terraform output ambientes`.
- Handoffs 227, 232, 249, 250 e 251 (branch `issue-250-ia-registro-anthropic`): nomes das opções, motivos de falha, repetição, log, `Development`.
- `main`, conferida em 22/11/2026: `src/Helinho.Application/Ai/AiOptions.cs` (nomes, padrões e mensagens das opções) e `src/Helinho.Web/Composition/Areas/Ia.cs` (aviso em `Development`).
- Documentação da Anthropic citada pelo ADR-0004, lida em 19/11/2026 e **não reconferida** para este runbook: `https://platform.claude.com/docs/en/about-claude/models/overview`, `.../api/errors`, `.../api/rate-limits`, `.../cli-sdks-libraries/sdks/csharp`.
