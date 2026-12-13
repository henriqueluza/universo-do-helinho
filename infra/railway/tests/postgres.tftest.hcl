# `terraform test` do banco com PITR (ADR-0011 §5.2, Issue #471): providers simulados, só `plan` em memória, sem token.
mock_provider "railway" {}
mock_provider "random" {}

variables {
  seed_password         = "Sintetica-de-teste-1!" # valores sintéticos, só para satisfazer a validação
  seed_student_password = "Sintetica-de-aluno-2!"
  # ADR-0011 §5.6: producao exige o certificado do Data Protection (sintético: base64 de texto).
  data_protection_certificados = { producao = { pfx_base64 = "c2ludGV0aWNvLXByb2R1Y2Fv", senha = "Sintetica-pfx-prod-3!" } }
}

run "homologacao_na_imagem_da_railway_sem_variaveis_do_pitr" {
  command = plan

  assert {
    condition     = module.ambiente["homologacao"].postgres.imagem == "ghcr.io/railwayapp-templates/postgres-ssl:17"
    error_message = "O padrão de postgres_imagem é a postgres-ssl:17 da Railway, pela tag da versão maior e sem digest (o PITR recusa digest)."
  }
  assert {
    condition     = module.ambiente["homologacao"].postgres.imagem == var.postgres_imagem
    error_message = "O serviço Postgres usa exatamente a imagem de postgres_imagem."
  }
  # Conjunto exato: um nome novo no Terraform passa a ser dele, e um nome do PITR seria reescrito no `apply`.
  assert {
    condition = toset(module.ambiente["homologacao"].postgres.variaveis) == toset([
      "POSTGRES_DB", "POSTGRES_USER", "POSTGRES_PASSWORD", "PGDATA", "PGHOST", "PGPORT", "PGDATABASE", "PGUSER", "PGPASSWORD",
    ])
    error_message = "O Terraform gerencia só as variáveis POSTGRES_* e PG* do banco."
  }
  assert {
    condition = alltrue([for nome in module.ambiente["homologacao"].postgres.variaveis :
      !anytrue([for prefixo in ["WAL_ARCHIVE_", "WAL_RECOVER_FROM_", "POSTGRES_RECOVERY_TARGET_"] : startswith(nome, prefixo)])
    ])
    error_message = "As variáveis do PITR (WAL_ARCHIVE_*, WAL_RECOVER_FROM_*, POSTGRES_RECOVERY_TARGET_*) são da Railway, nunca do Terraform."
  }
}

run "producao_igual_a_homologacao" {
  command = plan

  variables {
    ambientes = { producao = {} }
  }

  assert {
    condition     = module.ambiente["producao"].postgres.imagem == var.postgres_imagem
    error_message = "A produção usa a mesma imagem fixada da homologação (ADR-0011 §5.2 item 3)."
  }
  assert {
    condition = toset(module.ambiente["producao"].postgres.variaveis) == toset([
      "POSTGRES_DB", "POSTGRES_USER", "POSTGRES_PASSWORD", "PGDATA", "PGHOST", "PGPORT", "PGDATABASE", "PGUSER", "PGPASSWORD",
    ])
    error_message = "Na produção o Terraform também gerencia só as variáveis POSTGRES_* e PG* do banco."
  }
}
