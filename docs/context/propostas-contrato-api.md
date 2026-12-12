# Propostas de contrato da API (P1–P24)

**Status: pendente de aceite do desenvolvedor Unity.**

Aprovadas por Henrique em 09/11/2026 **para o MVP, como PROPOSTA**. Fecham as lacunas de `rotas-api.md` (seções 4 e 5) e as inconsistências entre os exemplos. As Issues de abertura congelam o contrato com elas. Nenhuma foi aprovada pela contratante nem aceita pelo desenvolvedor Unity; uma recusa ou mudança exige ADR novo.

Onde este arquivo e `rotas-api.md` divergirem, vale este arquivo.

**Revisão de 01/12/2026 (ADR-0006):** `rotas-api.md` passou à versão de 30/11/2026 do desenvolvedor Unity. P1 e P10 mudaram; P17–P22 são novas e respondem às lacunas 5.6, 5.6b, 5.7 e 5.8, à regra 1.9 e à rota `GET /curiosities`. P17–P20 são PROPOSTA aprovada por Henrique para implementação, pendente de aceite da contratante. P21, P22 e P23 foram decididas no ADR-0007 (01/12/2026).

**Revisão de 07/12/2026 (ADR-0010):** P24 é nova e define o push real por FCM: quando o jogo registra o token e o que chega no payload da notificação. P9 não muda de forma. PROPOSTA pendente de aceite do desenvolvedor Unity e do aceite do ADR-0010.

