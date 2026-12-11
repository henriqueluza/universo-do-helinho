# `terraform test` da trava de auto-deploy (Issue #326, ADR-0002 §7.5): só `plan` em memória, sem token.
# Desde o ADR-0008 cada estado declara um ambiente só, então os dois casos rodam em `run` separados.
mock_provider "railway" {}
mock_provider "random" {}

variables {
  auto_deploy           = true
  seed_password         = "Sintetica-de-teste-1!" # valores sintéticos, só para satisfazer a validação
  seed_student_password = "Sintetica-de-aluno-2!"
  # ADR-0011 §5.6: producao exige o certificado do Data Protection (sintético: base64 de texto).
  data_protection_certificados = { producao = { pfx_base64 = "c2ludGV0aWNvLXByb2R1Y2Fv", senha = "Sintetica-pfx-prod-3!" } }
}

run "homologacao_segue_a_variavel" {
  command = plan

  variables {
    ambientes = { homologacao = { seed_enabled = true } }
  }

  assert {
    condition     = length(module.ambiente["homologacao"].watch_patterns) == 0
    error_message = "Com auto_deploy = true, homologacao implanta a cada push (watch_patterns vazio)."
  }
}

run "producao_nunca_herda_o_auto_deploy" {
  command = plan

  variables {
    ambientes = { producao = {} }
  }

  assert {
    condition     = tolist(module.ambiente["producao"].watch_patterns) == tolist(["/.auto-deploy-desligado"])
    error_message = "producao só publica à mão: auto_deploy = true não pode esvaziar o watch pattern (ADR-0002 §7.5)."
  }
}
