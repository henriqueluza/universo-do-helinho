# Teste de carga antes da produção

**Executado em:** 11/12/2026 · **Issue:** #473 · **Base:** ADR-0001 §2 ("será verificado por teste de carga antes de publicar"), [ADR-0011](../architecture/ADR-0011-producao.md) §7 e §12 item 3
**Roteiro:** `tests/load/` (k6 2.4.0 por imagem Docker fixada por digest; nenhum pacote novo no .NET)
**Onde rodou:** só no Mac local, numa pilha descartável. Nada foi enviado à homologação nem à produção.

## Resumo

| Cenário (500 alunos = "algumas centenas", ADR-0001 §2) | Limite por serviço | Erros | p95 | p99 | Conclusão |
|---|---|---|---|---|---|
| Pico: todos entram no primeiro minuto e jogam 5 min | 1 vCPU / 1 GB (§7 de hoje) | 0 | 3,2 s | 8,8 s | web e banco no teto de CPU; login p95 9 s; resposta do quiz p99 17,6 s |
| Pico, metade dos alunos (250) | 1 vCPU / 1 GB | 0 | 0,8 s | 2,5 s | sem erro, mas fora das metas (p95 500 ms; login p95 2,4 s contra 1,5 s) |
| Pico com 500 | **2 vCPU / 1 GB** | 0 | **49 ms** | 185 ms | folga: web 0,7 vCPU e banco 0,45 vCPU em regime |
| Rajada: os 500 tocam "Entrar" no mesmo segundo | 1 vCPU / 1 GB | **75% dos logins** | 18,7 s | 18,8 s | HTTP 500: pool de conexões esgotado |
| Rajada com 500 | 2 vCPU / 1 GB | **53% dos logins** | 10,7 s | 10,7 s | mesma falha; CPU não resolve sozinha |

