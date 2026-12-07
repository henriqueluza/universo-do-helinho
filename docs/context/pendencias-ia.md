# Pendências de negócio — IA na geração de questões

Regras que o Perguntas e Respostas não decide e que o ADR-0004 (`docs/architecture/ADR-0004-ia-geracao-questoes.md`) precisou assumir. Cada item traz a versão mínima que a sprint implementa, marcada **PROPOSTA**, e a pergunta para o Henrique levar ao Marcos. Nenhuma delas bloqueia a sprint: o sistema roda com o gerador fake ou com a IA desligada. O Henrique aceitou o ADR-0004 em 22/11/2026 com estas propostas e, em 01/12/2026, as fechou como decisão (ADR-0007 §5); ver a seção Respostas no fim.

Os identificadores `IA-n` são próprios deste arquivo; não se confundem com as propostas P1–P16 do contrato da API (`propostas-contrato-api.md`).

| # | Tema | PROPOSTA (o que a sprint implementa) | Pergunta para a contratante | Onde no ADR |
|---|---|---|---|---|
| IA-1 | Cotas e prazo | 60 sugestões por pessoa e 300 no total, em janela de 24 horas; até 20 por pedido; prazo de 90 s por geração. Todo pedido conta, inclusive o que falhou. | Esses limites servem para a rotina da equipe pedagógica? Quantas pessoas vão gerar questões e com que frequência? | seção 13, D6 |
| IA-2 | Retenção das sugestões descartadas | O texto da sugestão descartada fica guardado por 30 dias (serve para não gerar a mesma de novo) e depois é apagado; permanece o registro de quem descartou e quando. | Por quanto tempo o texto descartado pode ficar guardado? Precisa ficar algum registro? E o "assunto" digitado em cada pedido, que hoje fica no registro do pedido sem prazo: por quanto tempo pode ficar? | seções 9 e 11, D7 |
| IA-3 | Selo "Editada a partir da IA" | Questão de origem IA mostra o selo "IA" para sempre. Se alguém da equipe alterou o texto, o selo passa a dizer "Editada a partir da IA". O selo aparece só no painel. | A equipe quer distinguir "sugerida" de "editada"? A origem IA deve aparecer para mais alguém (responsáveis, relatórios)? | seção 9.4, D5 |
| IA-4 | Provedor, conta e teto de gasto | Nenhum provedor é ligado. O adaptador do Claude Haiku é implementado nesta sprint (decisão do Henrique em 22/11/2026) e testado com cliente falso; nenhuma chamada real acontece sem a chave. A recomendação técnica é Claude Haiku (Anthropic), em conta da contratante, com limite de gasto mensal no painel do provedor (sugestão: US$ 10). | Qual provedor a contratante aprova? De quem é a conta e quem paga? Qual o teto mensal? Há restrição a fornecedor estrangeiro (C14, C20)? | seção 6.5, D1, D8 |
| IA-5 | Regras de conteúdo do prompt | As regras da seção 7 do ADR (linguagem por faixa, sem violência, sem tema sensível, sem marcas, sem pessoas reais vivas, sem pegadinha, uma correta, explicação curta). | Quem, na equipe pedagógica, valida essas regras e uma amostra de 100 questões antes de ligar o provedor? | seção 7, D8 |
| IA-6 | Enunciados existentes enviados ao provedor | Até 80 enunciados do mesmo tipo e faixa vão no pedido, como lista do que não repetir. Nenhum dado de aluno, administrador ou unidade é enviado. | O banco de questões é material reservado? Os enunciados podem sair do sistema para esse fim? | seção 11, D8 |
| IA-7 | Uso de IA como funcionalidade do produto | A funcionalidade fica construída e desligada em produção até resposta. | O contrato cobre IA no produto (a cláusula atual trata do uso de IA no desenvolvimento)? Precisa de aditivo ou registro formal? | seção 16, D8 |

**Observação para a contratante sobre o campo "Assunto".** É texto livre digitado por quem pede as sugestões e é enviado ao provedor. A tela orienta a não escrever nomes de pessoas, e o sistema recusa e-mail e números longos, mas não tem como reconhecer um nome próprio.

## Respostas (01/12/2026, ADR-0007)

| # | Decisão |
|---|---|
| IA-1 | Como na proposta: 60 por pessoa e 300 no total em 24 h, até 20 por pedido, 90 s |
| IA-2 | 30 dias para o texto descartado e, na mesma purga, para o assunto do pedido (#337) |
| IA-3 | "Editada a partir da IA" também para sugestão editada na revisão (#342); o selo aparece só no painel |
| IA-4 | Claude Haiku, conta da contratante, limite de US$ 10 por mês. Chave criada pelo Henrique |
| IA-5 | Regras da seção 7 do ADR-0004. Antes de ligar em produção, a equipe pedagógica revisa uma amostra no próprio fluxo de revisão do painel. **Atualizada em 07/12/2026 (ADR-0009 §2):** além da aprovação individual, haverá "Aprovar todas" por pedido, gesto de uma pessoa autenticada, com confirmação que diz quantas questões serão aprovadas e as mesmas validações da individual. Risco aceito pelo Henrique: questão aprovada sem leitura individual |
| IA-6 | Pode: até 80 enunciados do mesmo tipo e faixa, sem nenhum dado de pessoa |
| IA-7 | Funcionalidade pronta; `Off` em produção até a chave existir, e ligar é só configuração |
