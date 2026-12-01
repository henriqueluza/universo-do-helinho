# Contrato de API: Universo do Helinho

Documento de referência para a integração entre o jogo (Unity) e a API.

> **Versão de 30/11/2026** (documento do desenvolvedor Unity "Rotas API - Helinho_301126"). Substitui a versão anterior deste arquivo.
> As decisões do backend que fecham as lacunas abaixo estão em [`propostas-contrato-api.md`](propostas-contrato-api.md) (P1–P23). Onde os dois divergirem, vale o arquivo de propostas. A mudança de contrato desta versão está registrada no [ADR-0006](../architecture/ADR-0006-contrato-api-v301126.md).

* **Cliente:** Unity 6000.6.0f1, Android (iOS depois), HTTP via UnityWebRequest.
* **Serialização:** JsonUtility, o serializador nativo da Unity. Sem bibliotecas externas. Isso impõe as regras de formato da seção 1, que valem para todas as rotas.
* **Transporte:** HTTPS obrigatório. O Android bloqueia tráfego em texto puro desde o 9.
* **Autenticação:** token no header `Authorization` em toda rota exceto `POST /login`.

---

## 1. Regras de formato, válidas para todas as rotas

O JsonUtility é rápido e não aumenta o APK, mas é limitado. As nove regras abaixo não são preferência de estilo, são o que ele consegue ler.

**1.1. Objeto na raiz, nunca array solto.** `[{...}, {...}]` no topo do JSON não desserializa. Todo array vai dentro de um campo nomeado.

**1.2. Sem chave dinâmica.** Nada de `{"ambiental": {...}, "conhecimento": {...}}`. Dicionário não existe para o serializador da Unity. Use lista de objetos com o identificador como campo.

**1.3. Os nomes dos campos batem exatamente com os campos da classe em C#**, inclusive maiúscula e minúscula. Não há atributo para renomear chave. O contrato é snake_case e as classes do jogo também serão.

**1.4. Campo ausente não é distinguível de zero.** Se a chave não vem, o campo fica com o valor padrão do tipo. Sempre que a ausência de um bloco significar alguma coisa, mande um booleano explícito junto, ou responda 204 sem corpo.

**1.5. Data e hora como texto ISO 8601 ou timestamp Unix.** O serializador não lê `DateTime`. O jogo converte.

**1.6. Enum como texto no payload.** O JsonUtility serializa enum como número e erraria a leitura de uma string. Mande texto; o jogo recebe como string e mapeia.

**1.7. Uma forma por rota, sem polimorfismo.** Nada de um campo `type` que muda o resto do objeto conforme o valor.

**1.8. Sem array de array e sem lista dentro de lista direto.** Aninhar é objeto dentro de array.

**1.9. Status e corpo andam juntos, em toda rota, inclusive nos POST.**

| Situação | Status | Corpo |
| :---- | :---- | :---- |
| Deu certo e há o que devolver | 200 (ou outro 2xx) | Objeto JSON na raiz (regra 1.1) |
| Deu certo e não há nada a devolver | 204 | Nenhum |
| Erro | 4xx ou 5xx | Livre; o jogo decide pelo status |

200 com corpo vazio é lido como **erro de formato**, e não como sucesso: sem corpo, o jogo não tem objeto para ler (regras 1.1 e 1.4). Se a rota não tem o que devolver, a resposta é 204. Se quiserem devolver só uma confirmação, um objeto como `{}` ou `{"ok": true}` também serve.

Nos erros, o jogo distingue hoje 401 (credencial inválida), 403 (sem permissão) e 404 (não encontrado). Qualquer outro 4xx ou 5xx vira falha genérica do servidor.

---

## 2. Princípios do contrato

**Valores crus, o jogo formata.** A API manda `current: 3, total: 10`; o app escreve "Continuar 3/10". Redação e idioma ficam no jogo, e trocar uma palavra não exige deploy do backend.

**Cor nunca vem no payload.** Cinco componentes recebem cor; todas derivam do tipo de quiz, que é a fonte única.

**Modelos de domínio compartilhados, não um DTO por tela.** É por isso que `/profile` serve a Home e o Perfil, em vez de existirem duas rotas quase iguais.

