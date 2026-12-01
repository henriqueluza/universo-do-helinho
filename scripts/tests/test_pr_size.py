"""Testes da escolha da base do scripts/pr-size.py (Issue #315).

Rodar:  python3 -m unittest discover -s scripts/tests
"""
import importlib.util
import unittest
from pathlib import Path

_spec = importlib.util.spec_from_file_location("pr_size", Path(__file__).resolve().parents[1] / "pr-size.py")
pr_size = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(pr_size)

CI = {"PR_NUMBER": "233", "GH_TOKEN": "token-sintetico", "GITHUB_REPOSITORY": "dono/repo"}


class ResolveBaseTests(unittest.TestCase):
    def test_pr_empilhado_usa_a_base_da_api_e_nao_a_do_evento(self):
        chamadas = []

        def fetch(repo, number, token):
            chamadas.append((repo, number))
            return "issue-99-terraform-esqueleto"

        base = pr_size.resolve_base("origin/main", CI, fetch)
        self.assertEqual(base, "origin/issue-99-terraform-esqueleto")
        self.assertEqual(chamadas, [("dono/repo", "233")])

    def test_base_do_evento_igual_a_da_api_nao_muda_a_medida(self):
        self.assertEqual(pr_size.resolve_base("origin/main", CI, lambda *_: "main"), "origin/main")

    def test_api_indisponivel_cai_na_base_do_evento(self):
        self.assertEqual(pr_size.resolve_base("origin/main", CI, lambda *_: None), "origin/main")

    def test_fora_do_ci_nao_consulta_a_api(self):
        def fetch(*_):
            raise AssertionError("não deveria consultar a API sem token e número do PR")

        self.assertEqual(pr_size.resolve_base("origin/main", {}, fetch), "origin/main")


if __name__ == "__main__":
    unittest.main()