| # | Tema | Proposta |
|---|---|---|
| P1 | Corpo do `POST /login` | `{ "username": "...", "password": "..." }`, nome de campo definido pelo jogo na versão de 30/11/2026 (antes era `login`). O campo `username` aceita matrícula, usuário ou e-mail |
| P2 | Sessão | Token opaco, guardado no servidor só como hash, validade de 8 h, **sem refresh** (o app refaz o login). `expires_at` em ISO 8601 UTC |
| P3 | `POST /logout` | Revoga o token no servidor. Responde 204 sem corpo |
| P4 | Erros | Corpo `{ "error": "<código>", "message": "..." }`. 401 `invalid_credentials`, 401 `token_expired`, 403 `forbidden`. Conta não aprovada pelo responsável responde `forbidden` |
| P5 | Sem evento em `GET /live-event` | `200 { "has_event": false }`, não 204 |
| P6 | Missão genérica em `GET /quests/daily` | `quiz_type: ""`, nunca `null` |
| P7 | Datas | Sempre texto ISO 8601 em UTC com sufixo `Z` |
| P8 | Sessão de quiz | O servidor mantém a sessão por aluno e tipo de quiz. `GET /quiz/random` devolve a pergunta corrente da sessão, com `position` e `total`. Responder de novo a mesma pergunta devolve o mesmo resultado, sem somar XP |
| P9 | `POST /devices/push-token` | `{ "token": "...", "platform": "android" }`. Responde 204. Só registra; não há envio no MVP. Envio real e semântica do registro: P24 |
| P10 | `POST /user/inventory` | Responde 200 com a seleção gravada, no formato do GET, com `slot` (atende a lacuna 5.6b e a regra 1.9) |
| P11 | `GET /user/badges` | Parâmetro `?page=1`; tamanho de página fixo no servidor: 24 (182 conquistas = 8 páginas). `page` ausente vale 1; inválida (menor que 1, não numérica ou fora de `int`) responde 400 `invalid_page`; além do fim devolve `badges: []` |
| P12 | Catálogo de customização | Fixo no jogo; não há rota |
| P13 | XP, níveis e conquistas | Fórmula simples, documentada como PROPOSTA; cerca de 10 conquistas fictícias |
| P14 | Identificadores de login | No seed, matrícula, usuário e e-mail são únicos por aluno. A regra definitiva de unicidade continua pendente |
| P15 | Filtro por faixa etária no painel | Presente em Alunos, Questões, Dashboard e Desempenho |
| P16 | Prefixo da API | Todas as rotas ficam sob `/api` (`POST /api/login`, `GET /api/profile`…). A URL base entregue ao jogo já inclui `/api`, então os caminhos relativos do contrato não mudam. O painel fica na raiz do mesmo host |
| P17 | Status e corpo (regra 1.9) | Sucesso com dado é 200 com objeto JSON na raiz; sucesso sem dado é 204 sem corpo (`/logout`, `/devices/push-token`). Nunca 200 com corpo vazio. O jogo só distingue 401, 403 e 404; os demais códigos (400, 409, 429, 5xx) viram falha genérica, e o `error` no corpo continua valendo para log e suporte |
| P18 | Tempo esgotado em `POST /quiz/{question_id}/answer` (lacuna 5.7) | `option_id` vazio, só espaços ou ausente é tempo esgotado, não erro: 200 na forma de sempre, com `is_correct: false`, `xp_gained: 0`, `correct_option_id`, `correct_answer_text` e `explanation` preenchidos. Conta como resposta errada na sessão (`position` avança, `has_next` normal), na sequência (`streak_count` zera) e nas estatísticas; **não** soma às missões. Idempotência de P8 mantida. `option_id` preenchido e inexistente continua 400 `invalid_option`. Sem campo `timed_out` |
| P19 | Slots do avatar em `/user/inventory` (lacuna 5.8) | Cada item ganha `slot`. Até 20 itens; `id` e `slot` em `^[a-z0-9-]{1,40}$`; `slot` sem repetição e dentro dos 18 da tabela de `rotas-api.md` §3.5; `type` igual ao do slot na tabela; `name` obrigatório, até 120 caracteres. Mais de um item com o mesmo `type` é aceito em slots diferentes. O POST substitui a lista inteira, sem mesclar. O backend não valida `id` contra o catálogo do jogo (P12). Item gravado antes dos slots volta com `slot: ""` (nunca `null`, regra 1.4); o jogo descobre o slot pelo `id` |
| P20 | `GET /curiosities` | Até 10 curiosidades ativas, sorteadas a cada chamada (sem ordem fixa, então cada visita varia), só dos cinco `quiz_type`. Sem curiosidade ativa: 200 `{ "curiosities": [] }`. `id` é o código estável da curiosidade (ex.: `cur-amb-001`). Sem controle de repetição por aluno no MVP. Conteúdo: seed fictício; cadastro pelo painel em Issue própria |
| P21 | Quantidade de missões em `GET /quests/daily` | **Decidido (ADR-0007):** no máximo três missões cadastradas; o painel recusa a quarta, e o jogo trava a expectativa em três. Cada missão tem tipo interno (`answer`, `correct`, `streak`), que não vai no payload. Tempo esgotado não soma em nenhum tipo |
| P22 | Arte e paginação das conquistas (lacuna 5.6) | **Decidido (ADR-0007):** opção 1 do jogo. As conquistas são as seis com arte (`amigo-da-natureza`, `cem-perguntas`, `curioso-do-mes`, `leitor-da-lia`, `nivel-10`, `visitou-o-atelie`), o `id` é o identificador de arte e `visual` repete o `id`. O Perfil mostra a página 1, que traz as seis. Regras de desbloqueio no ADR-0007 §2.1 |
| P23 | `POST /forgot-password` (seção 6) | **Decidido (ADR-0007):** rota anônima, corpo `{ "username": "..." }` (matrícula, usuário ou e-mail). Responde **sempre 204 sem corpo**, exista a conta ou não. Se o aluno existe, está aprovado e tem e-mail do responsável, a API envia ao responsável o e-mail de troca de senha (ou de primeiro acesso, se não há senha). Mesmo limite de taxa do login (`Api:Auth:LoginRateLimit`/`LoginRateWindow`, por IP, contagem separada); estourado, 429. Implementado na #368: reaproveita o trabalho `email.student-access` do botão "Enviar acesso", não duplica se há envio pendente e respeita 3 por hora por aluno; corpo inválido, outro Content-Type, conta de administrador e aluno não aprovado também dão 204 |
| P24 | Push real (ADR-0010) | **PROPOSTA (ADR-0010 §10), pendente de aceite do desenvolvedor Unity.** `POST /devices/push-token` não muda de forma. O jogo chama depois de todo login e sempre que o SDK do Firebase entregar token novo; repetir com o mesmo token atualiza a data de registro, e token sem novo registro em 90 dias é descartado. No iPhone vai o token de registro do FCM (não o do APNs), com `platform: "ios"`. O token pertence ao último aluno que o registrou. A notificação traz `notification` (título e corpo) e `data` com quatro campos de texto, sempre presentes: `type` (`event_new`, `event_ending`, `daily_quests`, `badge_unlocked`, `notice`), `screen` (`home`, `quests`, `profile`), `quiz_type` (tipo do evento ou `""`) e `ref` (id do evento, código da conquista, id do aviso ou `""`). Nenhum campo nem texto leva id, nome ou matrícula do aluno. Do lado do jogo: só o pacote de Messaging do Firebase, sem Analytics; permissão pedida depois do login |