**Fixo no jogo, não vira rota:** os seis personagens e os nomes dos lugares do mapa.

### Os cinco tipos de quiz

Valores possíveis de `quiz_type`: `ambiental`, `conhecimento`, `esportivo`, `cultural`, `diversidade`.

Cada tipo pertence a um personagem, pelos três ícones de tema que o card dele traz no guia de produto do cliente:

| personagem | tema no guia | quiz_type |
| :---- | :---- | :---- |
| Flora | natureza, sustentabilidade, consciência | ambiental |
| Byte | tecnologia, inovação, acessibilidade | conhecimento |
| Luna | música, arte, expressão | cultural |
| Max | esportes, saúde, cooperação | esportivo |
| Lia | neurodiversidade, empatia, respeito | diversidade |

O quiz da Lia é sobre **diversidade e inclusão**.

Helinho é o anfitrião da praça central e não tem quiz, então são cinco tipos para seis personagens.

---

## 3. Rotas

### 3.1. Login

#### POST /login

Envia a credencial. É a única rota sem `Authorization`.

Corpo enviado pelo jogo:

```json
{
  "username": "joao.silva",
  "password": "..."
}
```

Resposta:

```json
{
  "token": "eyJhbGciOiJIUzI1NiIs...",
  "expires_at": "2026-10-22T18:40:00Z",
  "user_id": "4812"
}
```

* **Credencial errada é 401.** É o que faz o jogo mostrar "usuário ou senha não conferem". Qualquer outro erro vira o aviso de falha de conexão, sem culpar a criança.
* **200 sem token é tratado como falha.** Pela regra 1.4, campo ausente chega vazio sem erro, e o jogo não abre o Início com sessão vazia.
* **O jogo não guarda a sessão entre aberturas.** O login é pedido toda vez que o app abre, e o token vive só na memória. Foi decisão do jogo, pensando em tablet compartilhado de escola. O token só precisa valer o tempo de uma sessão de uso.

Sem perfil junto, de propósito: o perfil é consultado de novo na tela de Perfil, e duas fontes para o mesmo dado divergem com o tempo.

#### POST /forgot-password

Rota nova, decidida pelo backend em 01/12/2026 (P23, ADR-0007) para a tela "Esqueci a senha" do jogo, que hoje não dispara nada. Também não leva `Authorization`.

Corpo enviado pelo jogo:

```json
{ "username": "joao.silva" }
```

Resposta: **sempre 204 sem corpo**, exista a conta ou não. Se o aluno existe, está aprovado e tem e-mail do responsável, o responsável recebe o link para definir uma senha nova. O jogo mostra sempre a mesma mensagem, algo como "se a conta existir, o responsável vai receber um e-mail". Muitas tentativas seguidas respondem 429, que o jogo trata como falha genérica.

**Nota do backend:** `username` aceita matrícula, usuário ou e-mail. O 204 vale também para corpo inválido, outro `Content-Type`, aluno não aprovado, sem e-mail do responsável e conta de administrador; o jogo não consegue distinguir esses casos, de propósito. O limite de taxa é por IP, igual ao do login, mas com contagem própria. Um novo pedido enquanto o e-mail anterior ainda está na fila não gera outro envio.

---

### 3.2. Home

#### GET /profile

Serve a Home **e** o Perfil.

```json
{
  "display_name": "Léo Martins",
  "avatar": "leo-01",
  "level": 7,
  "level_name": "Explorador",
  "current_xp": 320,
  "next_level_xp": 500
}
```

* **`next_level_xp` é o limiar do próximo nível, não o que falta.** O jogo calcula os 180 e enche a barra. O nome foi escolhido de propósito: as duas leituras fecham a conta, e um desencontro só apareceria no olho, com a barra enchendo errado.
* `level_name` vem nas duas telas, embora a Home hoje só mostre o número. É para a API já cobrir uma mudança de layout sem virar rota nova.

#### GET /live-event

```json
{
  "has_event": true,
  "id": "festival-conhecimento-2026",
  "title": "Festival do Conhecimento",
  "subtitle": "XP em dobro com o Byte",
  "quiz_type": "conhecimento",
  "ends_at": "2026-10-24T23:59:00Z"
}
```

