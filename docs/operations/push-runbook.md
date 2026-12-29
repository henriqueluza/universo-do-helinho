# Runbook — push real por FCM (Firebase e APNs)

**Para quem:** Henrique, no navegador e na própria máquina (macOS). **Escrito em:** 11/12/2026 (Issue #459, fatia 8 do ADR-0010).
**Descreve:** o ADR-0010 (`docs/architecture/ADR-0010-push-fcm.md`, aceito em 11/12/2026), §9 (configuração), §11 (LGPD) e §13 (ameaças), e o Terraform de `infra/railway/` desta Issue (`push_provider`, `Push__Fcm__ProjectId`, `fcm_service_account_json`). Formato e terminal do Terraform: os mesmos do [runbook da Railway](railway-runbook.md) e do [runbook da IA](ia-runbook.md).

> **Nada deste runbook foi executado.** Nenhum agente criou projeto, conta de serviço, chave ou chave do APNs, nem rodou `terraform plan` ou `apply`. Os nomes de tela e de papel foram conferidos na documentação oficial do Firebase, do Google Cloud e da Apple em 11/12/2026 ([Fontes](#fontes)), não na tela. Onde a documentação não confirmou o caminho, o passo está marcado **Confira**. Se a tela não bater com o texto, vale a tela.

Só dados sintéticos fora da produção. Nenhum exemplo traz id de projeto, e-mail, chave ou bundle id reais: `projeto-sintetico`, `push@example.org` e `org.example.helinho` são marcadores.

## O que só o Henrique faz

As contas são da **Rock**, não da FUNDHAS (ADR-0010 §11, decisão H2). Em ordem:

1. **Criar o projeto Firebase dedicado** da Rock, só para o Universo do Hélinho, sem Analytics. → [1](#1-projeto-firebase-dedicado)
2. **Aceitar os termos de tratamento de dados do Firebase** no console. → [2](#2-termos-de-tratamento-de-dados)
3. **Criar a conta de serviço** com **só** o papel "Firebase Cloud Messaging API Admin" e a chave JSON. → [3](#3-conta-de-serviço-e-chave-json)
4. **Criar a chave do APNs (`.p8`)** na conta Apple Developer da Rock e cadastrá-la no Firebase com Key ID, Team ID e bundle id. → [4](#4-chave-do-apns-p8)
5. **Ligar `Fcm` só na homologação**, pelo Terraform (`plan` e `apply` são seus). → [5](#5-ligar-fcm-só-na-homologação)
6. **Teste de fumaça** com aparelho de teste e aluno sintético. → [6](#6-teste-de-fumaça)
7. **Rotacionar a chave JSON a cada 90 dias** e saber revogar. → [7](#7-rotação-a-cada-90-dias) e [8](#8-revogação-e-desligamento)

**Antes do primeiro push real com dado real** (produção): contrato de tratamento com a FUNDHAS autorizando Google (Firebase) e Apple como suboperadores, com transferência internacional, e o termo de matrícula citando os dois (#37). Até lá, `Fcm` só na homologação, com aparelhos de teste e alunos sintéticos.

**Dependência de código.** O Terraform desta Issue já envia as variáveis, mas a aplicação só aceita `Push__Provider = Fcm` a partir da fatia 3b (#453, adaptador `FcmPushSender`, que se soma às opções `Push` validadas da 3a, #452); os gatilhos e a tela de avisos vêm nas fatias 4a a 7 (#454 a #458). Ligar `Fcm` em uma versão anterior à 3b derruba a subida do serviço web. Os passos 1 a 4 podem ser feitos antes.

## Variável → onde pegar → onde colocar

| Variável | Onde pegar | Onde colocar | Segredo? | Padrão |
|---|---|---|---|---|
| `Push__Provider` | Não vem do Firebase: `Off`, `Fake` ou `Fcm` | `infra/railway/terraform.tfvars`, em `ambientes.<nome>.push_provider` (vence `variaveis_web.Push__Provider`) | não | `Fake` em `homologacao`, `Off` em `producao` |
| `Push__NoticeDailyLimit` | Não vem do Firebase: avisos manuais por unidade por dia, inteiro de `1` a `100`. Só para teste na `homologacao`; o `plan` recusa em `producao` | `terraform.tfvars` da homologação, em `variaveis_web` (ex.: `Push__NoticeDailyLimit = "100"`). Para voltar ao limite da regra, apague a linha e aplique | não | vazio (a aplicação usa `2`) |
| `Push__Fcm__ProjectId` | Id do projeto Firebase ([1](#1-projeto-firebase-dedicado)), não o nome de exibição | `terraform.tfvars`, em `variaveis_web` | não | vazio |
| `Push__Fcm__ServiceAccountJson` | Chave JSON da conta de serviço ([3](#3-conta-de-serviço-e-chave-json)) | Gerenciador de senhas; no uso, `TF_VAR_fcm_service_account_json` (variável `fcm_service_account_json`). Nunca em `tfvars`, arquivo do repositório, chat, Issue, PR ou captura de tela | **sim** | vazio |
| Chave do APNs (`.p8`), Key ID, Team ID | Conta Apple Developer da Rock ([4](#4-chave-do-apns-p8)) | Só no console do Firebase e no gerenciador de senhas. **Não** passa pelo Terraform nem pela Railway | `.p8` **sim** | — |

`google-services.json` e `GoogleService-Info.plist` são do **jogo**, não do servidor: vão para o desenvolvedor Unity por canal privado e nunca entram neste repositório (ADR-0010 §9).

## 1. Projeto Firebase dedicado

1. Entre em <https://console.firebase.google.com> com a conta Google **da Rock** que vai administrar o projeto (não uma conta pessoal).
2. **Criar um projeto** (*Create a project*). Nome de exibição livre (por exemplo "Universo do Hélinho").
3. **Id do projeto.** O console sugere um id a partir do nome; edite-o antes de continuar se quiser outro. **O id não muda depois de criado.** Ele precisa casar com `^[a-z][a-z0-9-]{4,28}[a-z0-9]$` (6 a 30 caracteres, minúsculas, dígitos e hífen, começando por letra), que é o que o `plan` aceita em `Push__Fcm__ProjectId`.
4. **Google Analytics: desligado.** O público é de 6 a 14 anos (LGPD art. 14) e o ADR-0010 §10 pede o jogo sem Analytics. **Confira:** se o assistente oferecer outros recursos opcionais (assistente de IA, por exemplo), deixe-os desligados.
5. Aceite os Termos do Firebase quando o console pedir. O aceite é da sua conta Google, uma vez só.
6. **Registre os dois apps do jogo** no projeto (ícones Android e Apple na visão geral): o nome do pacote Android e o **bundle id** do iPhone, os mesmos do build do jogo. Baixe `google-services.json` e `GoogleService-Info.plist` e entregue-os ao desenvolvedor Unity por canal privado; apague as cópias locais depois.
7. **Configurações do projeto** (engrenagem ao lado de *Project Overview*) → aba **Cloud Messaging**: confira que **Firebase Cloud Messaging API (V1)** aparece como ativada.

**Confira ao fim do passo:** o projeto só tem os dois apps do jogo; nenhum outro produto da Rock usa esse projeto; Analytics desligado; o id anotado no gerenciador de senhas junto com o resto (não é segredo, mas fica com a chave para não confundir projetos).

## 2. Termos de tratamento de dados

Os Termos do Firebase incluem os **Data Processing and Security Terms** (termos de tratamento e segurança de dados), que regem o Google como operador. O ADR-0010 §11 pede que a Rock os aceite no console e mantenha a lista de suboperadores do Google como referência.

1. No console do projeto: **Configurações do projeto** → procure a seção de privacidade (*Privacy* / *Data privacy*) com os **Data Processing and Security Terms** e aceite-os. **Confira:** a documentação consultada em 11/12/2026 não traz o caminho exato na tela; se não achar, leia os termos em <https://firebase.google.com/terms/data-processing-terms> e procure a opção de aceite nas configurações do projeto ou da conta.
2. Se o console pedir contatos de privacidade (e-mail de notificação de incidente, encarregado), preencha com os da Rock.
3. Guarde a data do aceite e a versão dos termos (a página mostra "última modificação") no registro do contrato com a FUNDHAS (#37). A lista de suboperadores do Google está em <https://firebase.google.com/terms/subprocessors>.

**Confira ao fim do passo:** data e versão anotadas; Google (Firebase) e Apple (APNs) citados como suboperadores na minuta do contrato com a FUNDHAS (#37).

## 3. Conta de serviço e chave JSON

A chave manda push para **qualquer** aparelho do app. Por isso: conta dedicada, **um papel só**, chave em variável sensível e rotação a cada 90 dias (ADR-0010 §13).

**Não use** a conta `firebase-adminsdk-…` que o Firebase cria sozinho nem o botão **Gerar nova chave privada** da aba **Contas de serviço** do console do Firebase: essa conta tem acesso amplo ao projeto. A documentação do FCM recomenda uma conta dedicada com só o papel de envio.

1. Abra <https://console.cloud.google.com>, selecione o **mesmo projeto** (o projeto Firebase é um projeto do Google Cloud com o mesmo id).
2. **IAM e administrador** → **Contas de serviço** → **Criar conta de serviço**.
   - Nome: `helinho-push-homologacao` (uma conta por ambiente; a de produção nasce só quando a produção for ligada).
   - Descrição: "Envio de push do Universo do Hélinho, homologação".
3. **Conceder acesso:** papel **Firebase Cloud Messaging API Admin** (`roles/firebasecloudmessaging.admin`). **Só esse.** Nunca `Editor`, `Owner`, `Firebase Admin` nem outro.
4. Pule a etapa de dar acesso a usuários e conclua.
5. Abra a conta criada → aba **Chaves** → **Adicionar chave** → **Criar nova chave** → **JSON** → **Criar**. O navegador baixa o arquivo `.json`. **Ele não pode ser baixado de novo.**
   - Se aparecer que a criação de chave está **desativada por política da organização** (`iam.disableServiceAccountKeyCreation`, padrão em organizações novas do Google Cloud): é preciso que um administrador da organização da Rock libere a exceção **só neste projeto**. **Confira** com quem administra a organização; não libere para a organização inteira.
6. Guarde o conteúdo no gerenciador de senhas, já numa linha:

   ```sh
   jq -c . "$HOME/Downloads/<arquivo-baixado>.json" | pbcopy
   ```

   Cole no gerenciador de senhas como nota segura ("FCM homologação, chave de DD/MM/AAAA"), limpe a área de transferência (`pbcopy </dev/null`) e **apague o arquivo baixado e esvazie a Lixeira**.

**Confira ao fim do passo:**

- Em **IAM e administrador** → **IAM**, a conta `helinho-push-homologacao@…` aparece com **um** papel: *Firebase Cloud Messaging API Admin*.
- Na aba **Chaves** da conta há **uma** chave ativa, com a data de hoje.
- O arquivo `.json` não existe mais em `Downloads` nem na Lixeira.
- Lembrete de rotação no calendário para daqui a 90 dias ([7](#7-rotação-a-cada-90-dias)).

## 4. Chave do APNs (`.p8`)

Sem ela, o Firebase não entrega no iPhone. A chave é da **equipe Apple da Rock**, e o bundle id do app iPhone precisa estar nessa equipe (ADR-0010 §11).

1. Em <https://developer.apple.com/account>, com a conta da Rock: **Certificates, Identifiers & Profiles** → **Identifiers** → o App ID do jogo (`org.example.helinho` é só marcador). Confira que a capacidade **Push Notifications** está marcada; se não, marque e salve.
2. **Keys** (barra lateral) → botão **+**.
   - **Key Name:** "Helinho push (Firebase)".
   - Marque **Apple Push Notifications service (APNs)** → **Configure**. Escolha o ambiente (**Confira:** a documentação fala em "environment configuration"; para servir ao build de teste e ao da loja, escolha a opção que cobre Sandbox e Production) e o tipo de chave **Team Scoped** ou **Topic Specific** (neste, selecione só o bundle id do jogo; é o mais restrito).
   - **Continue** → **Confirm**.
3. **Download.** O arquivo `AuthKey_<KeyID>.p8` vai para `Downloads`. **A Apple não deixa baixar de novo.**
4. Anote o **Key ID** (aparece na página da chave) e o **Team ID** (em <https://developer.apple.com/account>, seção **Membership details**).
5. No console do Firebase: **Configurações do projeto** → aba **Cloud Messaging** → **Apple app configuration**, no app iPhone do jogo → **APNs Authentication Key** → **Upload**. Envie o `.p8`, preencha **Key ID** e **Team ID** e confirme.
6. Guarde o `.p8`, o Key ID e o Team ID no gerenciador de senhas; apague o `.p8` de `Downloads` e esvazie a Lixeira.

**Confira ao fim do passo:** na aba **Cloud Messaging**, o app iPhone mostra a chave do APNs cadastrada com o Key ID certo; o bundle id do app registrado no Firebase é o mesmo do App ID da Apple e do build do jogo; o `.p8` só existe no gerenciador de senhas.

## 5. Ligar `Fcm` só na homologação

> Antes do `plan`, abra `infra/railway/variables.tf` e a seção "Para ligar o push (FCM)" de `infra/railway/README.md`; se divergirem deste texto, vale o código.

Terminal do Terraform, na raiz do repositório, como no [runbook da Railway, 4.3](railway-runbook.md#43-exportar-os-segredos-sem-deixá-los-no-histórico). **Você** roda `plan` e `apply`; nenhum agente roda.

1. Em `infra/railway/terraform.tfvars` (fora do git), ligue o provedor **no bloco do ambiente** e ponha o id do projeto em `variaveis_web`, mantendo os campos que já existem:

   ```hcl
   ambientes = {
     homologacao = { seed_enabled = true, push_provider = "Fcm" } # mantenha ai_provider, dominio_proprio etc.
   }
   variaveis_web = {
     Push__Fcm__ProjectId = "projeto-sintetico" # o id do passo 1
   }
   ```

2. Exporte o JSON a partir do gerenciador de senhas (copie a nota segura do passo 3):

   ```sh
   export TF_VAR_fcm_service_account_json="$(pbpaste | jq -c .)" && pbcopy </dev/null
   jq -r .type <<<"$TF_VAR_fcm_service_account_json"         # deve imprimir service_account
   jq -r .client_email <<<"$TF_VAR_fcm_service_account_json" # deve ser helinho-push-homologacao@…
   ```

   Não use `read -rs`: a entrada do terminal do macOS pode cortar uma linha colada com mais de 1024 caracteres. Não imprima o JSON inteiro (`echo`, `env`, `printenv`).

3. `terraform plan` e leia o resultado. O `plan` recusa: `push_provider` fora de `Off`/`Fake`/`Fcm`; `Fcm` sem `Push__Fcm__ProjectId` ou sem o JSON; id fora do formato; JSON que não é de conta de serviço (sem `"type": "service_account"`, `client_email` ou `private_key`); `variaveis_web.Push__Provider = "Fcm"` em `producao`. O JSON não aparece na saída.
4. `terraform apply`. **O `apply` reimplanta o serviço `helinho-web`.** Depois, backup cifrado do estado ([5.7 do runbook da Railway](railway-runbook.md#57-backup-cifrado-do-estado)): o JSON passa a ficar no estado.
5. `terraform output ambientes`: no ambiente `homologacao`, `provedor_push = "Fcm"` e, na lista de variáveis, `Push__Provider`, `Push__Fcm__ProjectId` e `Push__Fcm__ServiceAccountJson`.
6. Anote no [registro de mudanças de `ambientes.md`](ambientes.md#registro-de-mudanças) (data, "push real: `push_provider = Fcm` na homologação", sem segredo).

**Produção fica em `Off`.** O `push_provider` vale só para o bloco onde está: com `ambientes = { producao = {} }` no mesmo arquivo, a produção sobe em `Off` e sem o JSON, mesmo com a variável exportada. Lá, `Fcm` só liga por `ambientes.producao.push_provider = "Fcm"`, com uma conta de serviço própria de produção, e só depois do contrato (#37) e do teste de fumaça aqui.

## 6. Teste de fumaça

Com aparelho de teste (um Android e um iPhone, se possível), build do jogo apontando para a homologação e com os arquivos do Firebase do passo 1, e um **aluno sintético** do seed (`aluno01`, por exemplo; [ambientes.md](ambientes.md#usuários-sintéticos)). Nunca um aluno real.

1. **Subida.** Depois do `apply`, `<URL do painel>/health/ready` responde 200 e o log do deploy não tem erro de opções `Push`. Erro de configuração derruba a subida com uma mensagem que nunca repete o valor (ADR-0010 §9). Isso inclui a chave JSON que não monta uma credencial utilizável (mensagem `PushArea.FcmCredentialUnusable`): refaça o passo 3 e confira o JSON colado.
2. **Registro do aparelho.** No aparelho, entre no jogo com o aluno sintético e aceite a permissão de notificação. O jogo chama `POST /api/devices/push-token` (P9/P24) e recebe `204`. Peça ao desenvolvedor Unity o token de registro do FCM que o SDK gerou (log de depuração do build de teste).
3. **Firebase sozinho (opcional, isola o APNs).** No console do Firebase, **Messaging** → nova campanha de notificação → **Send test message** (*Enviar mensagem de teste*) → cole o token. **Confira** o caminho na tela. Chegar no iPhone prova a chave do APNs e o bundle id; se só o Android recebe, o problema está no [passo 4](#4-chave-do-apns-p8).
4. **Ponta a ponta pelo servidor**, entre **9h e 19h de Brasília** (fora disso o aviso espera as 9h, ADR-0010 §6): no painel da homologação, como administrador sintético da unidade do aluno usado, envie um recado pela tela **Avisos** (fatia 7, #458), com texto neutro ("Teste de aviso"). Ele sai **5 minutos** depois.
5. **Confira no aparelho:** chega a notificação com o título "Recado da sua unidade" e o corpo digitado; tocar abre o jogo na Home.
6. **Confira no log** (painel da Railway, serviço `helinho-web`): os trabalhos `push.fanout` e `push.deliver` do aviso terminam com sucesso; nenhuma linha em `Error`. O log só traz id do trabalho, tipo, tentativa, classe do resultado e código; **nunca** o token nem o texto. Se aparecer token ou texto, desligue ([8](#8-revogação-e-desligamento)) e abra Issue.

**Situação na tela Avisos** (#545): vem das entregas, não da distribuição. "Enviado" é o FCM ter aceitado todas; "Enviado em parte", só algumas; "Não entregue", nenhuma (veja o código no log); "Saindo", ainda há entrega na fila; "Sem aparelhos", nenhum aluno da unidade tinha aparelho registrado. Aceito pelo FCM não é o mesmo que exibido no aparelho: isso o servidor não vê.

O que cada código de falha (`LastError`) quer dizer (ADR-0010 §4.2):

| Código / classe | Causa provável | O que fazer |
|---|---|---|
| `AccountProblem` (entrega suspensa por 15 min) | JSON errado, chave revogada ou conta sem o papel; ou, só no iPhone, chave do APNs inválida (`THIRD_PARTY_AUTH_ERROR`) | Conferir o papel no IAM ([3](#3-conta-de-serviço-e-chave-json)) e a chave do APNs na aba Cloud Messaging ([4](#4-chave-do-apns-p8)) |
| `token_sender_mismatch` | O build do jogo usa arquivos de outro projeto Firebase | Trocar `google-services.json`/`GoogleService-Info.plist` pelos do projeto do passo 1 e gerar build novo |
| `token_unregistered`, `token_invalid` | App desinstalado ou token antigo; o servidor apaga o token | Entrar de novo no jogo para registrar um token novo |
| `payload_invalid` | Defeito no servidor, não na configuração | Abrir Issue com o id do trabalho (sem token) |

**Confira ao fim do passo:** a notificação chegou no Android e no iPhone; o log está limpo; a linha no registro de mudanças de `ambientes.md` diz que o teste de fumaça foi feito, com data.

## 7. Rotação a cada 90 dias

A chave JSON não expira sozinha. Rotacione **a cada 90 dias** (lembrete no calendário) e sempre que alguém com acesso a ela sair do projeto.

1. Google Cloud → **IAM e administrador** → **Contas de serviço** → `helinho-push-homologacao` → aba **Chaves** → **Adicionar chave** → **Criar nova chave** → **JSON**. Guarde no gerenciador de senhas como no [passo 3](#3-conta-de-serviço-e-chave-json), item 6, e apague o arquivo.
2. Exporte a chave nova ([5](#5-ligar-fcm-só-na-homologação), item 2), `terraform plan` (só `railway_variable_collection.web` muda) e `terraform apply`. Backup cifrado do estado.
3. Teste de fumaça curto: um recado de teste ([6](#6-teste-de-fumaça), itens 4 a 6).
4. **Só então** apague a chave antiga na aba **Chaves** (ícone de lixeira da chave com a data antiga). Confira que sobra **uma** chave.
5. Apague a nota da chave antiga no gerenciador de senhas e registre a rotação em `ambientes.md` (data, sem segredo).

A chave do APNs (`.p8`) não tem prazo. Troque-a se houver suspeita de vazamento ou se quem a baixou sair da equipe Apple da Rock: crie a nova ([4](#4-chave-do-apns-p8)), cadastre-a no Firebase, faça o teste de fumaça no iPhone e só então **revogue** a antiga em **Keys** na conta Apple.

## 8. Revogação e desligamento

**Suspeita de vazamento do JSON** (apareceu em log, chat, Issue, PR, captura de tela, repositório, ou o estado do Terraform vazou): trate como vazada, mesmo que por um instante.

1. **Primeiro revogue:** Google Cloud → **Contas de serviço** → `helinho-push-homologacao` → aba **Chaves** → apague a chave. Em caso grave, **desative a conta de serviço** inteira (menu da conta → *Desativar*). Daí em diante o envio falha com `AccountProblem` e a entrega fica suspensa: nenhum push sai.
2. **Depois desligue** pelo Terraform: `ambientes.homologacao.push_provider = "Fake"` (ou `"Off"`), `plan` e `apply`. `Fake` e `Off` não exigem o JSON e o Terraform deixa de enviá-lo.
3. Crie chave nova ([3](#3-conta-de-serviço-e-chave-json)) quando a causa estiver entendida e religue ([5](#5-ligar-fcm-só-na-homologação)).
4. Se o estado vazou, siga também o [runbook da Railway, 8.10](railway-runbook.md#810-se-o-estado-ou-um-plano-vazar); o JSON antigo continua no estado e nos backups até a rotação.
5. Registre o incidente (data, o que vazou, o que foi feito, sem o segredo) e leve à contratante: chave de push vazada permite mandar mensagem para crianças.

**Desligar sem incidente** (fim de uso, problema no aparelho): só o item 2. Com `Off`, nenhum gatilho enfileira nada e a tela de avisos diz que o envio está desligado (ADR-0010 §8.5); com `Fake`, tudo roda e a entrega termina no `FakePushSender`, sem sair do servidor.

## Fontes

Consultadas em 11/12/2026:

- Firebase, "Control access to Cloud Messaging" (papéis e recomendação de conta dedicada com *Firebase Cloud Messaging API Admin*): <https://firebase.google.com/docs/cloud-messaging/control-access>
- Firebase, "Send messages using the HTTP v1 API" (papel `roles/firebasecloudmessaging.admin`, aba Cloud Messaging): <https://firebase.google.com/docs/cloud-messaging/send/v1-api>
- Firebase, "Set up a Firebase Cloud Messaging client app on Apple platforms" (Configurações → aba Cloud Messaging → APNs Authentication Key → Upload, com Key ID): <https://firebase.google.com/docs/cloud-messaging/ios/get-started>
- Firebase, aceite dos Termos do Firebase: <https://firebase.google.com/docs/projects/use-firebase-with-existing-cloud-project>
- Firebase Data Processing and Security Terms e suboperadores: <https://firebase.google.com/terms/data-processing-terms>, <https://firebase.google.com/terms/subprocessors>
- Apple, "Create a private key" (Keys → +, Configure no APNs, Team Scoped ou Topic Specific, download único do `.p8`): <https://developer.apple.com/help/account/keys/create-a-private-key/>
