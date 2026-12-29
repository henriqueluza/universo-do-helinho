# ADR-0010 — Push real por FCM (Android e iPhone) e os cinco gatilhos de notificação

**Data:** 07/12/2026 · **Status:** aceito (Henrique, 11/12/2026) · **Autor:** agente de implementação, Issue #440 · **Decisor:** Henrique (provedor, contas e gatilhos decididos por ele em 07/12/2026; o resto é proposta deste ADR)
**Base:** ADR-0001 §2 (provedores atrás de portas, fake em `Infrastructure`), ADR-0002 §10 (variáveis), ADR-0003 §5 e §6 (fila `QueueJobs`, `IJobHandler`, idempotência, retenção), ADR-0004 §6.4 (SDK oficial × `HttpClient` tipado), ADR-0007 §2.1 (conquistas) e §6 (LGPD, "fornecedor novo exige ADR"), ADR-0008 (estado remoto do Terraform, `ADR-0008-estado-remoto-terraform.md`), ADR-0009 (fila de migrações e nota no ADR-0007 §6), PRD §6, discovery §16, `docs/context/propostas-contrato-api.md` (P9, P17), Issue #440.

**Nível de arquitetura:** `clean`. Este ADR não muda o nível.

**Este PR é só documentação.** Nenhum código, migração ou pacote entra aqui. A seção 16, a última, lista as fatias que viram Issues depois do aceite.

---

## 1. Contexto

Envio real de push e seus gatilhos estão no escopo contratado (PRD §6, "Fora do MVP, dentro do contrato"; discovery §16). Hoje:

- O jogo registra o token do aparelho em `POST /devices/push-token` (P9). `RegisterPushToken` grava `PushTokens (UserId, Token, Platform, RegisteredAt)`; um token pertence a um único usuário (aparelho compartilhado: o registro de outro aluno passa o token para ele).
- O envio é o `FakePushSender` (`src/Helinho.Infrastructure/Fakes/FakePushSender.cs`), registrado sem opção (`src/Helinho.Infrastructure/DependencyInjection/InfrastructureExtensions.cs:15`). A porta `IPushSender.SendAsync(deviceToken, title, body, ct)` não devolve resultado e ninguém a chama.
- A fila persistente do ADR-0003 (`QueueJobs`, `IJobHandler`, `JobPolicy`, `JobResult`) está na `main` e já atende e-mail e IA.

Decisões do Henrique em 07/12/2026, registradas aqui:

| # | Decisão |
|---|---|
| H1 | **Provedor:** Firebase Cloud Messaging (FCM), para Android e iPhone. O iPhone passa pelo APNs, com a chave de autenticação do APNs cadastrada no projeto Firebase. O iPhone entra na primeira entrega |
| H2 | **Contas:** o projeto Firebase e a conta Apple Developer são da **Rock**, a empresa que desenvolve o software, e não da contratante (FUNDHAS) |
| H3 | **Gatilhos:** os cinco entram: (1) evento novo; (2) evento terminando, 24 horas antes; (3) lembrete das missões do dia; (4) conquista desbloqueada; (5) aviso manual escrito no painel |

## 2. Fontes consultadas (todas em 07/12/2026)

| # | Fonte | O que confirma |
|---|---|---|
| F1 | firebase.google.com/docs/cloud-messaging/send/v1-api e `.../reference/fcm/rest/v1/projects.messages/send` (via Context7) | `POST https://fcm.googleapis.com/v1/projects/{project_id}/messages:send`, token OAuth 2.0 com escopo `https://www.googleapis.com/auth/firebase.messaging`, permissão IAM `cloudmessaging.messages.create`, papel "Firebase Cloud Messaging API Admin" para a conta de serviço; campo `validate_only` |
| F2 | firebase.google.com/docs/cloud-messaging/error-codes e `.../reference/fcm/rest/v1/ErrorCode` | `UNREGISTERED` (404), `INVALID_ARGUMENT` (400), `QUOTA_EXCEEDED` (429, espera inicial mínima de 1 minuto), `UNAVAILABLE` (503), `INTERNAL` (500), `SENDER_ID_MISMATCH` (403), `THIRD_PARTY_AUTH_ERROR` (401, chave do APNs inválida ou ausente); payload até 4096 bytes; TTL de 0 a 2.419.200 s |
| F3 | firebase.google.com/docs/cloud-messaging/manage-tokens | Apagar o token ao receber `UNREGISTERED`, ou `INVALID_ARGUMENT` quando o payload é comprovadamente válido |
| F4 | firebase.google.com/docs/admin/setup e `.../reference/admin/dotnet` | SDK oficial `FirebaseAdmin` **3.7.1**; `FirebaseApp.Create(AppOptions, name)`; `AppOptions.HttpClientFactory`; `FirebaseMessagingException.MessagingErrorCode` (`Unregistered`, `InvalidArgument`, `QuotaExceeded`, `SenderIdMismatch`, `ThirdPartyAuthError`, `Unavailable`, `Internal`) |
| F5 | api.nuget.org (registro dos pacotes) e api.osv.dev | `FirebaseAdmin` 3.7.1, publicado em 12/11/2026, Apache-2.0, dependências `Google.Api.Gax.Rest` ≥ 4.15.2, `Google.Apis.Auth` ≥ 1.77.0 e `System.Collections.Immutable`; `Google.Apis.Auth` puxa `Google.Apis`, `Google.Apis.Core` (→ `Newtonsoft.Json` ≥ 13.0.4) e `System.Management`. Licenças Apache-2.0 e BSD-3-Clause. **Nenhuma vulnerabilidade conhecida no OSV** para `FirebaseAdmin` 3.7.1, `Google.Api.Gax.Rest` 4.15.2, `Google.Apis.Auth` 1.77.0, `Newtonsoft.Json` 13.0.4 e `System.Management` 7.0.2 |
| F6 | docs.cloud.google.com/dotnet/docs/reference/Google.Apis (`CredentialFactory`, `GoogleCredential`) | `GoogleCredential.FromFile` está obsoleto por risco de segurança; a recomendação é `CredentialFactory`, que cria a credencial **do tipo pedido** a partir do JSON. `GoogleCredential.FromJson` ainda existe, com aviso sobre configuração não validada |

O que não foi conferido e fica para a Issue do adaptador (seção 16): a assinatura exata de `CredentialFactory.FromJson<ServiceAccountCredential>(…)` na versão que o `FirebaseAdmin` 3.7.1 resolve, e se `FirebaseMessaging.SendAsync` aceita `CancellationToken` (confirmar no Context7, regra `00-engineering.md`).