Sem evento:

```json
{ "has_event": false }
```

* O `has_event` existe por causa da **regra 1.4**: sem ele o jogo não distingue "não tem evento" de "deu erro e veio vazio". 204 sem corpo também resolve; escolha uma.
* O "TERMINA EM 2h" da faixa sai do `ends_at`, não vem pronto.
* Um evento aponta para **um** `quiz_type`, não vários. Ele não cria categoria nova, só destaca a existente enquanto durar.

#### GET /quizzes/progress

```json
{
  "progress": [
    { "quiz_type": "ambiental",    "current": 3,  "total": 10, "state": "in_progress" },
    { "quiz_type": "conhecimento", "current": 12, "total": 20, "state": "in_progress" },
    { "quiz_type": "cultural",     "current": 0,  "total": 10, "state": "not_started" },
    { "quiz_type": "esportivo",    "current": 0,  "total": 10, "state": "new" },
    { "quiz_type": "diversidade",  "current": 0,  "total": 10, "state": "locked" }
  ]
}
```

Embrulhado em `progress` por causa da **regra 1.1**.

---

### 3.3. Quiz

#### GET /quiz/random?quiz_type=ambiental

**Precisa aceitar o tipo de quiz como parâmetro.** Tocar num personagem do mapa abre o quiz daquele personagem, então não pode ser sorteio entre todas as categorias. Este é o único ponto do contrato que mudou de requisito depois de escrito.

```json
{
  "question_id": "q-8841",
  "quiz_type": "ambiental",
  "statement": "O que ajuda a evitar que o plástico chegue ao mar?",
  "options": [
    { "id": "a", "label": "Jogar embalagens no mar" },
    { "id": "b", "label": "Usar sacola reutilizável" },
    { "id": "c", "label": "Deixar a torneira aberta" },
    { "id": "d", "label": "Queimar o lixo no quintal" }
  ],
  "position": 3,
  "total": 10,
  "time_limit": 30
}
```

PROPOSTA do backend, pendente de aceite da contratante: `time_limit` é fixo em 30 segundos. `total` = min(10, perguntas disponíveis para o tipo e a faixa do aluno). Erros: 400 `invalid_quiz_type` e 404 `no_questions` (ver P4 e P8 em `propostas-contrato-api.md`).

#### POST /quiz/{question_id}/answer

Envia:

```json
{ "option_id": "b" }
```

**O `option_id` pode vir vazio.** É a resposta por tempo esgotado: a pergunta tem `time_limit`, o jogo conta, e quando zera ele manda a resposta sem alternativa escolhida. Precisa responder a mesma forma, com `is_correct: false` e os campos da resposta certa preenchidos, porque é deles que a tela de erro é feita. Ver a lacuna 5.7.

Responde:

```json
{
  "is_correct": true,
  "correct_option_id": "b",
  "correct_answer_text": "Usar sacola reutilizável",
  "explanation": "Sacola reutilizável evita que o plástico chegue ao mar.",
  "xp_gained": 10,
  "streak_count": 2,
  "current_xp": 330,
  "next_level_xp": 500,
  "has_next": true
}
```

**Esta resposta preenche a tela de feedback inteira**, por isso ela é maior que as outras. O acerto mostra o XP ganho e a sequência; o erro mostra qual era a resposta certa, e é daí que vem `correct_answer_text`.

---

### 3.4. Missões

#### GET /quests/daily

```json
{
  "renews_at": "2026-10-23T03:00:00Z",
  "quests": [
    { "id": "q1", "title": "Responder 5 perguntas",   "current": 3, "total": 5, "reward_xp": 30, "quiz_type": "" },
    { "id": "q2", "title": "Acertar 3 seguidas",      "current": 1, "total": 3, "reward_xp": 50, "quiz_type": "" },
    { "id": "q3", "title": "Jogar no Ateliê da Luna", "current": 0, "total": 1, "reward_xp": 40, "quiz_type": "cultural" }
  ]
}
```

