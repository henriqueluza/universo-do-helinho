"""Confere o site estático de site/ (ADR-0012): sem recurso de fora, sem script,
links internos que resolvem e o cabeçalho mínimo de cada página."""
import re
import unittest
from html.parser import HTMLParser
from pathlib import Path

SITE = Path(__file__).resolve().parents[2] / "site"
ORIGEM = "https://universodohelinho.com.br"
# Atributos que fazem o navegador buscar algo sozinho, sem clique de quem lê.
CARREGA = {("link", "href"), ("img", "src"), ("script", "src"), ("source", "src"), ("iframe", "src")}


class Pagina(HTMLParser):
    def __init__(self):
        super().__init__()
        self.tags, self.lang, self.h1 = [], None, 0

    def handle_starttag(self, tag, attrs):
        attrs = dict(attrs)
        self.tags.append((tag, attrs))
        if tag == "html":
            self.lang = attrs.get("lang")
        if tag == "h1":
            self.h1 += 1


def paginas() -> list[Path]:
    return sorted(SITE.rglob("*.html"))


def ler(caminho: Path) -> Pagina:
    pagina = Pagina()
    pagina.feed(caminho.read_text(encoding="utf-8"))
    return pagina


def destino(pagina: Path, href: str) -> Path:
    """Arquivo que o GitHub Pages serve para um link interno."""
    alvo = href.split("#")[0].split("?")[0]
    base = SITE if alvo.startswith("/") else pagina.parent
    arquivo = (base / alvo.lstrip("/")).resolve()
    return arquivo / "index.html" if arquivo.is_dir() else arquivo


class SiteTest(unittest.TestCase):
    def test_tem_paginas(self):
        self.assertTrue((SITE / "index.html").is_file())
        self.assertTrue((SITE / "privacidade" / "index.html").is_file())
        self.assertTrue((SITE / "termos" / "index.html").is_file())

    def test_pagina_legal_sem_rascunho_ligada_ao_site(self):
        for rota, secoes in (("privacidade", 12), ("termos", 11)):
            with self.subTest(pagina=rota):
                caminho = SITE / rota / "index.html"
                texto, pagina = caminho.read_text(encoding="utf-8"), ler(caminho)
                self.assertNotIn("Rascunho", texto)
                self.assertNotIn("A PREENCHER", texto)
                for arquivo in ("index.html", "sitemap.xml"):
                    self.assertIn(f"/{rota}/", (SITE / arquivo).read_text(encoding="utf-8"))
                ids = [a["id"] for t, a in pagina.tags if t == "section" and "id" in a]
                ancoras = [a["href"][1:] for t, a in pagina.tags if t == "a" and a.get("href", "").startswith("#")]
                self.assertEqual(len(ids), secoes)
                self.assertEqual([a for a in ancoras if a in ids], ids)
                self.assertLessEqual(set(ancoras), {a["id"] for _, a in pagina.tags if "id" in a})

    def test_nada_carrega_de_outro_dominio_e_nao_ha_script(self):
        for caminho in paginas():
            for tag, attrs in ler(caminho).tags:
                with self.subTest(pagina=str(caminho.relative_to(SITE)), tag=tag):
                    self.assertNotEqual(tag, "script")
                    self.assertNotIn("style", attrs)
                    for nome in ("href", "src"):
                        valor = attrs.get(nome, "")
                        if (tag, nome) in CARREGA and attrs.get("rel") != "canonical":
                            self.assertNotRegex(valor, r"^(https?:)?//")
        css = (SITE / "css" / "site.css").read_text(encoding="utf-8")
        self.assertNotRegex(css, r"url\(\s*[\"']?(https?:)?//")
        self.assertNotIn("@import", css)

    def test_links_internos_resolvem(self):
        for caminho in paginas():
            for tag, attrs in ler(caminho).tags:
                for nome in ("href", "src"):
                    valor = attrs.get(nome)
                    if not valor or re.match(r"^(https?:|mailto:|tel:|#)", valor):
                        continue
                    with self.subTest(pagina=str(caminho.relative_to(SITE)), link=valor):
                        self.assertTrue(destino(caminho, valor).is_file())

    def test_cabecalho_de_cada_pagina(self):
        for caminho in paginas():
            pagina = ler(caminho)
            metas = {a.get("name"): a.get("content") for t, a in pagina.tags if t == "meta"}
            canonicos = [a.get("href") for t, a in pagina.tags if t == "link" and a.get("rel") == "canonical"]
            with self.subTest(pagina=str(caminho.relative_to(SITE))):
                self.assertEqual(pagina.lang, "pt-BR")
                self.assertEqual(pagina.h1, 1)
                self.assertIn("title", [t for t, _ in pagina.tags])
                self.assertTrue(metas.get("description"))
                self.assertIn("width=device-width", metas.get("viewport", ""))
                rota = caminho.parent.relative_to(SITE).as_posix()
                esperado = [] if caminho.name == "404.html" else [ORIGEM + ("/" if rota == "." else f"/{rota}/")]
                self.assertEqual(canonicos, esperado)

    def test_termos_tem_secoes_data_e_link_da_privacidade(self):
        html = (SITE / "termos" / "index.html").read_text(encoding="utf-8")
        self.assertNotIn("Rascunho em revisão", html)
        self.assertRegex(html, r'<time datetime="\d{4}-\d{2}-\d{2}">')
        ids = ["servico", "quem", "conta", "regras", "conteudo-do-jogo", "disponibilidade",
               "encerramento", "dados", "mudancas", "lei", "contato"]
        for secao in ids:
            with self.subTest(secao=secao):
                self.assertIn(f'<section id="{secao}">', html)
        self.assertIn('href="/privacidade/"', html)
        self.assertNotIn("acompanha o uso da conta", html)

    def test_paginas_legais_trazem_os_dados_da_fundhas_e_da_rock(self):
        privacidade = (SITE / "privacidade" / "index.html").read_text(encoding="utf-8")
        termos = (SITE / "termos" / "index.html").read_text(encoding="utf-8")
        cnpj, endereco, telefone = "57.522.468/0001-63", "Rua Santarém, 560", "(12) 3932-0533"
        for dado in ("Rock Serviços de Tecnologia Ltda.", "34.752.989/0001-01", cnpj, endereco, telefone):
            with self.subTest(pagina="privacidade", dado=dado):
                self.assertIn(dado, privacidade)
        for dado in (cnpj, endereco, telefone):
            with self.subTest(pagina="termos", dado=dado):
                self.assertIn(dado, termos)
        encarregado = privacidade.split("Encarregado pelo tratamento de dados pessoais</strong>")[1].split("</p>")[0]
        self.assertIn("Contato:", encarregado)
        self.assertIn("Nome: Julio Cesar Ribeiro da Silva", encarregado)
        self.assertNotIn("CPF", encarregado)

    def test_nenhuma_pagina_tem_marcador_nem_aviso_de_rascunho(self):
        for caminho in paginas():
            with self.subTest(pagina=caminho.relative_to(SITE).as_posix()):
                texto = caminho.read_text(encoding="utf-8")
                self.assertNotIn("A PREENCHER", texto)
                self.assertNotIn("Rascunho", texto)


if __name__ == "__main__":
    unittest.main()