**Conferido na fatia 1 (#450, 11/12/2026)**, no Context7 e na documentação XML dos pacotes instalados (`FirebaseAdmin` 3.7.1, `Google.Apis.Auth` 1.77.0). Nada muda o desenho; três pontos valem para o adaptador (fatia 3b):

- `CredentialFactory.FromJson<T>(string)` existe e lança `InvalidOperationException` quando o JSON não é do tipo pedido. `AppOptions.Credential` é `GoogleCredential`: o adaptador passa `FromJson<ServiceAccountCredential>(json).ToGoogleCredential().CreateScoped("https://www.googleapis.com/auth/firebase.messaging")`. **O escopo tem de vir aplicado**: o `FirebaseApp` só aplica os escopos padrão dele (entre eles `cloud-platform`) quando `IsCreateScopedRequired` é verdadeiro.
- `FirebaseApp.Create(AppOptions, string)`, `AppOptions.HttpClientFactory`, `FirebaseMessaging.GetMessaging(FirebaseApp)`, `SendAsync(Message, CancellationToken)` e `FirebaseMessagingException.MessagingErrorCode` com os sete códigos da seção 4.2 existem como descritos. `Create` lança `ArgumentException` se o nome já existe.
- A repetição embutida do SDK (`RetryOptions.Default`, interna) faz até 4 tentativas, com espera exponencial e teto de 30 s, só em **503** e falha de transporte; 500 não é repetido pelo SDK e cai na política da fila.

**Conferido na fatia 3b (#453, 11/12/2026).** No `FirebaseAdmin` 3.7.1, `Message.Token` está marcado como obsoleto em favor de `Fid`. O adaptador mantém `Token` (com `#pragma` para CS0618), porque o jogo envia o token de registro do FCM (contrato P24). `CreateWithHttpClientFactory` é aplicado à credencial para que a busca do token OAuth passe pelo mesmo cliente HTTP do envio. O vocabulário de `LastError` é fechado e vem da tabela da seção 4.2: `token_unregistered`, `token_sender_mismatch`, `token_invalid`, `payload_invalid`, `fcm_quota_exceeded` (espera mínima de 1 minuto ou `Retry-After`), `fcm_unavailable` (503, falha de rede e códigos desconhecidos), `fcm_internal`, `fcm_timeout`, `fcm_third_party_auth`, `fcm_unauthenticated`, `fcm_permission_denied`, `fcm_auth_failed` (servidor de token OAuth recusou) e `fcm_auth_unavailable` (servidor de token com 5xx).

## 3. Decisão (resumo)

| # | Decisão | Seção |
|---|---|---|
| D1 | FCM API HTTP v1 pelo **SDK oficial `FirebaseAdmin`**, numa instância nomeada (sem `DefaultInstance`), com a credencial da conta de serviço carregada **só como `ServiceAccountCredential`** | 4 |
| D2 | A porta `IPushSender` passa a receber uma mensagem montada pelo servidor e a devolver um resultado classificado; `FakePushSender` continua o padrão em desenvolvimento e teste | 4.3 |
| D3 | Cinco gatilhos com destinatário, momento, texto fixo e chave de não repetição definidos; **o texto nunca leva nome, matrícula nem dado do aluno**, nem o título digitado do evento | 5 |
| D4 | Travas: janela de **9h às 19h** (Brasília), **uma notificação automática por aluno por dia**, prioridade evento novo > evento terminando > conquista > lembrete; o aviso manual fica fora do limite diário, com limite próprio por unidade | 6 |
| D5 | Aviso manual: master (todas as unidades ou uma) e administrador (só a própria unidade); corpo de 1 a 140 caracteres; título fixo; regras de conteúdo para 6 a 14 anos validadas no servidor; sai 5 minutos depois de confirmado, cancelável; autoria e horário gravados | 7 |
| D6 | Envio pela `QueueJobs`: um trabalho de distribuição por gatilho (`push.fanout`) e um de entrega por aparelho (`push.deliver`), com política própria; token recusado pelo FCM é apagado | 8 |
| D7 | `Push__Provider` = `Fake` \| `Fcm` \| `Off`; `Push__Fcm__ProjectId`; credencial em `Push__Fcm__ServiceAccountJson` (segredo); Terraform com padrão `Fake` na homologação e `Off` na produção | 9 |
| D8 | Contrato do jogo: **P9 não muda de forma**; nova proposta **P24** define a semântica do registro e o payload da notificação (`type`, `screen`, `quiz_type`, `ref`) | 10 |
| D9 | LGPD: Google (FCM) e Apple (APNs) entram como fornecedores; as contas são da Rock, que passa a contratar suboperadores em nome do tratamento da FUNDHAS | 11 |
| D10 | Uma migração própria do push (tabelas `PushNotifications` e `PushNotices`, coluna `LiveEvents.CreatedAt`), em Issue com este ADR como base | 12 |

## 4. Como o servidor fala com o FCM

### 4.1 SDK oficial ou cliente HTTP próprio

| Critério | A. SDK `FirebaseAdmin` 3.7.1 (recomendada) | B. `HttpClient` tipado + `Google.Apis.Auth` para o token | C. `HttpClient` tipado + JWT assinado por nós |
|---|---|---|---|
| Pacote novo | `FirebaseAdmin` e 7 transitivos (F5) | `Google.Apis.Auth` e 4 transitivos | nenhum |
| Token OAuth (assinar JWT RS256, trocar no `oauth2.googleapis.com`, guardar e renovar antes de vencer) | pronto | pronto | **escrito por nós**: código de autenticação próprio, que a `owasp-security` manda evitar |
| Tipos da mensagem e mapeamento de erro | prontos (`Message`, `AndroidConfig`, `ApnsConfig`, `MessagingErrorCode`) | escritos à mão: corpo JSON e leitura de `error.details[].errorCode` | escritos à mão |
| Repetição embutida | o SDK repete 503 e falha de transporte até 4 vezes, com espera exponencial (conferido na #450, seção 2); a política da fila continua mandando | só a nossa | só a nossa |
| Teste sem rede | `AppOptions.HttpClientFactory` (F4) com `HttpMessageHandler` falso | `HttpMessageHandler` falso | `HttpMessageHandler` falso |
| Precedente na casa | ADR-0004 D4: SDK oficial da Anthropic, "o caminho que o fornecedor indica" | — | ADR-0003: Brevo sem SDK (API simples, autenticação por chave fixa) |
| Tamanho estimado do adaptador com testes | 250 a 350 linhas | 350 a 450 | 450 a 550 |

**Decisão (D1): A, SDK oficial.** O que pesa é a autenticação: o FCM HTTP v1 não aceita chave fixa como a Brevo; exige token OAuth de curta duração assinado com a chave privada da conta de serviço. Escrever isso à mão (C) é código de autenticação próprio; B resolve o token, mas deixa o formato da mensagem e o mapeamento de erro conosco, que é a parte que mais envelhece. É o mesmo raciocínio do ADR-0004 D4.

Regras do uso do SDK:

- **Instância nomeada**, `FirebaseApp.Create(options, "helinho-push")`, criada uma vez na subida, dentro do adaptador. Nada de `FirebaseApp.DefaultInstance` nem estado estático fora dele.
- **Credencial restrita ao tipo conta de serviço** (`CredentialFactory`, F6): um JSON de outro tipo (usuário, conta externa) é recusado na subida. Nunca `GoogleCredential.FromFile`, que está obsoleto, nem leitura de arquivo: a credencial vem da variável de ambiente (seção 9).
- **Escopo do token** só `https://www.googleapis.com/auth/firebase.messaging`, não `cloud-platform`.
- **Envio individual** (`SendAsync` de uma mensagem por token), sem `SendEach`/multicast: a fila já dá um trabalho por aparelho (seção 8) e o resultado por token fica exato.
- O log do `HttpClient` do SDK fica em `Warning` (cabeçalho `Authorization` com o token OAuth nunca vai para log), como a Brevo (ADR-0003 §4.4).
- **Caminho de volta:** se a auditoria do pacote (seção 16, fatia 1) reprovar, vale B. A porta não muda.

### 4.2 Classificação das respostas

| Resposta do FCM (F2) | Resultado no adaptador | O que a entrega faz (seção 8) |
|---|---|---|
| 200 | `Sent(messageName)` | `Succeeded`, `ExternalId` = `projects/…/messages/…` |
| `UNREGISTERED` (404) | `TokenInvalid` | apaga o `PushToken`; `Failed` com `token_unregistered` |
| `SENDER_ID_MISMATCH` (403) | `TokenInvalid` | apaga o `PushToken` (token de outro projeto Firebase, por exemplo um build de teste do jogo); `Failed` com `token_sender_mismatch` |
| `INVALID_ARGUMENT` (400) com violação no campo `message.token` | `TokenInvalid` | apaga o `PushToken`; `Failed` com `token_invalid` |
| `INVALID_ARGUMENT` (400) em outro campo | `PayloadInvalid` | **não** apaga o token (F3: o defeito é nosso); `Failed` com `payload_invalid` e log em `Error` |
| `QUOTA_EXCEEDED` (429) | `Transient(retryAfter)` | `Retry`, espera mínima de 1 minuto ou o `Retry-After` |
| `UNAVAILABLE` (503), `INTERNAL` (500), tempo esgotado, falha de rede | `Transient(retryAfter)` | `Retry` com espera exponencial |
| `THIRD_PARTY_AUTH_ERROR` (401): chave do APNs inválida ou ausente | `AccountProblem` | `Suspend` por 15 minutos, log em `Error` (ADR-0003 §6.3). Só afeta iPhone, mas a suspensão é do laço inteiro: Android também espera. Aceito: é falha de configuração que precisa de gente, não de repetição |
| 401/403 do token OAuth (`UNAUTHENTICATED`, `PERMISSION_DENIED`): credencial errada, revogada ou sem o papel | `AccountProblem` | `Suspend` por 15 minutos, log em `Error` |

O código de erro (`LastError`) é sempre do vocabulário fechado acima. Nunca a mensagem do FCM, nunca o token.

### 4.3 Mudança na porta

```csharp
// Helinho.Application/Abstractions — nomes ilustrativos; a Issue do adaptador os fixa.
public interface IPushSender
{
    Task<PushSendResult> SendAsync(PushMessage message, CancellationToken cancellationToken);
}

public sealed record PushMessage(
    string DeviceToken, string Platform, string Title, string Body,
    IReadOnlyDictionary<string, string> Data, string CollapseKey, DateTimeOffset ExpiresAt);

// PushSendResult: Sent(externalId) | TokenInvalid(code) | PayloadInvalid(code)
//               | Transient(code, retryAfter?) | AccountProblem(code)
```

- `Data` leva só os campos da P24 (seção 10). `CollapseKey` vira `android.collapse_key` e `apns-collapse-id`, para que dois avisos do mesmo tipo não se empilhem no aparelho. `ExpiresAt` vira `android.ttl` e `apns-expiration` (o FCM aceita até 28 dias; o nosso maior prazo é o do evento).
- `FakePushSender` passa a devolver `Sent("fake")` e continua sem logar token nem texto. Ele é o padrão em desenvolvimento e teste (seção 9).
- `IPushSender` continua sem tipo do SDK: `FirebaseAdmin` só é referenciado em `Helinho.Infrastructure` (teste de arquitetura NetArchTest já cobre `Application`).

## 5. Os cinco gatilhos

Regras comuns a todos:

- **Destinatário elegível:** aluno com `GuardianApproved = true` (sem aprovação o aluno não entra no jogo; ADR-0007 §6) e com ao menos um `PushToken`. Administrador e master nunca recebem push.
- **Texto fixo no código**, em português, com no máximo 65 caracteres no título e 140 no corpo. **Nunca leva nome, matrícula, usuário, unidade, turma, idade, nota ou desempenho do aluno.** O título do evento também não entra: é texto livre do painel e poderia trazer um nome. Entra só o rótulo do tipo de quiz (vocabulário fechado de cinco) e o título da conquista (catálogo fechado de seis, ADR-0007 §2.1).
- **Condições conferidas duas vezes:** ao distribuir e ao entregar (o evento ainda está ativo, o aluno ainda está aprovado, o token ainda existe), como no e-mail (ADR-0003 §5.3).
- **Não repetição** em duas camadas: a `IdempotencyKey` do trabalho de distribuição (um por gatilho e referência) e o índice único de `PushNotifications (StudentId, Trigger, RefKey)` (seção 12). Quem já recebeu não recebe de novo, mesmo que o trabalho seja reprocessado.

| # | Gatilho | Quem recebe | Quando dispara | Título / corpo | Chave de não repetição (`RefKey`) |
|---|---|---|---|---|---|
| 1 | Evento novo criado no painel | Todos os alunos elegíveis (o evento é global: `LiveEvent` não tem unidade) | Na criação do evento, na mesma transação (`IJobQueue.Enqueue` sem salvar, ADR-0003 §5.5). Fora da janela, sai às 9h do dia seguinte se o evento ainda estiver ativo | "Evento novo no Universo do Helinho!" / "Os quizzes de {tipo} valem mais por tempo limitado. Vem jogar!" | `event-new:{eventId}` |
| 2 | Evento terminando (faltam 24 horas) | Alunos elegíveis que **ainda não responderam** no evento: nenhuma resposta com alternativa (`QuizAnswer.OptionKey` não nulo) a pergunta do `quiz_type` do evento desde `LiveEvent.CreatedAt` | Pelo relógio do push (seção 8.3), no primeiro minuto dentro da janela em que faltam 24 horas ou menos para `EndsAt`. **Não dispara** se o evento foi criado com menos de 24 horas de duração (o gatilho 1 já avisou) | "O evento está acabando!" / "Faltam poucas horas para o evento de {tipo}. Ainda dá tempo de jogar." | `event-ending:{eventId}` |
| 3 | Missões do dia | Alunos elegíveis que **não jogaram no dia** (nenhuma `QuizAnswer` com `AnsweredAt` no dia corrente de Brasília) | Pelo relógio, **às 17h de Brasília**, todos os dias, só se houver ao menos uma missão cadastrada | "Suas missões de hoje estão esperando" / "Complete as missões do dia e ganhe XP extra." | `daily-quests:{yyyy-mm-dd}` |
| 4 | Conquista desbloqueada | O próprio aluno | Na gravação que desbloqueia (`BadgeRules.UnlockAsync`), na mesma transação da resposta. Fora da janela ou sem vaga no dia, **é descartada** (não é adiada) | "Conquista nova!" / "Você desbloqueou \"{título da conquista}\". Veja no seu perfil." | `badge:{badgeCode}` (a `IdempotencyKey` do `push.fanout` leva também o aluno: ver §8.1) |
| 5 | Aviso manual | Alunos elegíveis da unidade escolhida (ou de todas, se master) | 5 minutos depois da confirmação no painel; fora da janela, às 9h do dia seguinte | Título fixo "Recado da sua unidade" (administrador) ou "Recado do Universo do Helinho" (master, todas as unidades) / corpo escrito pelo administrador (seção 7) | `notice:{noticeId}` |

`{tipo}` é o rótulo de exibição do `quiz_type` (Ambiental, Conhecimento, Esportivo, Cultural, Diversidade). `{título da conquista}` sai de `BadgeCatalog`, nunca de texto digitado.

Notas:

- **Gatilho 2, "respondeu no evento".** `LiveEvent` não tem data de início (ADR-0007, #168: o evento usa o banco geral pelo `quiz_type`). A régua é "respondeu ao tipo do evento desde que ele foi criado", e por isso a migração acrescenta `LiveEvents.CreatedAt` (seção 12). Eventos já existentes recebem o instante da migração. Tempo esgotado (P18) não conta como resposta.
- **Gatilho 4 com o jogo aberto.** A conquista é desbloqueada enquanto a criança joga, e o jogo já mostra a conquista na tela. Com o app em primeiro plano, a notificação não aparece na bandeja: o FCM entrega ao app, que decide (Android) ou o sistema não mostra por padrão (iPhone). Ela é útil quando a criança fecha o jogo logo depois. Por ser o de menor urgência, nunca é adiada.
- **Gatilho 1 e eventos de curta duração.** Se o evento termina antes das 9h do dia seguinte, o aviso noturno é descartado.

## 6. Travas

| Trava | Valor | Onde fica |
|---|---|---|
| Janela de envio | **9h às 19h, horário de Brasília (UTC−3, sem horário de verão)**, todos os dias da semana | constante no código (`PushRules`), marcada PROPOSTA, como as regras de conquistas |
| Limite automático | **1 notificação automática por aluno por dia de Brasília** (gatilhos 1 a 4) | constante no código + índice único parcial em `PushNotifications (StudentId, LocalDay) WHERE Trigger <> 'notice'` como última defesa |
| Limite do aviso manual | **2 avisos por unidade por dia**; um aviso do master para todas as unidades conta para cada uma. Não conta no limite automático | consulta em `PushNotices` antes de aceitar o formulário |
| Prioridade | **1. evento novo > 2. evento terminando > 3. conquista > 4. lembrete de missões** | ordem de distribuição |

**Nota (29/12/2026): limite do aviso manual por ambiente.** O limite de 2 continua sendo a regra e o padrão do código (`CreateNotice.DailyLimit`). A variável `Push__NoticeDailyLimit` (inteiro de 1 a 100; vazia vale 2) existe só para a homologação testar a tela de avisos sem esperar o dia seguinte: a aplicação recusa valor fora da faixa na subida e o Terraform recusa a variável em `producao`. O limite automático (1 por aluno por dia) não muda e continua com o índice único.

Como a prioridade funciona, já que os gatilhos chegam em horas diferentes e uma notificação enviada não volta:

- **Quem chega primeiro na janela leva a vaga do dia.** A prioridade decide os empates: quando vários trabalhos de distribuição ficam prontos no mesmo instante (às 9h, quando saem os adiados da noite), o relógio os agenda com 30 segundos de diferença na ordem acima, e o laço do tratador os pega por `NextAttemptAt`.
- **Evento novo sem vaga é adiado**, uma vez, para as 9h do dia seguinte, se o evento ainda estiver ativo nesse horário. É o único que vale a pena guardar.
- **Nota (11/12/2026, fatia 4a): como o adiamento foi feito.** O tratador adia com `Retry` do próprio trabalho (`outside_window` fora da janela, `no_slot` sem vaga), sem criar um segundo trabalho: o payload e a chave `push.fanout:<RefKey>` não mudam, e o processador grava o que já foi distribuído junto com o `Retry`. "Adiado uma vez" vale por motivo: um evento criado à noite espera as 9h (`outside_window`) e, se às 9h ainda não houver vaga, adia mais uma vez (`no_slot`) para as 9h seguintes; depois disso quem continua sem vaga fica sem. **Custo:** cada `Retry` gasta uma das 3 tentativas do §8.2, então esse evento usa as 3 e não sobra folga para erro transitório no último dia. Aceito nesta fatia; se a falta de folga incomodar, subir `MaxAttempts` do fanout.
- **Evento terminando, conquista e lembrete sem vaga são descartados.** O jogo continua mostrando o evento e as missões na Home; ninguém perde nada além do aviso.
- **O lembrete das 17h é naturalmente o último:** só alcança quem não recebeu nada no dia e não jogou.
- **Fora da janela:** gatilhos 1 e 5 esperam as 9h; gatilhos 2 e 3 só são criados dentro da janela; o gatilho 4 é descartado. A entrega que, por repetição, cairia depois das 19h espera as 9h seguintes se o prazo dela (`ExpiresAt`) permitir; senão expira.

Alternativa descartada: segurar os automáticos para um horário único do dia, escolhendo o de maior prioridade. Daria a prioridade exata, mas atrasaria o aviso de evento novo em até um dia e deixaria a conquista sem sentido.

## 7. Aviso manual (gatilho 5)

| Item | Decisão |
|---|---|
| Quem envia | **Master**: para todas as unidades ou para uma. **Administrador**: só para a própria unidade (o filtro de unidade do `AppDbContext` já restringe; o caso de uso confere de novo). Na criação e no cancelamento, a unidade do administrador vem do usuário autenticado, nunca do formulário; a Issue da tela testa o acesso a aviso de outra unidade (IDOR). Aluno nunca |
| Tela | Página nova no painel (`/Avisos`), com lista dos avisos da unidade (quem, quando, para quantos alunos, situação) e formulário. Segue o tema Recreio e o protocolo de design (`10-ui-design.md`) na Issue da tela |
| Tamanho | Corpo de **1 a 140 caracteres** depois de `Trim`, numa linha só. Título fixo (seção 5) |
| Regras de conteúdo (validadas no servidor, com mensagem no campo) | Antes de validar, o texto é normalizado (Unicode NFKC) e dígito é qualquer `\p{Nd}`. O filtro é defesa em profundidade e pode ser contornado (número por extenso, homóglifos); os controles reais são o atraso cancelável e a autoria. Texto puro: sem quebra de linha, sem caractere de controle nem invisível (categorias Unicode `Cc`, `Cf`, `Co`). **Sem link** (`http`, `www.`, domínio com ponto seguido de 2 a 6 letras), **sem e-mail** (`@`), **sem telefone nem sequência de 5 ou mais dígitos** (parece matrícula ou CPF). O formulário lembra: "Não escreva nome de aluno, notas nem dados pessoais. O recado aparece na tela bloqueada do aparelho, que pode ser compartilhado" |
| Regras editoriais (orientação na tela, não validáveis) | Linguagem para 6 a 14 anos; nada de compra, propaganda ou pedido de dado; nada de urgência artificial ("só hoje!") nem medo; recado é sobre a atividade da unidade e do jogo |
| Confirmação | Prévia do aviso como aparece no celular, com o número de alunos que recebem, e botão "Enviar recado" |
| Atraso e cancelamento | O aviso sai **5 minutos depois** da confirmação (ou às 9h, fora da janela). Até sair, o autor, o master ou outro administrador da mesma unidade pode **cancelar**. O cancelamento e o início da distribuição são atômicos entre si: vale o que gravar primeiro. Depois de sair, não há como apagar dos aparelhos |
| Registro | `PushNotices`: autor (`AuthorUserId`), unidade (`UnitId`, nulo = todas), texto, `CreatedAt`, `SendAt`, `CancelledAt`/`CancelledBy`, `SentAt`, `RecipientCount`. Tela de lista mostra autor e horários |
| Retenção | O **texto** é apagado 30 dias depois do envio ou do cancelamento (igual ao assunto de pedido de IA, ADR-0007 §6); autor, datas e contagem ficam como registro de quem enviou o quê e quando |
| Limite | 2 por unidade por dia (seção 6) |

## 8. Envio pela fila

### 8.1 Dois tipos de trabalho

| Peça | `push.fanout` (distribuição) | `push.deliver` (entrega) |
|---|---|---|
| Quem cria | Gatilhos 1 e 4 na transação da regra de negócio; gatilhos 2 e 3 pelo relógio (8.3); gatilho 5 ao confirmar o aviso, com `NextAttemptAt` = `SendAt` | o tratador de `push.fanout` |
| `SubjectId` | o evento, o aluno (conquista), o aviso ou nulo (lembrete) | o `PushToken` |
| `Payload` | `{"v":1,"trigger":"event_new","ref":"<id ou código>"}` e mais nada | `{"v":1,"notificationId":"<id>"}` e mais nada |
| `IdempotencyKey` | `push.fanout:<RefKey>` (ex.: `push.fanout:daily-quests:2026-12-07`). Na conquista é `push.fanout:badge:<código>:<studentId>`: a chave de idempotência é global, e sem o aluno a conquista de um barraria a mesma conquista de todos os outros | `push.deliver:<notificationId>:<pushTokenId>` |
| O que faz | Resolve destinatários, aplica janela, limite e prioridade (seção 6), grava uma linha em `PushNotifications` por aluno e um `push.deliver` por aparelho. Tudo no contexto, salvo junto com a conclusão (ADR-0003 §6.6) | Monta a `PushMessage` com o texto fixo do gatilho (ou o corpo do aviso), chama `IPushSender`, apaga o token quando o FCM diz que é inválido |

O `Payload` segue a regra do ADR-0003 §5.1: sem destinatário, sem token, sem texto digitado. O corpo do aviso fica em `PushNotices` e é lido na entrega; o token fica em `PushTokens` e é lido pelo `SubjectId`.

### 8.2 Política (`JobPolicy`)

| Política | `push.fanout` | `push.deliver` |
|---|---|---|
| Teto de tentativas | 3 | 5 |
| Espera | 1 a 10 min | `min(1 min × 2^(n−1), 30 min)`, com ±20%; nunca menos que o `Retry-After` |
| Lote | 1 | 20 |
| Tempo máximo por item | 60 s (algumas centenas de alunos numa transação) | 10 s |
| Posse | 2 min | 4 min (20 × 10 s + folga) |
| `ExpiresAt` | evento novo: `EndsAt`; evento terminando: `EndsAt`; lembrete: 19h do dia; conquista: 19h do dia; aviso: `SendAt` + 24 h | o da notificação: igual ao da distribuição, limitado a 24 horas |

Nota (fatia 4a): o adiamento do tratador (`Retry` por `outside_window` ou `no_slot`) conta como tentativa; ver a nota do §6.

Nota (fatia 4b): o `push.deliver` decide três pontos. (a) Fora da janela (`outside_window`) o `Retry` para as 9h gasta uma das 5 tentativas, porque a checagem é feita na captura e prever a espera da fila duplicaria a regra do `JobTransition`; se passar do `ExpiresAt`, a fila encerra como `expired`. (b) Token que passou para outro aluno termina `Succeeded` sem envio, porque a notificação é do aluno antigo. (c) `CollapseKey` = `type` (§4.3): dois avisos manuais no mesmo dia se substituem no aparelho. Mantido pelo Henrique em 12/12/2026 (ADR-0011, "Aceite").

Resultados: `Sent` → `Succeeded`; `TokenInvalid` → apaga o token e `Fail`; `PayloadInvalid` → `Fail` com log em `Error`; `Transient` → `Retry`; `AccountProblem` → `Suspend` (ADR-0003 §6.3). O tratador de entrega só apaga o token se ele ainda for o mesmo (`PushToken.Id` e `Token` iguais), para não apagar um registro novo do mesmo aparelho.

### 8.3 Relógio do push

Os gatilhos 2 e 3 não nascem de uma ação de alguém. Um laço a mais no `BackgroundService` da fila (`Composition/Areas/Fila.cs`), a cada minuto, dentro da janela:

- **Lembrete:** se são 17h ou mais e ainda não há trabalho do dia, enfileira `push.fanout` com a chave `push.fanout:daily-quests:<data>`.
- **Evento terminando:** para cada evento ativo com `EndsAt − agora ≤ 24 h` e `EndsAt − CreatedAt > 24 h`, enfileira com a chave `push.fanout:event-ending:<eventId>`.
- **Adiados da noite:** não precisam do relógio. Nota (fatia 4a): o tratador os adia com `Retry` e `NextAttemptAt` = 9h no próprio trabalho (ver a nota do §6), e não com um trabalho novo; o custo é uma tentativa do §8.2 por adiamento.

O índice único de `IdempotencyKey` faz o relógio ser seguro com duas réplicas (deploy) e a cada minuto: a segunda tentativa de enfileirar cai no índice e é ignorada. As linhas finais somem em 30 dias (ADR-0003 §5.6), mas a chave só precisa valer no dia (lembrete) ou até `EndsAt` (evento).

### 8.4 Limpeza

- `PushTokens`: apagado no `TokenInvalid`, na exclusão do aluno (cascata que já existe) e **90 dias sem novo registro** (`RegisteredAt` passa a ser atualizado a cada `POST /devices/push-token` do mesmo aluno, seção 10). O FCM recomenda descartar token parado (F3); 90 dias é a proposta conservadora deste ADR.
- `PushNotifications`: apagadas **30 dias** depois de criadas (limite e não repetição só precisam do dia e do evento).
- `PushNotices`: texto apagado em 30 dias (seção 7).
- A limpeza roda na limpeza diária que o worker já faz (ADR-0003 §5.6).

### 8.5 `Push__Provider = Off`

Nenhum gatilho enfileira nada, o relógio não roda e a tela de avisos mostra "Envio de notificações desligado neste ambiente", sem formulário. Com `Fake`, tudo roda, e a entrega termina no `FakePushSender`.

## 9. Configuração

| Variável | Valores | Padrão | Segredo |
|---|---|---|---|
| `Push__Provider` | `Fake`, `Fcm`, `Off` | `Fake` no código (desenvolvimento e teste); no Terraform, `Fake` na homologação e `Off` na produção | não |
| `Push__Fcm__ProjectId` | id do projeto Firebase da Rock | vazio | não |
| `Push__Fcm__ServiceAccountJson` | JSON da chave da conta de serviço, inteiro, numa linha | vazio | **sim** |

- **Validação na subida** (`ValidateOnStart`): com `Fcm`, `ProjectId` e o JSON são obrigatórios; o JSON precisa ser de `"type": "service_account"`, com `client_email` e `private_key`. Erro de configuração derruba a subida com mensagem que nunca repete o valor. As opções `Push` nunca são escritas em log (nem o objeto inteiro).
- **Projeto Firebase dedicado** ao Universo do Helinho, sem outro produto da Rock no mesmo projeto.
- **Nada no repositório:** nem JSON de exemplo com chave, nem `google-services.json`/`GoogleService-Info.plist` (esses são do jogo, não do servidor).
- **Terraform** (`infra/railway`), na mesma forma que a IA (Issue #350):
  - `ambientes.<nome>.push_provider` (opcional) vence `variaveis_web.Push__Provider`, que vence o padrão `{ homologacao = "Fake", producao = "Off" }`;
  - `variaveis_web.Push__Fcm__ProjectId` (opcional, validado com `^[a-z][a-z0-9-]{4,28}[a-z0-9]$`);
  - `variable "fcm_service_account_json"`, `sensitive = true`, `default = ""`, validada com `can(jsondecode(...))` e `type == "service_account"`, e enviada em `segredos_web` **só** ao ambiente com `Fcm` (vazio não é enviado);
  - validação cruzada: `Fcm` exige o id do projeto e o segredo.
- **Estado do Terraform:** o valor sensível fica no estado remoto (`ADR-0008-estado-remoto-terraform.md`), cifrado no bucket e acessível só ao Henrique, como `brevo_api_key` e `ai_api_key` já ficam.
- Agentes só escrevem o Terraform e rodam `fmt`, `init -backend=false`, `validate` e `tflint`. Criar o projeto Firebase, a conta de serviço, a chave, a chave do APNs e preencher os valores é do Henrique (CLAUDE.md).

## 10. Contrato do jogo (proposta P24)

**`POST /devices/push-token` (P9) não muda de forma:** mesma rota, mesmo corpo `{ "token": "...", "platform": "android" | "ios" }`, mesmas respostas (204; 400 `invalid_push_token`). Muda só o comportamento, que entra como **P24** em `propostas-contrato-api.md`, pendente de aceite do desenvolvedor Unity:

- **Quando o jogo chama:** depois de **todo login** e sempre que o SDK do Firebase entregar um token novo (`OnTokenReceived` no Unity). Repetir a chamada com o mesmo token é barato e atualiza a data de registro; token sem novo registro em 90 dias é descartado.
- **Aparelho compartilhado:** o token passa para o último aluno que o registrou (já é assim). Depois do logout, o aparelho continua recebendo os avisos do último aluno até outro entrar. Aceito porque o texto não tem dado do aluno (seção 5). Uma rota para desvincular no logout (`DELETE /devices/push-token`) fica como melhoria possível, fora desta entrega.
- **iPhone:** o token enviado é o **token de registro do FCM**, não o token do APNs. `platform: "ios"`.
- **Payload da notificação:** mensagem com `notification` (título e corpo, mostrados pelo sistema) e `data`, todos os valores em texto (exigência do FCM):

| Campo de `data` | Valores | Para quê |
|---|---|---|
| `type` | `event_new`, `event_ending`, `daily_quests`, `badge_unlocked`, `notice` | o jogo sabe o que chegou |
| `screen` | `home` (eventos e aviso), `quests` (missões), `profile` (conquista) | tela que o jogo abre ao tocar |
| `quiz_type` | um dos cinco tipos (eventos); `""` nos demais | o jogo pode destacar o quiz do evento |
| `ref` | id do evento (eventos), código da conquista (conquista), id do aviso (aviso); `""` no lembrete | referência estável, sem dado do aluno |

  Campo ausente não existe: os quatro vão sempre, com `""` quando não se aplicam (regra 1.4 do JsonUtility aplicada por analogia). Nenhum campo leva id de aluno, nome ou matrícula.
- **Lado do jogo (para o desenvolvedor Unity, não implementado aqui):** pedir a permissão de notificação depois do login, não na primeira abertura; Android 13+ exige `POST_NOTIFICATIONS`. Usar só o pacote de Messaging do Firebase, **sem Analytics** (público infantil, LGPD art. 14), e conferir se a versão do SDK está na lista de SDKs autocertificados do programa Famílias do Google Play. Os arquivos `google-services.json` e `GoogleService-Info.plist` vêm do projeto Firebase da Rock.

## 11. LGPD

- **Fornecedores novos** (ADR-0007 §6: "fornecedor novo exige ADR"): **Google (Firebase Cloud Messaging)**, que recebe o token do aparelho e o texto do aviso; e **Apple (APNs)**, que recebe o token do APNs e o texto, para iPhone. Ambos tratam fora do Brasil; a transferência internacional se apoia nas cláusulas contratuais dos fornecedores (LGPD, art. 33), como Railway e Brevo.
- **O que sai do sistema:** token do aparelho (identificador on-line, dado pessoal pela LGPD), título e corpo fixos ou o aviso da unidade, e os quatro campos de `data`. **Nenhum** nome, matrícula, usuário, unidade, idade ou desempenho.
- **As contas são da Rock, não da FUNDHAS (H2).** Consequências:
  - A FUNDHAS é a **controladora**; a Rock é **operadora**; Google e Apple passam a ser **suboperadores contratados pela Rock**. O contrato de tratamento de dados entre FUNDHAS e Rock (pendente, ADR-0007 §6 e #37) precisa **autorizar suboperadores** e nomear Google (Firebase) e Apple, com a transferência internacional.
  - A Rock aceita, no console do Firebase, os termos de tratamento de dados do Firebase (Data Processing and Security Terms) e mantém a conta Apple Developer em dia.
  - **Saída do contrato:** os tokens e o identificador do remetente estão presos ao projeto Firebase da Rock, e a chave do APNs à equipe Apple da Rock (o bundle id do app iPhone precisa estar nessa equipe). Se a FUNDHAS quiser assumir, é preciso um projeto Firebase dela, um build novo do jogo com os arquivos novos e o re-registro dos tokens. Isso entra no plano de migração para o repositório da contratante (PRD §6).
- **Termo de consentimento:** o termo de matrícula da FUNDHAS (ADR-0007 §6) precisa citar Google e Apple (#37).
- **Retenção:** seção 8.4. Registros do lado do Firebase seguem a política do Firebase; o sistema não manda nada que identifique o aluno além do token.
- **Antes do primeiro push real com dado real:** contrato de tratamento com a FUNDHAS cobrindo os suboperadores e o registro dos fornecedores, com o Henrique (#37). Até lá, `Fcm` só na homologação, com aparelhos de teste e alunos sintéticos.

## 12. Modelo de dados (uma migração, em Issue própria)

Este ADR é o "ADR próprio" que a regra do contrato congelado (CLAUDE.md) exige para a migração:

| Mudança | Para quê |
|---|---|
| `LiveEvents.CreatedAt` (`timestamptz`, obrigatória; existentes = instante da migração) | gatilho 2, "respondeu no evento" |
| `PushNotifications`: `Id`, `StudentId` (FK, cascata), `Trigger` (`varchar(20)`), `RefKey` (`varchar(80)`), `LocalDay` (`date`), `CreatedAt`; único `(StudentId, Trigger, RefKey)`; único parcial `(StudentId, LocalDay) WHERE Trigger <> 'notice'` | não repetição e limite diário |
| `PushNotices`: `Id`, `AuthorUserId`, `UnitId` (nulo = todas), `Body` (`varchar(140)`, anulável pela limpeza), `CreatedAt`, `SendAt`, `SentAt`, `CancelledAt`, `CancelledBy`, `RecipientCount` | aviso manual, autoria e retenção |

`PushTokens` não muda de esquema: `RegisteredAt` passa a ser atualizado por um método da entidade, sem coluna nova. A migração do push vem depois das duas migrações do ADR-0009 §1 (expandir e contrair CPF e RG): como no ADR-0007 §8, há uma migração por vez no snapshot, e a Issue dela leva `Depende de` da última Issue dessas etapas ainda aberta. Se a etapa de contrair ainda esperar o deploy quando o push for implementado, a ordem entre as duas pode ser trocada na Issue, desde que não fiquem duas no snapshot.

## 13. Modelo de ameaças (OWASP)

| Ameaça | Impacto | Como o desenho trata |
|---|---|---|
| **Vazamento da credencial da conta de serviço** (repositório, log, imagem, estado do Terraform, captura de tela) | Quem tem a chave manda push arbitrário para qualquer aparelho do app: golpe ou conteúdo impróprio para crianças | Só em variável sensível da Railway e no estado remoto cifrado (`ADR-0008-estado-remoto-terraform.md`); nunca em repositório, log ou mensagem de erro; `gitleaks` e `security-scan.sh` no CI. Conta de serviço com **um papel só** ("Firebase Cloud Messaging API Admin"), sem `Editor` nem `Owner`. Rotação a cada 90 dias e revogação imediata no console do Google Cloud se houver suspeita (runbook da fatia de infra). Credencial aceita só como conta de serviço (seção 4.1) |
| **Abuso do aviso manual** (administrador mal-intencionado ou conta de painel tomada) | Mensagem imprópria, golpe ou pedido de dado chegando a centenas de crianças | Só master e administrador da própria unidade (política do painel + filtro de unidade); antiforgery do Razor Pages; texto curto, sem link, e-mail, telefone nem sequência de dígitos; título fixo; 2 por unidade por dia; atraso de 5 minutos cancelável por outro administrador ou pelo master; autoria e horário gravados e visíveis na lista. As contas de painel já têm a política de senha do ADR-0007 §3 |
| **Vazamento de dado da criança no texto** | Nome, nota ou matrícula na tela bloqueada de um aparelho compartilhado e nos registros do Google e da Apple | Texto automático fixo no código; título do evento (texto livre) fora do push; só rótulo de tipo e título do catálogo; validação do aviso manual; `data` sem id de aluno; teste por gatilho que confere o texto contra uma lista de proibidos (nome e matrícula do aluno do teste) |
| **Excesso de notificações** (defeito no relógio ou gatilho em laço) | Spam para crianças; o FCM limita o aparelho | Limite diário com índice único no banco; `IdempotencyKey` por gatilho e referência; janela de envio |
| **Token de outro aluno** (aparelho compartilhado) | Aviso de conquista de A aparece com B logado | Texto sem dado do aluno; o token é do último que registrou (seção 10) |
| **Token ou texto em log** | Vazamento por log | Log só com id do trabalho, tipo, tentativa, classe do resultado e código; `HttpClient` do SDK em `Warning` |

## 14. Consequências

**Positivas**
- Os cinco gatilhos contratados cabem na fila que já existe: sem broker, sem biblioteca de agendamento, sem segundo worker.
- O texto fixo e o `data` sem dado do aluno tornam o vazamento pelo push improvável por construção.
- `Fake` mantém desenvolvimento, testes e homologação sem conta nem credencial; ligar `Fcm` é configuração.

**Negativas e riscos**
- **Pacote novo com 7 transitivos** (incluindo `Newtonsoft.Json`), mantido pelo Google. Mitigação: auditoria na fatia 1 (seção 16) e caminho de volta (seção 4.1, B).
- **Contas da Rock:** a FUNDHAS depende da Rock para o push enquanto o projeto Firebase e a equipe Apple forem dela; a troca exige build novo do jogo (seção 11).
- **Regras de produto decididas sem a contratante:** janela, limite, prioridade, horário do lembrete (17h), textos e regras do aviso. São constantes marcadas PROPOSTA; mudar é um PR pequeno, sem migração. Se a contratante pedir outro horário ou mais de uma notificação por dia, o índice único do limite precisa de migração.
- **Suspensão por erro do APNs para o laço inteiro**, inclusive Android (seção 4.2). Aceito: é configuração quebrada que precisa de gente.
- **Aparelho compartilhado** continua recebendo avisos do último aluno até outro entrar, inclusive conquista e "não jogou hoje". Risco a aceitar junto com este ADR; a saída é uma rota de desvincular no logout (seção 10), que muda o contrato e pede Issue própria.
- **Evento com menos de 24 horas** não tem o gatilho 2; se o gatilho 1 for descartado ou perder a vaga, o aluno não recebe aviso desse evento.
- **P24 precisa chegar ao desenvolvedor Unity** (comunicação da #36), junto com a integração do SDK do Firebase no jogo, que é trabalho do lado de lá.

## 15. Decisões tomadas sem humano (07/12/2026)

Registradas para o aceite; todas reversíveis por PR.

- Número do ADR: 0010 (o 0009 é o das decisões de 07/12/2026, já aceito).
- SDK oficial em vez de cliente próprio (seção 4.1), seguindo o precedente do ADR-0004 D4.
- Janela 9h–19h todos os dias, uma automática por dia, prioridade evento novo > evento terminando > conquista > lembrete (ordem 1 a 4 da seção 6), adiamento só do evento novo (seção 6).
- Lembrete às 17h; "não jogou" = nenhuma resposta no dia de Brasília.
- "Respondeu no evento" = respondeu ao tipo do evento desde a criação dele, com `LiveEvents.CreatedAt` novo.
- Título do evento fora do push; textos fixos da seção 5.
- Aviso manual: 140 caracteres, título fixo, 2 por unidade por dia, atraso de 5 minutos cancelável, texto apagado em 30 dias.
- Token sem novo registro em 90 dias é descartado.
- P9 sem mudança de forma; payload com `type`, `screen`, `quiz_type` e `ref` (P24).
- O ADR-0007 §6 não é editado aqui: este ADR só acrescenta Google e Apple à lista de fornecedores dele (§11), e a lista passa a valer por este ADR. A nota que o ADR-0009 pôs no §6 trata dos dados mínimos e não muda.

## 16. Fatias de implementação

Cada fatia cabe em até 400 linhas (código e testes; gerados e documentação fora da conta). As Issues são abertas depois do aceite deste ADR, sem `agent:authorized` até o Henrique autorizar.

| # | Fatia | Tipo | Tamanho estimado | Depende de |
|---|---|---|---|---|
| 1 | Adicionar `FirebaseAdmin` 3.7.1 (Central Package Management) com `supply-chain-risk-auditor` e `dotnet list package --vulnerable --include-transitive`; conferir no Context7 as APIs da seção 2 | chore(deps) | xs | aceite deste ADR |
| 2 | Migração do push (seção 12): `LiveEvents.CreatedAt`, `PushNotifications`, `PushNotices`, entidades e configurações; atualizar a lista fixa de migrações dos testes de esquema | feat(dados) | s | aceite deste ADR; depois das migrações do ADR-0009 (seção 12) |
| 3a | Porta nova `IPushSender` + `PushMessage`/`PushSendResult`, `FakePushSender` ajustado, opções `Push` com validação na subida e registro `Fake`/`Fcm`/`Off` em `Composition/Areas/Push.cs` (com `Fcm` ainda recusado na subida até a 3b) | feat(push) | s | aceite deste ADR |
| 3b | Adaptador `FcmPushSender` com a classificação da seção 4.2 e testes com `HttpMessageHandler` falso; libera `Fcm` no registro | feat(push) | m (250 a 350) | 1, 3a |
| 4a | `PushRules` (janela, limite, prioridade, textos) e tratador `push.fanout` (destinatários, `PushNotifications`, criação dos `push.deliver`) | feat(push) | m | 2, 3a |
| 4b | Tratador `push.deliver` (monta a mensagem, chama a porta, apaga token inválido), limpeza da seção 8.4 e `RegisteredAt` atualizado no P9 | feat(push) | s | 4a |
| 5 | Gatilhos 1 (evento novo, em `ManageLiveEvents`) e 4 (conquista, em `BadgeRules`), na mesma transação | feat(push) | s | 4a |
| 6 | Relógio do push (seção 8.3) com gatilhos 2 e 3 | feat(push) | s | 4a |
| 7 | Tela `/Avisos` do painel (gatilho 5): formulário, regras de conteúdo, prévia, cancelamento, lista com autoria; protocolo de design e capturas | feat(painel) | m | 4a |
| 8 | Terraform: `Push__Provider`, `push_provider` por ambiente, `Push__Fcm__ProjectId`, `fcm_service_account_json` com validações; runbook `docs/operations/push-runbook.md` (projeto Firebase, conta de serviço com papel mínimo, chave do APNs, rotação, teste de fumaça com aparelho de teste) | chore(infra) | s | 3a (pode correr em paralelo com 3b–7) |
| 9 | Contrato: enviar P24 ao desenvolvedor Unity (comunicação da #36, com o Henrique) | — | — | aceite deste ADR |

Ordem: 1, 2 e 3a em paralelo; 3b depois de 1 e 3a; 4a depois de 2 e 3a; 4b, 5, 6 e 7 em paralelo depois de 4a; 8 depois de 3a. Nenhuma passa de 400 linhas na estimativa; se uma crescer, fatia de novo pela regra de `small-prs.md`. **Ligar `Fcm` na homologação** depende de todas as fatias, da conta e da chave criadas pelo Henrique e do aceite da P24.