* Concluídas e total saem da **contagem da lista**, não vêm como campo.
* `quiz_type` vazio significa missão genérica, sem personagem atrás. Como a **regra 1.4** impede distinguir ausente de vazio, mande string vazia `""` em vez de `null`. (O exemplo original trazia `null`; está corrigido acima para `""`, conforme P6.)
* A lista é de **tamanho variável**. A interface atual assume três cartões; adaptar com "Ver mais" ou paginação é trabalho reconhecido do lado do jogo.
* **O que o jogo faz hoje:** preenche os três cartões desenhados e registra aviso no log quando vem número diferente, em vez de descartar em silêncio. Resposta do backend (P21): **são no máximo três por dia**; o jogo pode travar a expectativa em três.

#### GET /quests/daily-bonus

```json
{
  "reward_xp": 100,
  "required_quests": 3
}
```

---

### 3.5. Perfil

#### GET /profile

A mesma de 3.2.

#### GET /user/stats

```json
{
  "performance": [
    { "quiz_type": "conhecimento", "percentage": 0.78 },
    { "quiz_type": "ambiental",    "percentage": 0.92 },
    { "quiz_type": "esportivo",    "percentage": 0.54 },
    { "quiz_type": "diversidade",  "percentage": 0.35 },
    { "quiz_type": "cultural",     "percentage": 0.20 }
  ],
  "answered_questions": 184,
  "correct_average_questions": 0.71
}
```

**`correct_average_questions` vem da API, não é calculado no jogo.** O fator de cálculo pode mudar, e o cliente precisa do mesmo número no dashboard dele. Repare que a média simples das categorias não fecha com esse valor, e está certo: são contas diferentes.

#### GET /user/badges

Paginável. São 182 conquistas no catálogo.

```json
{
  "badges": [
    { "id": "primeiro-passo", "title": "Primeiro passo",   "unlocked": true,  "visual": "..." },
    { "id": "guardiao-vila",  "title": "Guardião da Vila", "unlocked": false, "visual": "..." }
  ],
  "page": 1,
  "total_pages": 8
}
```

**Lacuna 5.6 fechada pelo backend (P22):** as conquistas são as seis com arte no jogo, o `id` é o identificador de arte e `visual` repete o `id`. A página 1 traz as seis, então o Perfil não precisa de navegação entre páginas.

#### GET /user/inventory

O que o aluno escolheu na customização. Recorte do exemplo; a lista completa tem os 18 encaixes do avatar:

```json
{
  "selected": [
    { "id": "perfil-menina", "name": "Menina",          "type": "perfil",    "slot": "perfil" },
    { "id": "pele-03",       "name": "Tom 3",           "type": "pele",      "slot": "pele" },
    { "id": "cabelo-02",     "name": "Cacheado",        "type": "cabelo",    "slot": "cabelo" },
    { "id": "cor-02",        "name": "Castanho-escuro", "type": "cor",       "slot": "cor-cabelo" },
    { "id": "roupa-01",      "name": "Explorador",      "type": "roupa",     "slot": "roupa" },
    { "id": "acess-02",      "name": "Boné",            "type": "acessorio", "slot": "cabeca" },
    { "id": "acess-03",      "name": "Óculos redondos", "type": "acessorio", "slot": "olhos" },
    { "id": "mao-00",        "name": "Nenhum",          "type": "acessorio", "slot": "mao" }
  ]
}
```

O **`slot`** é o encaixe do avatar onde a peça entra. Ele é novo e existe porque agora a criança combina acessórios: boné, óculos e cordão ao mesmo tempo. Vários itens podem vir com `type: "acessorio"`, e o que os separa é o `slot`. O mesmo vale para `type: "corpo"`, que aparece nos slots `corpo` (prótese de perna) e `braco` (prótese de braço).

Os 18 slots, com o `type` que cada um usa. O par `slot` e `type` é fixo: o jogo nunca manda outra combinação. O padrão é o item que o jogo usa quando o slot não vem (os `*-00` são "Nenhum").

