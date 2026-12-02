# ADR-0008 — Painel sem `style=` (preparo para CSP sem `unsafe-inline`)

Status: aceita (decidida no ADR-0007, linha 51; este ADR detalha a implementação; reversível). Data: 01/12/2026.

## Contexto
O painel ainda emitia `style=` para variáveis CSS (`--v`, `--t`, `--x`, `--d`, `--k`, `--w`, `--y`, `--s`) e `width: N%` das barras. Uma CSP com `style-src` sem `'unsafe-inline'` quebraria esses usos. Ligar a CSP fica fora desta Issue.

## Decisão
Combinação de (a) e (b) da Issue:
- **Valor fixo (sem dado):** vira regra no `theme.css`. Cena do Entrar com `:nth-of-type`/`:nth-child`; ícones do menu com a classe `tile-N`; atraso da semana (`--d`) e do ranking (`--k`) com `:nth-child` (7 dias e `Limit = 5`).
- **Valor de dado:** o servidor emite `data-v` (0 a 1, vira `--v`) e `data-w` (0 a 100, vira `width: N%`); o `painel.js` escreve pelo CSSOM, que a CSP permite. O script limita e valida os números.

Descartadas: (c) `attr(... type(<number>))`, sem Safari; (d) `<progress>`/`<meter>`, mudaria o visual e a semântica das barras decorativas (`aria-hidden`).

## Consequências
- Sem JS, barras, mapa de calor e ranking aparecem sem preenchimento; o número continua no texto (as barras são decorativas). O painel já exigia JS para tema e contagem.
- Aumentar a semana ou o `Limit` do ranking exige novas linhas `nth-child` no CSS.
- O teste `PainelSemStyleInlineTests` barra qualquer `style=` nas páginas.
