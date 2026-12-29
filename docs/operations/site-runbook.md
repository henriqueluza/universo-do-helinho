# Runbook — site estático em `universodohelinho.com.br` (GitHub Pages)

**Para quem:** Henrique, na própria máquina. **Escrito em:** 29/12/2026 (Issue #531). **Decisão:** `docs/architecture/ADR-0012-site-estatico-github-pages.md`.
Convenções dos outros runbooks: **✔ Confira:** é o resultado esperado; **Se der errado:** é a saída mais provável; **Confira:** (sem o ✔) marca o que ninguém verificou.

> **Nada deste runbook foi executado.** Nenhum agente ligou o Pages, criou a branch `gh-pages`, verificou domínio ou criou registro DNS. Os endereços IP e os nomes dos registros vêm da documentação do GitHub lida em 29/12/2026 (fontes G1 a G5 do ADR-0012).

O site são os arquivos de `site/`. Ele vai ao ar quando você publica a pasta na branch `gh-pages` (Passo 3). Mesclar um PR na `main` **não** publica nada.

## Ordem

1. Confirmar com a FUNDHAS os dados das páginas.
2. Verificar o domínio na sua conta do GitHub.
3. Publicar a pasta `site/` na branch `gh-pages`.
4. Ligar o Pages no repositório.
5. Criar os registros DNS no Registro.br.
6. Informar o domínio ao Pages e ligar o HTTPS.
7. Conferir e registrar.

A verificação (Passo 2) vem **antes** do DNS de propósito: domínio apontado para o Pages e não verificado pode ser reivindicado por outra conta.

## Passo 1 — Confirmar os dados com a FUNDHAS

As páginas já trazem os dados da FUNDHAS e da Rock, e o aviso "Rascunho em revisão" saiu em 29/12/2026, por decisão do Henrique (#542). Antes de enviar o endereço às lojas, confirme com a FUNDHAS:

- o CNPJ, o endereço e o telefone, que vieram de fontes públicas e não foram conferidos na Receita Federal;
- a razão social "Fundação Hélio Augusto de Souza", o foro e a data de vigência no topo de cada página.

Correção de dado entra em um PR comum (`docs` ou `fix`), nunca direto na `gh-pages`.

Pendências que dependem da FUNDHAS:

- **revisão jurídica** do texto das duas páginas;
- **nome do encarregado** pelo tratamento de dados: a Política traz só o contato, e a LGPD (art. 41, §1º) pede a identidade e o contato publicados.

Conferência de que nenhum marcador voltou:

```sh
grep -rn "A PREENCHER" site/
```

**✔ Confira:** o `grep` não imprime nada.

## Passo 2 — Verificar o domínio na conta

1. No GitHub: foto do perfil → **Settings** → **Pages** (configuração da **conta**, não do repositório) → **Add a domain**.
2. Digite `universodohelinho.com.br`. A tela mostra um registro `TXT` com o nome `_github-pages-challenge-<sua conta>` e um valor.
3. No Registro.br, em **DNS** → **Editar zona**, crie esse `TXT` com o nome e o valor mostrados.
4. Aguarde e clique em **Verify**.

```sh
dig _github-pages-challenge-<sua conta>.universodohelinho.com.br +nostats +nocomments +nocmd TXT
```

**✔ Confira:** o `dig` devolve o valor da tela e o domínio aparece como **Verified**. A propagação pode levar até 24 horas. Não apague o `TXT` depois.

## Passo 3 — Publicar

A partir da `main` atualizada, na raiz do repositório:

```sh
git switch main
```

```sh
git pull --ff-only
```

```sh
python3 -m unittest scripts/tests/test_site.py
```

```sh
git subtree push --prefix site origin gh-pages
```

**✔ Confira:** o teste termina em `OK`; o último comando cria (na primeira vez) ou avança a branch `gh-pages`, que contém só o conteúdo de `site/`: `index.html`, `privacidade/`, `termos/`, `css/`, `fonts/`, `img/`, `CNAME` e `.nojekyll`.

**Se der errado:**

- `Updates were rejected` → alguém mexeu direto na `gh-pages`. Não force. Veja o que mudou com `git log origin/gh-pages` e traga a mudança para `site/` por PR.
- O hook local barra a linha → rode o comando sozinho, em uma linha, sem outro comando junto.

Toda mudança de texto repete só este passo.

## Passo 4 — Ligar o Pages

No repositório: **Settings** → **Pages** → **Build and deployment** → **Source: Deploy from a branch** → branch **`gh-pages`**, pasta **`/ (root)`** → **Save**.

**✔ Confira:** em um ou dois minutos a tela mostra "Your site is live at…". **Confira:** que a tela não pede plano pago (o repositório é público; ADR-0012 §6).

## Passo 5 — DNS no Registro.br

Em **DNS** → **Editar zona**, sem tocar nos registros `painel` e `_railway-verify.painel` da produção:

| Tipo | Nome | Valor |
|---|---|---|
| `A` | (raiz) | `185.199.108.153` |
| `A` | (raiz) | `185.199.109.153` |
| `A` | (raiz) | `185.199.110.153` |
| `A` | (raiz) | `185.199.111.153` |
| `AAAA` | (raiz) | `2606:50c0:8000::153` |
| `AAAA` | (raiz) | `2606:50c0:8001::153` |
| `AAAA` | (raiz) | `2606:50c0:8002::153` |
| `AAAA` | (raiz) | `2606:50c0:8003::153` |
| `CNAME` | `www` | `<sua conta>.github.io` |

Se já houver outro `A`, `AAAA` ou redirecionamento na raiz, remova: registro extra impede a emissão do certificado.

```sh
dig universodohelinho.com.br +noall +answer -t A
```

```sh
dig www.universodohelinho.com.br +noall +answer -t CNAME
```

**✔ Confira:** quatro endereços `185.199.10x.153` na raiz e o `CNAME` do `www` para `<sua conta>.github.io`.

## Passo 6 — Domínio e HTTPS no Pages

No repositório: **Settings** → **Pages** → **Custom domain** → `universodohelinho.com.br` → **Save**. Quando a conferência do DNS ficar verde, marque **Enforce HTTPS**.

**✔ Confira:** "DNS check successful" e a caixa **Enforce HTTPS** marcada. A caixa pode levar até 24 horas para ficar disponível.

**Se der errado:** certificado que não sai em alguns minutos → **Remove** no domínio e salve de novo (fonte G4 do ADR-0012). Se o **Save** criar um commit na `gh-pages` mexendo no arquivo `CNAME`, confira que o conteúdo é o mesmo de `site/CNAME`; se for diferente, corrija `site/CNAME` por PR.

## Passo 7 — Conferir e registrar

```sh
curl -sI https://universodohelinho.com.br/privacidade/ | head -n 1
```

```sh
curl -sI http://www.universodohelinho.com.br/ | grep -i -e "^HTTP" -e "^location"
```

**✔ Confira:** a primeira responde `200`; a segunda redireciona para `https://universodohelinho.com.br/`. Abra `/`, `/privacidade/` e `/termos/` no celular e no computador, nos temas claro e escuro do sistema.

Depois:

- anote a data em `docs/operations/ambientes.md` (produção, "O que está publicado");
- informe `https://universodohelinho.com.br/privacidade/` no cadastro das lojas e no contrato de tratamento com a FUNDHAS (#37);
- peça ao Luiz o link das duas páginas dentro do jogo.

## Se o repositório mudar

Tornar o repositório privado, migrar para o repositório oficial (#37) ou apagar a branch `gh-pages` tira o site do ar. Antes de qualquer um dos três, ligue o Pages no destino novo e só depois desligue o antigo. Desligou o Pages de vez? Apague os registros `A`, `AAAA` e o `CNAME` do `www` no mesmo dia.