| Slot | Type | O que guarda | Padrão |
| :---- | :---- | :---- | :---- |
| perfil | perfil | Menino ou menina | perfil-menino |
| pele | pele | Tom de pele (Tom 1 a Tom 5) | pele-03 |
| corpo | corpo | Prótese de perna | corpo-00 |
| braco | corpo | Prótese de braço | braco-00 |
| rosto | rosto | Expressão | rosto-01 |
| cor-olhos | cor-olhos | Cor dos olhos | cor-olhos-01 |
| traco | traco | Sardas, vitiligo, bochechas coradas, pinta, curativo | traco-00 |
| cabelo | cabelo | Cabelo | cabelo-01 |
| cor-cabelo | cor | Cor do cabelo | cor-02 |
| roupa | roupa | Roupa | roupa-01 |
| cabeca | acessorio | Boné, chapéu, hijab, laço e outros de cabeça | cabeca-00 |
| olhos | acessorio | Óculos, tampão ocular | olhos-00 |
| orelha | acessorio | Aparelho auditivo, implante coclear, abafador de ruído | orelha-00 |
| pescoco | acessorio | Cordões, colares, cachecol, gravatas | pescoco-00 |
| costas | acessorio | Mochilas, bolsa | costas-00 |
| pernas | acessorio | Órteses | pernas-00 |
| mao | acessorio | Bengala e objetos na mão | mao-00 |
| mobilidade | acessorio | Cadeira de rodas, andador, muletas | mobilidade-00 |

Os `type` possíveis são, portanto, `perfil`, `pele`, `corpo`, `rosto`, `cor-olhos`, `traco`, `cabelo`, `cor`, `roupa` e `acessorio`. A lista das peças de cada slot é o catálogo do jogo (lacuna 5.3), e não precisa ser replicada no backend.

Regras:

* **Cada slot aparece no máximo uma vez.**
* **O jogo sempre envia os 18 slots, inclusive os "Nenhum"** (ids terminados em `-00`). O POST substitui a lista inteira: guardem como veio, sem mesclar com a anterior. Tirar o boné chega como `cabeca-00`, e não como um item que sumiu.
* **Resposta sem slot continua valendo.** O inventário salvo no formato anterior abre igual, porque o jogo descobre o slot pelo id. Inventário sem perfil abre como `perfil-menino`.
* **`id` desconhecido é ignorado** e o slot volta ao padrão. Nada quebra.
* **Validação sugerida:** `selected` com até 20 itens, `id` e `slot` no formato `^[a-z0-9-]{1,40}$`, slot sem repetição. O que fugir disso volta 400.

O `type` continua necessário para saber em qual aba marcar a seleção. Ver a lacuna 5.8.

#### POST /user/inventory

Envia a seleção no mesmo formato do GET, sempre com os 18 slots. Resposta: P10 (200 com a seleção gravada, no formato do GET, com `slot`).

---

### 3.6. Curiosidades

Rota nova, de 27/10, do pedido da contratante: o Helinho passa a ter função própria, e tocar nele no mapa abre uma lista de curiosidades.

#### GET /curiosities

```json
{
  "curiosities": [
    { "id": "cur-amb-001", "quiz_type": "ambiental",    "text": "Uma árvore adulta solta, em um dia, oxigênio suficiente para duas pessoas respirarem." },
    { "id": "cur-con-001", "quiz_type": "conhecimento", "text": "A primeira pessoa a escrever um programa de computador foi Ada Lovelace." }
  ]
}
```

* **Cada visita deve trazer conteúdo diferente.** Foi o pedido: "toda vez que a criança clicar, vai aparecer uma curiosidade diferente". O jogo não guarda a resposta, chama a rota a cada entrada na tela, então a variação é do lado do backend.
* O **`quiz_type`** é o que amarra a curiosidade a um personagem: dele saem a cor do cartão e a figura. Vale a mesma lista dos cinco tipos do quiz. Curiosidade com tipo fora dessa lista é descartada pelo jogo, com aviso no log, porque sem personagem não há como pintar nem ilustrar o cartão.
* A **lista é de tamanho livre**, e aqui isso é de propósito, ao contrário das missões: a tela monta um cartão por item e rola. Quantas vêm é decisão do backend (P20).
* O **`id`** não é usado hoje. Ele está no contrato para o dia em que fizer sentido não repetir a mesma curiosidade para a mesma criança, se o backend quiser controlar isso.