## Códigos de erro (P4)

| Situação | HTTP | `error` | O que o jogo faz |
|---|---|---|---|
| Credencial errada ou usuário inexistente | 401 | `invalid_credentials` | Pede a credencial de novo |
| Token vencido ou revogado | 401 | `token_expired` | Volta para a tela de login |
| Sem permissão, ou conta não aprovada pelo responsável | 403 | `forbidden` | Mostra aviso; não adianta tentar de novo |
| `quiz_type` ausente ou fora dos cinco tipos em `GET /quiz/random` (PROPOSTA, pendente de aceite da contratante) | 400 | `invalid_quiz_type` | Não deve ocorrer; indica erro do jogo |
| Sem perguntas ativas para o tipo e a faixa do aluno em `GET /quiz/random` (PROPOSTA, pendente de aceite da contratante) | 404 | `no_questions` | Mostra aviso de que o quiz ainda não está disponível |
| `page` inválida em `GET /user/badges` (PROPOSTA, pendente de aceite da contratante) | 400 | `invalid_page` | Não deve ocorrer; indica erro do jogo |
| `option_id` preenchido e inexistente na pergunta em `POST /quiz/{question_id}/answer` (vazio ou ausente é tempo esgotado, P18) (PROPOSTA, pendente de aceite da contratante) | 400 | `invalid_option` | Não deve ocorrer; indica erro do jogo |
| Pergunta que não é a corrente da sessão do aluno (ou inexistente) em `POST /quiz/{question_id}/answer` (PROPOSTA, pendente de aceite da contratante) | 409 | `question_not_current` | Busca a pergunta corrente de novo em `GET /quiz/random` |
| `POST /user/inventory` fora das regras de P19: mais de 20 itens, `id` ou `slot` fora de `^[a-z0-9-]{1,40}$`, slot repetido ou fora dos 18, `type` diferente do slot, `name` vazio ou acima de 120 caracteres (PROPOSTA, pendente de aceite da contratante) | 400 | `invalid_inventory` | Não deve ocorrer; indica erro do jogo |
| `POST /devices/push-token` com `token` vazio, acima de 512 caracteres ou `platform` diferente de `android`/`ios` (PROPOSTA, pendente de aceite da contratante) | 400 | `invalid_push_token` | Não deve ocorrer; indica erro do jogo |
| Servidor sem vaga: fila de login cheia (`POST /login`, rajada de alunos no mesmo segundo) ou banco indisponível em qualquer rota (pool de conexões esgotado, timeout; #482). Vem com `Retry-After` em segundos | 503 | `service_unavailable` | Falha genérica (P17); o aluno tenta de novo |

## Regras do JsonUtility

As nove regras da seção 1 de `rotas-api.md` valem para todas as rotas, inclusive as novas (`/logout`, `/devices/push-token`, `/curiosities`) e para o corpo de erro.

## Regras do POST /quiz/{question_id}/answer (PROPOSTA, pendente de aceite da contratante)

- XP só no acerto: 10 por pergunta (P13); errar ou deixar o tempo esgotar (P18) não tira XP. `next_level_xp` segue `LevelPolicy`.
- `streak_count`: acertos seguidos do aluno em qualquer sessão; o erro zera. Derivado das respostas gravadas.
- Idempotência (P8): reenviar a pergunta já respondida devolve o resultado da primeira resposta, mesmo com `option_id` diferente, sem somar XP; vale para requisições simultâneas. `current_xp` do reenvio é o XP atual do aluno.
- `has_next` é falso na última pergunta da sessão, que é encerrada na mesma gravação.
- Missões: cada resposta com alternativa soma 1 às missões genéricas e às do tipo da pergunta, até a meta, no dia de Brasília (UTC−3). Missões do tipo "seguidas" ainda não têm regra própria (a entidade não distingue o tipo de meta).