**Conclusão para o ADR-0011 §7:** 1 vCPU não segura o pico de 500 alunos; 2 vCPU no web e no banco seguram com folga. Memória sobra: pico de 213 MiB no web e 381 MiB no banco (somando as rodadas), contra 1 GB. A recomendação de H5 passa a ser **web 2 vCPU / 1 GB e `Postgres` 2 vCPU / 1 GB** (detalhe e custo em [Conclusão](#conclusão-para-os-limites-da-seção-7)). A rajada de login no mesmo segundo falha com qualquer um dos dois limites e pede correção de código ([Achados](#achados)).

## Como foi medido

### Ambiente

| Item | Valor |
|---|---|
| Máquina | Mac com Apple M4, Docker Desktop (VM Linux arm64, 10 CPUs, 7,7 GB) |
| Web | imagem do `Dockerfile` da `main` (84f35f5), `ASPNETCORE_ENVIRONMENT=Production`, `Proxy__TrustForwardedHeaders=true`, mesma connection string da produção (`Timeout=5;Command Timeout=30`, `infra/railway/modules/ambiente/main.tf`) |
| Banco | `postgres:17` (17.12) por digest, configuração padrão (`max_connections` 100), dados em tmpfs, `pg_stat_statements` ligado. A produção usa a `postgres-ssl:17` da Railway (#475), derivada da imagem oficial com o certificado TLS acrescentado; não foi medida aqui |
| Limites | `cpus` e `mem_limit` do Docker (cgroup), os mesmos valores da §7: 1 vCPU / 1 GB por serviço; a segunda rodada usa 2 vCPU. O .NET enxerga o limite do contêiner (`ProcessorCount` e heap do GC) |
| Gerador | k6 2.4.0 em contêiner próprio, sem limite, na mesma rede Docker; não disputa o CPU limitado do web nem do banco |
| Provedores | IA desligada, e-mail fake, push fake: nenhuma chamada externa |
| Dados | seed sintético (`Seed__Enabled=true`) + 500 alunos de carga (`carga0001`…`carga0500`, `tests/load/alunos-sinteticos.sql`), clonados dos alunos aprovados do seed: mesmas unidades, faixas etárias e hash de senha. Banco do seed: 60 questões aprovadas, 3 por tipo e faixa |
| Aquecimento | 10 logins e a Home antes de cada medição (JIT e pool), fora dos números |
| CPU e memória | `docker stats` a cada ~2 s (`recursos.csv`); 100% = 1 vCPU |

### Perfil do aluno (`tests/load/roteiro.js`)

Cada usuário virtual é um aluno com IP próprio em `X-Real-IP` (como a borda da Railway entrega) e `X-Forwarded-Proto: https`.

1. **Login** (`POST /api/login`) e **Home**: `GET /profile`, `/live-event`, `/quizzes/progress`, `/quests/daily`.
2. **Registro do token de push** (`POST /devices/push-token`, P24: depois de todo login), token sintético de 160 caracteres.
3. Em laço: **quiz** de um tipo sorteado, até 3 perguntas (`GET /quiz/random`, 3 a 10 s lendo, `POST /quiz/{id}/answer` com alternativa sorteada, 2 a 4 s no feedback); em 30% das voltas, **Perfil** (`/profile`, `/user/stats`, `/user/badges`, `/user/inventory`); volta ao mapa (`/quizzes/progress`). Pausas de 1 a 3 s entre telas.

Ritmo resultante: cerca de 0,23 requisição por segundo por aluno, 113 por segundo com 500 alunos. Ficaram de fora `POST /user/inventory`, `/curiosities`, `/quests/daily-bonus`, `/logout` e o painel (fora do fluxo pedido na Issue).

**Cenários.** `pico`: 0 a 500 alunos em 1 minuto, 5 minutos com todos jogando, 30 s de saída. `login`: os 500 fazem login no mesmo instante, uma vez cada, e abrem a Home.

**Metas propostas** (não havia meta escrita; são as do roteiro): erros abaixo de 1%, p95 abaixo de 500 ms nas rotas do jogo e de 1,5 s no login.

## Resultados

### Pico, 500 alunos, 1 vCPU / 1 GB (limites da §7 de hoje)

40.170 requisições, 96 por segundo, **0 erros**. Metas de latência: todas as rotas estouram a meta de p95.

| Rota | p50 | p95 | p99 | máx. |
|---|---|---|---|---|
| todas | 75 ms | 3,2 s | 8,8 s | 22,4 s |
| `POST /login` | 40 ms | 9,0 s | 9,7 s | 10,1 s |
| `GET /quiz/random` | 62 ms | 2,2 s | 4,4 s | 12,4 s |
| `POST /quiz/{id}/answer` | 217 ms | 5,0 s | 17,6 s | 22,4 s |
| `GET /profile` | 22 ms | 2,5 s | 5,2 s | 6,5 s |
| `GET /quests/daily` | 2 ms | 3,3 s | 4,0 s | 6,8 s |
| `POST /devices/push-token` | 3 ms | 3,3 s | 4,3 s | 7,8 s |
| `GET /user/stats` | 35 ms | 1,1 s | 2,6 s | 8,1 s |

| Serviço | CPU média | CPU por minuto (regime) | Memória média | Memória pico |
|---|---|---|---|---|
| web | 89% | 92 a 99% | 159 MiB | 184 MiB |
| banco | 67% | 81 a 89% | 334 MiB | 380 MiB |

Os dois serviços ficam no teto de CPU do minuto 1 ao 5. Nada falha, mas a fila de CPU leva a resposta do quiz a até 22 s, perto do `time_limit` de 30 s da pergunta.

### Pico, 250 alunos, 1 vCPU / 1 GB

22.916 requisições, 55 por segundo, 0 erros, mas **fora das metas**: p50 16 ms, p95 819 ms, p99 2,5 s. Login p95 2,4 s; resposta do quiz p95 1,4 s. Web: 89% de CPU no minuto da entrada, 44 a 72% depois; banco 38 a 62%. Memória: web 158 MiB, banco 381 MiB no pico.

### Pico, 500 alunos, 2 vCPU / 1 GB

47.484 requisições, 113 por segundo, **0 erros**. Todas as metas de latência atendidas.

| Rota | p50 | p95 | p99 | máx. |
|---|---|---|---|---|
| todas | 7 ms | 49 ms | 185 ms | 2,0 s |
| `POST /login` | 95 ms | 491 ms | 953 ms | 1,4 s |
| `GET /quiz/random` | 6 ms | 25 ms | 105 ms | 1,6 s |
| `POST /quiz/{id}/answer` | 14 ms | 61 ms | 208 ms | 2,0 s |
| `GET /profile` | 3 ms | 23 ms | 166 ms | 918 ms |
| `GET /quests/daily` | 9 ms | 108 ms | 335 ms | 409 ms |
| `GET /live-event` | 8 ms | 144 ms | 384 ms | 804 ms |
| `POST /devices/push-token` | 16 ms | 124 ms | 230 ms | 1,4 s |
| `GET /user/stats` | 3 ms | 12 ms | 38 ms | 249 ms |

| Serviço | CPU no minuto da entrada | CPU em regime (minutos 2 a 5) | Memória média | Memória pico |
|---|---|---|---|---|
| web | 1,6 vCPU | 0,7 a 0,8 vCPU | 157 MiB | 213 MiB |
| banco | 0,5 vCPU | 0,4 a 0,5 vCPU | 219 MiB | 303 MiB |

O login é o passo mais caro: a entrada de 500 alunos em um minuto consome 1,6 vCPU do web (o hash PBKDF2 do Identity é feito de propósito para custar CPU). Depois da entrada, jogar custa menos da metade disso.

### Rajada de login: 500 no mesmo segundo

| Limite | Logins com sucesso | Login p50 / p95 | Erro | CPU do web |
|---|---|---|---|---|
| 1 vCPU / 1 GB | 126 de 500 (25%) | 9,8 s / 18,7 s | 374 × HTTP 500 | 97% |
| 2 vCPU / 1 GB | 236 de 500 (47%) | 6,8 s / 10,7 s | 264 × HTTP 500 | 190% |

Todos os erros são o mesmo (`web.log`): `The connection pool has been exhausted, either raise 'Max Pool Size' (currently 100) or 'Timeout' (currently 5 seconds)`. Com 500 logins disputando o CPU, cada pedido segura uma conexão do pool enquanto espera a vez; o 101º espera mais de 5 s e cai em 500, que o jogo mostra como falha de conexão. Durante a rajada de 1 vCPU, nem o `psql` de administração conseguiu entrar no banco (`too many clients already`): o pool do web (100) ocupa o `max_connections` inteiro do PostgreSQL (100).

### Consultas do banco (500 alunos, 2 vCPU, `pg_stat_statements`)

O tempo de execução somado das consultas é pequeno (cerca de 25 s em 7 minutos, menos de 0,1 vCPU); o banco gasta o resto do CPU em protocolo e conexões. A instrução mais chamada é `DISCARD ALL`: 421.674 vezes, cerca de 9 por requisição, que o Npgsql envia a cada devolução de conexão ao pool. Depois dela, as mais caras são a gravação da resposta (`INSERT INTO "QuizAnswers"`, 0,27 ms em média) e a busca da próxima pergunta (0,10 ms). Nenhuma consulta lenta.

## Achados

1. **Rajada de login derruba metade dos alunos com HTTP 500** (acima). Com o pico espalhado em um minuto não houve erro; com todos no mesmo segundo, 53% a 75% dos logins falham, com 1 ou 2 vCPU. Correção de código na #482: limitar a concorrência de `POST /api/login` (fila em memória antes de tocar no banco) e responder 503 ou 429 em vez de 500 quando a fila enche.
2. **Limite de login por IP e escola atrás de NAT.** O limite de `POST /api/login` é de 10 por minuto por IP (`Api__Auth__LoginRateLimit`). Na Railway o IP é o do cliente (`X-Real-IP`); numa unidade em que todos os tablets saem pelo mesmo IP, só 10 alunos entram por minuto e os outros recebem 429 (falha genérica no jogo). O teste usou um IP por aluno e não mediu isso; é aritmética do limite. Mudar o limite é decisão de segurança do Henrique (T3).
3. **Pool de conexões do tamanho do banco.** `Max Pool Size` padrão do Npgsql (100) igual ao `max_connections` padrão do PostgreSQL (100): com 2 réplicas do web (ADR-0011 §6) o total passa do banco, e no pico não sobra conexão para o `psql` do runbook. Corrigido na #483: `Maximum Pool Size=40` por réplica, padrão da aplicação (`DomainPersistenceExtensions.WithPoolDefaults`), com a conta no ADR-0011 §6 (2 réplicas × 40 = 80, 20 de reserva para administração).
4. **`DISCARD ALL` a cada devolução de conexão.** Corrigido na #483: `No Reset On Close=true` ligado como padrão da aplicação, depois de conferir que nenhum código deixa estado de sessão na conexão (`PoolDefaultsTests`). O efeito sobre o `DISCARD ALL` (cerca de 9 por requisição) continua não medido; uma nova rodada deste teste mostra.

## Conclusão para os limites da seção 7

| Serviço | §7 antes | Medido no pico de 500 (2 vCPU) | Recomendação (H5) |
|---|---|---|---|
| `helinho-web` | 1 vCPU / 1 GB | 1,6 vCPU na entrada, 0,7 a 0,8 em regime; 213 MiB | **2 vCPU / 1 GB** |
| `Postgres` | 1 vCPU / 1 GB | 0,5 vCPU; 303 MiB (381 MiB na rodada de 1 vCPU) | **2 vCPU / 1 GB** |

- **CPU.** Com 1 vCPU, nem 250 alunos cumprem as metas (p95 0,8 s; login 2,4 s), e 500 saturam os dois serviços; com 2 vCPU, o pico de 500 fica dentro das metas com folga.
- **Memória.** 1 GB fica: o pico medido é um quinto (web) e dois quintos (banco) disso. Baixar não economiza, porque a Railway cobra o uso e não o limite.
- **Custo.** O limite é teto, não reserva. Fora do pico o uso é o mesmo da estimativa do ADR-0011 §8.1; um evento de uma hora com os 500 alunos custa centavos a mais (1 vCPU-hora é cerca de US$ 0,03). O que muda é o teto físico da fatura: 2 serviços × (2 vCPU × US$ 20 + 1 GB × US$ 10) = US$ 100 de computação por mês, contra US$ 60, e só se os dois ficassem no teto o mês inteiro.
- **Cuidado com a medida.** O núcleo do M4 é mais rápido que o vCPU compartilhado da Railway; lá a folga de 2 vCPU será menor que aqui. O passo 15 do ADR-0011 §10 (medir a primeira semana) continua valendo, e o painel da Railway mostra a CPU de cada serviço durante o primeiro evento.

## Repetir localmente

Pré-requisitos: Docker, `curl` e a porta 18080 livre em `127.0.0.1`. Nenhum segredo: as senhas são geradas a cada execução e descartadas.

```sh
tests/load/rodar.sh pico 500                               # limites da §7 (1 vCPU / 1 GB)
CARGA_WEB_CPUS=2 CARGA_DB_CPUS=2 tests/load/rodar.sh pico 500
tests/load/rodar.sh login 500                              # rajada de login
```

A saída fica em `tests/load/resultados/<data>-<cenário>-<alunos>/` (fora do git): `k6.log` (resumo com p50/p95/p99 por rota), `resumo-k6.json`, `recursos.csv` e `recursos-resumo.txt` (CPU e memória), `consultas.txt` (15 consultas mais caras) e `web.log`. O cenário `pico` leva cerca de 8 minutos. O código de saída 99 do k6 indica meta de latência ou erro estourada, não falha do script.

## Repetir na homologação (só o Henrique)

**Nunca contra a produção.** O roteiro recusa endereço que não seja local, a menos que `ALVO_REMOTO` repita o próprio host e ele não contenha `producao`; fora da pilha local o roteiro não envia `X-Real-IP`.

Da sua máquina, o pico completo não é reproduzível: a borda da Railway grava o seu IP em `X-Real-IP`, então todos os usuários virtuais dividem o limite de 10 logins por minuto (achado 2), e a homologação só tem os 8 alunos aprovados do seed. O que dá para medir é a latência real pela borda (Brasil até `us-east4`) e a CPU da homologação no painel, com um aluno por conta:

```sh
# Senha dos alunos do seed da homologação (HELINHO_SEED_STUDENT_PASSWORD), digitada sem ir ao histórico:
read -rs SENHA_ALUNO && export SENHA_ALUNO
docker run --rm -e SENHA_ALUNO \
  -e BASE_URL=https://<domínio-da-homologação>/api -e ALVO_REMOTO=<domínio-da-homologação> \
  -e CENARIO=pico -e ALUNOS=8 -e USUARIOS=aluno01,aluno02,aluno04,aluno05,aluno06,aluno07,aluno09,aluno10 \
  -v "$PWD/tests/load/roteiro.js:/carga/roteiro.js:ro" \
  grafana/k6:2.4.0@sha256:d41bb79cd8de5a7ad619b53570e3712633e8bff0937010a5c6c57a4747e7a276 run /carga/roteiro.js
```

Leva cerca de 7 minutos; acompanhe em paralelo a aba **Metrics** dos serviços `helinho-web` e `Postgres` no projeto `helinho-homologacao`. As respostas de quiz somam XP e missões nos alunos do seed da homologação; não há dado real envolvido.

Repetir o pico de 500 na homologação exigiria subir temporariamente `Api__Auth__LoginRateLimit` e criar 500 alunos sintéticos no banco dela, que só existe na rede privada. As duas coisas são decisão sua e ficam fora desta Issue.

## Limitações

- Volume de alunos e perfil de uso são premissas: a contratante não informou o volume (C13, #38). 500 é o teto de "algumas centenas" (ADR-0001 §2).
- Hardware local (arm64, núcleo do M4) em vez do vCPU compartilhado da Railway (amd64); rede local, sem a latência da borda.
- Banco com o conteúdo do seed (60 questões, tabelas pequenas). Com meses de respostas gravadas, as consultas de estatística crescem (ADR-0005).
- Uma execução por configuração; os números variam de uma rodada para outra.