Os textos que estão no jogo hoje são exemplos do desenvolvedor do jogo, para a tela existir antes do ambiente. Eles saem assim que houver o conteúdo de verdade.

---

## 4. Lacunas que bloqueiam a autenticação

Precisam ser fechadas antes de começar a integração de login. **Respondidas pelo backend em P2, P3 e P4.**

**4.1. Renovação de sessão.** Existe `POST /login`, mas não existe definição do que acontece quando o token vence. Decidir: quanto tempo o token vale, e se existe refresh token ou se o app refaz o login. Se existir refresh, falta a rota. → P2.

**4.2. `POST /logout` que invalide o token no servidor.** Não existe no contrato. Sem ela o logout é só local: o app esquece o token, mas ele continua válido até vencer. Em tablet compartilhado de escola isso significa que um token copiado dá acesso à conta do aluno anterior. → P3.

**4.3. Como a API sinaliza token vencido**, de forma distinguível de credencial errada e de falta de permissão. Se os três voltarem como 401 sem corpo, o app não sabe se renova sozinho ou se pede a senha de novo. Um código no corpo resolve. → P4.

---

## 5. Lacunas que não bloqueiam a autenticação

**5.1. Registro do token de push.** Sem rota que receba o token do aparelho, o backend não tem para onde direcionar a notificação. Push está no escopo. Modelo sugerido: `user_id`, `token`, `platform`, `registered_at`. → P9.

**5.2. Quem controla a sessão de 10 perguntas.** A tela mostra "3 de 10". Se cada chamada devolve pergunta solta, alguém precisa saber que é a terceira: ou o servidor mantém a sessão, ou o jogo conta e reabrir o app zera o progresso. **Preferência do jogo: servidor.** → P8.

**5.3. Catálogo de customização.** *Decidido: fica fixo no jogo.* O `/user/inventory` cobre o que o aluno escolheu, não de onde saem as opções: **169 peças em 18 slots**, entre perfil, tons de pele, expressões, cores de olhos e de cabelo, 36 cabelos, 31 roupas e acessórios, incluindo próteses, órteses e cadeira de rodas. Como não há economia nem item bloqueado, o catálogo é conteúdo do app, como os cinco personagens, e nenhuma rota nova é necessária. → P12.

O catálogo mora no projeto do jogo, em `Assets/UniversoDoHelinho/Avatar/Dados/catalogo-avatar.json`.

Duas consequências que precisam ficar registradas:

* **O id é o contrato.** É ele que vai no POST e que o backend guarda. Os nomes podem ser rebatizados pela direção de arte sem invalidar nada já salvo; mudar um id, não.
* **Os id da versão anterior continuam valendo.** `cabelo-*`, `pele-*`, `roupa-*`, `rosto-*` e `acess-*` são os mesmos, então inventário salvo antes abre igual.

**5.4. Vocabulário do campo `state`.** No mockup existem "Comece agora" e "Novo hoje", e os dois são `current: 0`, então o número sozinho não distingue. Precisa da lista fechada. Sugestão: `locked`, `new`, `not_started`, `in_progress`, `completed`.

**5.5. O que é o campo `avatar`.** Identificador que o jogo resolve para uma imagem local, ou URL. Como a customização é escolhida dentro do app, identificador é o palpite, mas precisa confirmar antes de escrever a classe.

**5.6. O que é o campo `visual` da conquista.** *Virou bloqueio concreto, não mais dúvida de desenho.* → P22.

A arte de cada selo no jogo é escolhida por um identificador, e os que existem hoje são `amigo-da-natureza`, `cem-perguntas`, `curioso-do-mes`, `leitor-da-lia`, `nivel-10` e `visitou-o-atelie`. Os `id` que o `/user/badges` devolve são outros: `primeiro-passo`, `semente`, `pequeno-cientista`, `visitou-o-atelie`, `primeira-quadra`, `guardiao-da-vila`. **Só um dos seis coincide.** E o `visual` devolve nome de tipo de quiz, `ambiental`, `conhecimento`, `arco-iris`, para os quais não existe arte.

Ligar a tela hoje apagaria o desenho de cinco dos seis selos, então a seção de conquistas do Perfil ficou de fora. Para destravar, o jogo precisa de uma das duas:

