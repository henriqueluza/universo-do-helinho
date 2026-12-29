# ADR-0012 — Site estático no domínio raiz, publicado pelo GitHub Pages

**Data:** 29/12/2026 · **Status:** aceito (Henrique, 29/12/2026, na sessão que abriu a Issue #531) · **Autor:** agente de implementação, Issue #531 · **Decisor:** Henrique
**Base:** ADR-0002 (hospedagem do painel na Railway), ADR-0011 (produção), `docs/operations/ambientes.md` ("o domínio raiz fica livre para o site e a política de privacidade das lojas"), `docs/operations/railway-dominio.md`.

**Nível de arquitetura:** `clean`. Este ADR não muda o nível e não toca o painel nem a API.

Publicar o site, ligar o GitHub Pages, verificar o domínio e criar registros DNS são **só do Henrique** (`docs/operations/site-runbook.md`). Agentes escrevem os arquivos de `site/` e rodam o teste.

---

## 1. Contexto

As lojas de aplicativos pedem um endereço público e estável para a Política de Privacidade do jogo, e o painel precisa de Termos de Uso e de Política de Privacidade que qualquer pessoa leia sem entrar no sistema. O domínio `universodohelinho.com.br` já foi comprado; hoje só `painel.universodohelinho.com.br` responde (Railway). O DNS fica no Registro.br.

O Henrique decidiu em 29/12/2026:

1. as páginas ficam num **site estático separado do painel, no domínio raiz**;
2. a **FUNDHAS é a controladora** dos dados e a **Rock é a operadora**; CNPJ, endereço e canal do encarregado não são inventados por agente;
3. o texto nasce como **rascunho**, escrito a partir do que o código faz, para revisão jurídica da FUNDHAS.

## 2. Fontes (consultadas em 29/12/2026)

| # | Assunto | Endereço |
|---|---|---|
| G1 | Domínio próprio no Pages: registros `A` e `AAAA` da raiz, `CNAME` do `www`, redirecionamento entre os dois, arquivo `CNAME` | https://docs.github.com/en/pages/configuring-a-custom-domain-for-your-github-pages-site/managing-a-custom-domain-for-your-github-pages-site |
| G2 | Fonte de publicação: branch (pasta `/` ou `/docs`) ou GitHub Actions | https://docs.github.com/en/pages/getting-started-with-github-pages/configuring-a-publishing-source-for-your-github-pages-site |
| G3 | Verificação do domínio (`TXT _github-pages-challenge-<conta>`) contra tomada do domínio | https://docs.github.com/en/pages/configuring-a-custom-domain-for-your-github-pages-site/verifying-your-custom-domain-for-github-pages |
| G4 | HTTPS e "Enforce HTTPS" (certificado da Let's Encrypt) | https://docs.github.com/en/pages/getting-started-with-github-pages/securing-your-github-pages-site-with-https |
| G5 | Limites: site de até 1 GB, 100 GB de banda por mês e 10 builds por hora (flexíveis); usos não permitidos | https://docs.github.com/en/pages/getting-started-with-github-pages/github-pages-limits |
| D1 | Railway: domínio raiz só com `CNAME flattening` ou `ALIAS` | `docs/operations/railway-dominio.md`, "Antes de começar" |

## 3. Decisão

1. **Onde o site mora:** pasta `site/` deste repositório. HTML e CSS escritos à mão, **sem etapa de build**, sem JavaScript, sem cookie e sem nada carregado de outro domínio (fontes e imagens são cópias das do painel).
2. **Quem serve:** GitHub Pages, com a fonte "Deploy from a branch", branch **`gh-pages`**, pasta `/` (G2). A pasta `/docs` da `main` já é a documentação do projeto e não pode ser a fonte.
3. **Como publica:** o Henrique roda `git subtree push --prefix site origin gh-pages` a partir da `main` atualizada. A branch `gh-pages` contém só o conteúdo de `site/`. **Nenhum workflow novo**: editar `.github/workflows` continua proibido sem autorização, e deploy continua manual e do Henrique.
4. **Domínio:** `universodohelinho.com.br` (raiz) com quatro registros `A` e quatro `AAAA` para os endereços do Pages; `www` com `CNAME` para `<conta>.github.io`, que o Pages redireciona para a raiz (G1). O arquivo `site/CNAME` guarda o domínio, para que a publicação por branch não o perca.
5. **Endereços estáveis:** `/privacidade/` e `/termos/`, cada um como `index.html` na própria pasta. Esses dois endereços vão para as lojas e para o contrato; não mudam.
6. **Tema:** os tokens do Recreio são copiados para `site/css/site.css`. O tema escuro segue `prefers-color-scheme`, porque o site não tem JavaScript para guardar preferência.
7. **Teste:** `scripts/tests/test_site.py`, que o workflow `pr-size` já roda em todo PR (`python3 -m unittest discover -s scripts/tests`), confere links internos, ausência de recurso externo e de script, e o cabeçalho de cada página.

## 4. Alternativas descartadas

| Alternativa | Por que não |
|---|---|
| Páginas públicas dentro do painel (`painel.…/privacidade`) | Recomendação do agente, por não criar infra. O Henrique preferiu o domínio raiz: endereço mais limpo para as lojas e documento no ar mesmo com o painel fora |
| Domínio raiz apontado para a Railway | O Registro.br não oferece `ALIAS` nem `CNAME flattening` na raiz (D1); exigiria mover os nameservers para outro provedor |
| Segundo serviço na Railway só para o site | Custo mensal e Terraform novos para dois arquivos estáticos |
| Pages publicado por GitHub Actions | Exige workflow novo. Fica como evolução, se o Henrique autorizar: o `CNAME` deixa de ser lido do arquivo (G1) e o limite de builds deixa de valer (G5) |
| Repositório separado só para o site | Dois lugares para revisar o mesmo texto; o tema e as imagens se afastariam do painel |

## 5. Consequências

- **Custo:** zero. O repositório é público; o Pages serve sem plano pago. Se o repositório ficar privado ou migrar para o repositório oficial da contratante (#37), o Pages precisa ser religado lá, e em repositório privado depende do plano da conta. **Antes de migrar ou fechar o repositório, mova o site**, senão a política some das lojas.
- **Fornecedor novo, sem dado pessoal do sistema:** o GitHub recebe o endereço IP de quem abre o site, como todo servidor web. O site não tem formulário, cookie nem medição de audiência. A Política de Privacidade diz isso.
- **Tomada de domínio:** domínio apontado para o Pages sem verificação pode ser reivindicado por outra conta se o Pages for desligado (G3). O runbook verifica o domínio na conta **antes** de criar os registros `A`.
- **Publicação manual:** mudança de texto mesclada na `main` só vai ao ar quando o Henrique publicar. O runbook tem a conferência da versão no ar.
- **Tokens duplicados:** mudança de cor ou fonte no `theme.css` do painel precisa ser repetida em `site/css/site.css`. O comentário no topo do arquivo avisa.
- **Uso permitido:** o Pages não serve para loja ou serviço comercial (G5). Páginas institucionais e legais estão dentro do uso previsto.

## 6. O que não foi possível confirmar em fonte

- Se o Pages serve `/privacidade` (sem barra final) a partir de `privacidade.html`. Por isso cada página é um `index.html` na própria pasta, forma que não depende disso.
- Se o arquivo `.nojekyll` ainda é necessário na publicação por branch. Ele está em `site/` porque não custa nada e evita que o Jekyll processe os arquivos.
- Que o Pages é gratuito em repositório público de conta pessoal no plano Free: é o comportamento conhecido, mas as páginas lidas (G1 a G5) não dizem. O Passo 2 do runbook confere na própria tela de configuração.
- O prazo de emissão do certificado: a documentação diz só que "pode levar algum tempo" e que a opção "Enforce HTTPS" pode demorar até 24 horas para aparecer (G1, G4).

## 7. Pendências que não são deste ADR

- Revisão jurídica do texto pela FUNDHAS e retirada do aviso de rascunho.
- CNPJ, endereço e canal do encarregado da FUNDHAS (marcadores `A PREENCHER` em `site/`).
- Link das páginas legais dentro do painel e do jogo (Issue própria; o jogo depende do Luiz).
- Citar o endereço da política no contrato de tratamento com a FUNDHAS (#37) e no cadastro das lojas.
