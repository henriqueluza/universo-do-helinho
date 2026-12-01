# ADR-0006 — Contrato da API do jogo, versão de 30/11/2026

**Data:** 01/12/2026 · **Status:** proposto (aguarda o Henrique) · **Decisor:** Henrique
**Base:** ADR-0001 (nível `clean`), `docs/context/rotas-api.md` (versão de 30/11/2026), `docs/context/propostas-contrato-api.md` (P1, P10, P17–P22)

**Nível de arquitetura:** `clean`. Este ADR não muda o nível.

---

## 1. Contexto

O desenvolvedor Unity entregou uma nova versão do contrato ("Rotas API - Helinho_301126"). Em relação à versão sobre a qual a API foi construída, ela:

1. renomeia o campo do corpo do `POST /login` para `username` (a API lê `login`; pela regra 1.3 do JsonUtility o nome tem de bater);
2. acrescenta a regra 1.9 (status e corpo andam juntos; 200 com corpo vazio é erro);
3. aceita `option_id` vazio no `POST /quiz/{question_id}/answer` como tempo esgotado (lacuna 5.7). A API responde 400 `invalid_option`, e a criança não veria a resposta certa;
4. troca o inventário de "um item por `type`, cinco tipos, até 5 itens" por 18 slots, com `slot` em cada item e vários itens do mesmo `type` (lacuna 5.8). A API recusa a seleção nova inteira com 400 `invalid_inventory`;
5. cria a rota `GET /curiosities` (seção 3.6), que não existe na API nem no banco;
6. deixa a tela de conquistas desligada até decidir identificador de arte e paginação (lacuna 5.6), e pergunta se as missões são sempre três.

O `CLAUDE.md` congela entidades, migração, DTOs e rotas da API nas Issues de abertura; mudar isso exige Issue própria com ADR. Este é o ADR.

## 2. Decisão

Adotar a versão de 30/11/2026 como contrato (`rotas-api.md`) e as respostas do backend em `propostas-contrato-api.md`. As mudanças de código, por rota:

| Item | Proposta | DTO / rota | Entidade / migração |
|---|---|---|---|
| Login | P1 | `LoginRequest.Login` → `Username` (JSON `username`) | — |
| Regra 1.9 | P17 | Nenhuma: as rotas atuais já respondem 200 com objeto ou 204. Fica um teste de contrato que cobre todas as rotas | — |
| Tempo esgotado | P18 | `AnswerRequest` igual; `option_id` vazio deixa de ser 400 | `QuizAnswer.OptionKey` passa a aceitar nulo (nulo = tempo esgotado) |
| Slots do avatar | P19, P10 | `InventoryItem` ganha `Slot`; validação nova em `UserInventory` | `InventoryItem.Slot` (texto, não nulo, padrão `""`), índice único `(StudentId, Slot)` filtrado em `Slot <> ''` |
| Curiosidades | P20 | Rota `GET /curiosities`, `CuriositiesResponse(IReadOnlyList<CuriosityItem>)` | Entidade `Curiosity` (código, `QuizType`, texto, ativa), tabela nova e seed fictício |
| Missões | P21 | Aguarda decisão | Aguarda decisão |
| Conquistas | P22 | Aguarda decisão | Possível troca de códigos no seed |

As mudanças de entidade desta revisão entram **numa única migração** (`ContratoV301126`), na #363; as fatias #364 e #365 reutilizam. Migrações de decisões posteriores seguem a ordem do ADR-0007 §8. Nenhum pacote novo.

### Fatias de implementação (uma Issue cada, nesta ordem)

1. **Login `username`** (P1, #362): renomear o campo e ajustar testes, seed de exemplo e documentação. `size:xs`.
2. **Migração + slots do inventário** (P19, P10, #363): migração única com as três mudanças de entidade; validação e leitura com `slot`. `size:m`.
3. **Tempo esgotado** (P18, #364): `AnswerQuiz` trata `option_id` vazio; missões ignoram a resposta sem alternativa. Depende da 2. `size:s`.
4. **`GET /curiosities`** (P20, #365): caso de uso, rota e seed fictício. Depende da 2. `size:s`.
5. **Teste de contrato da regra 1.9** (P17, #366): nenhuma rota responde 200 com corpo vazio. `size:xs`.
6. **Cadastro de curiosidades no painel** (#367): tela nova no tema Recreio. Depende da 4; segue o protocolo de design.

P21, P22 e P23 foram decididas no ADR-0007: Issues #368 (esqueci a senha), #370 (missões) e #371/#372 (conquistas).

## 3. Alternativas consideradas

| Alternativa | Por que não |
|---|---|
| Aceitar `login` e `username` no mesmo DTO | Dois nomes para o mesmo dado, sem cliente que mande `login`: o jogo é o único consumidor |
| Tempo esgotado com sentinela em `OptionKey` (ex.: `"-"`) para evitar migração | Valor mágico num campo de domínio; a migração já é necessária por `slot` e curiosidades |
| Rota própria para desistência ou campo `timed_out` | O jogo prefere a alternativa vazia (lacuna 5.7) e uma rota a mais é um caminho a mais para manter |
| Inventário com `slot` derivado do `id` no backend | O backend não tem o catálogo (P12) e não deve replicá-lo; o slot vem do jogo |
| Exigir os 18 slots no POST | Mais rígido que a validação sugerida pelo jogo e quebra inventário antigo; até 20 itens basta |
| Curiosidades fixas no código | O pedido é que o conteúdo varie e seja da contratante; precisa de cadastro |

## 4. Consequências

**Positivas**
- O jogo consegue logar, salvar o avatar com acessórios combinados e mostrar a resposta certa no tempo esgotado sem ajuste do lado dele.
- Uma migração só para a revisão inteira.

**Negativas e riscos**
- Até a fatia 1 entrar, o login do jogo na versão de 30/11/2026 falha com 401 (`username` não é lido).
- Até a fatia 2 entrar, todo `POST /user/inventory` do jogo novo volta 400.
- Inventários gravados antes voltam com `slot: ""`; o jogo cobre isso pelo `id` (rotas-api §3.5), mas um item `acessorio` antigo não diz em que slot estava.
- Tempo esgotado conta como erro nas estatísticas do painel e no `correct_average_questions`. Se a contratante quiser separar "não respondeu" de "errou", é outra mudança de read model.
- P18, P19 e P20 continuam PROPOSTA até o aceite da contratante; recusa exige ADR novo.