1. o `id` de cada conquista passa a ser o identificador de arte, e a lista fechada de identificadores é acordada entre jogo e backend; ou
2. o `visual` vira essa lista fechada, e o Julio produz a arte de cada um.

Junto vai uma segunda pergunta: o payload traz `page` e `total_pages: 8`, e **não existe paginação desenhada em tela nenhuma**. Ou o Perfil mostra um recorte fixo, e aí é preciso dizer qual, ou a tela precisa de navegação entre páginas, que é trabalho a orçar.

**5.6b. Resposta do `POST /user/inventory`.** O contrato define o corpo que vai e não define o que volta. O jogo não lê o conteúdo da resposta hoje, mas ela precisa seguir a regra 1.9: 204 sem corpo, ou 200 com um objeto JSON. 200 com corpo vazio é lido como erro, e a criança veria "Não consegui salvar a sua personalização." mesmo com tudo salvo. Se o backend devolver o inventário salvo, ele vem no mesmo formato do GET, com `slot`, e o jogo passa a confiar nele. → P10.

**5.7. Resposta sem alternativa escolhida.** Decidido do lado do jogo, falta o aval do backend. → P18.

Quando o tempo da pergunta esgota, o jogo manda `POST /quiz/{question_id}/answer` com `option_id` vazio, e espera a resposta na mesma forma de sempre, com `is_correct: false` e com `correct_option_id`, `correct_answer_text` e `explanation` preenchidos. A criança precisa ver qual era a resposta certa, e só o backend sabe qual é.

A alternativa vazia foi escolhida em vez de uma rota separada para desistência porque é a mesma coisa do ponto de vista do aluno, ele não respondeu, e uma rota a mais seria um caminho a mais para manter. Se o backend preferir um campo explícito, por exemplo `timed_out: true` no corpo, dá no mesmo para o jogo; o que não dá é o backend tratar corpo vazio como erro de validação, porque aí o tempo esgotado não tem o que mostrar.

**5.8. `slot` e vários acessórios no `/user/inventory`.** Decidido do lado do jogo, falta o aval do backend. → P19.

O jogo passou a montar o avatar por slots, e a criança pode usar boné, óculos e cordão ao mesmo tempo. Por isso o inventário ganhou o campo `slot`, e mais de um item pode vir com o mesmo `type` (`acessorio`, e também `corpo`). As regras estão em 3.5.

O backend precisa:

1. gravar e devolver o `slot` de cada item;
2. aceitar mais de um item com o mesmo `type`, desde que em slot diferente;
3. tratar o POST como substituição da lista inteira.

Sem isso, se o backend guardar um item por `type`, a criança salva cordão e óculos e só um dos dois volta.

---

## 6. Pendências que não são técnicas

Dependem de resposta do cliente, não do backend nem do jogo.

* **As regras de autenticação.** Como a criança entra, se existe API de login da FUNDHAS, quem troca senha esquecida, se mantém logado no aparelho, como funciona aparelho compartilhado e o que a LGPD exige para dado de criança. O jogo já faz login de verdade pelo `POST /login` com usuário e senha, e já decidiu não manter a sessão no aparelho (ver 3.1). O que continua sem resposta é se usuário e senha são mesmo o jeito certo para esse público, e quem troca a senha esquecida: a tela de Esqueci a senha existe, mas ainda não dispara nada.

**Resposta do backend (ADR-0007 §3, 01/12/2026):** usuário (ou matrícula) e senha continuam sendo o caminho; não há login da FUNDHAS para integrar. Quem define e troca a senha é o responsável, pelo link no e-mail dele, pedido pelo jogo em `POST /forgot-password` (P23) ou enviado pela unidade no painel. A sessão não fica no aparelho. A política de senha passa a ser a da ASVS 5.0 (mínimo 8, sem regra de composição, sem senhas comuns). O consentimento do responsável é colhido pela FUNDHAS na matrícula e marcado no painel, com quem e quando.

É a única. O tipo de quiz da Lia e o nome do lugar dela, que estavam aqui, foram definidos em 23/10/2026: `diversidade` e "Vilarejo da Diversidade".
