# `terraform test`: providers simulados, só `plan` em memória. Não usa token nem fala com a Railway.
mock_provider "railway" {
  # Valores sintéticos no lugar do que a Railway devolveria, já no `plan`, para conferir as saídas de DNS.
  mock_resource "railway_custom_domain" {
    override_during = plan
    defaults = {
      host_label                = "painel"
      zone                      = "example.org"
      dns_record_value          = "abc123.up.railway.app"
      verification_host_label   = "_railway-verify.painel"
      verification_record_value = "railway-verify=sintetico"
    }
  }
}
mock_provider "random" {}

variables {
  seed_password         = "Sintetica-de-teste-1!" # valores sintéticos, só para satisfazer a validação
  seed_student_password = "Sintetica-de-aluno-2!"
  # ADR-0011 §5.6: producao exige o certificado do Data Protection (sintético: base64 de texto).
  data_protection_certificados = { producao = { pfx_base64 = "c2ludGV0aWNvLXByb2R1Y2Fv", senha = "Sintetica-pfx-prod-3!" } }
}

run "padrao_cria_so_homologacao" {
  command = plan

  assert {
    condition     = keys(output.ambientes) == ["homologacao"]
    error_message = "O padrão deve criar só homologacao; producao nasce desligada."
  }
  assert {
    condition = toset(output.ambientes["homologacao"].variaveis_web) == toset([
      "ASPNETCORE_ENVIRONMENT", "PORT", "ConnectionStrings__Default", "Proxy__TrustForwardedHeaders",
      "Seed__Enabled", "HELINHO_SEED_PASSWORD", "HELINHO_SEED_STUDENT_PASSWORD", "Email__Provider", "Email__DailyLimit", "Ai__Provider",
      "Ai__TimeoutSeconds", "Push__Provider", "Ai__DailyQuotaPerAdmin", "Ai__DailyGlobalLimit",
      "Api__Auth__TokenLifetime", "Api__Auth__MaxFailedAttempts", "Api__Auth__LockoutDuration",
      "Api__Auth__LoginRateLimit", "Api__Auth__LoginRateWindow",
    ])
    error_message = "Variável vazia não pode ser enviada, e as obrigatórias não podem faltar."
  }
  # O conjunto acima só confere os nomes; os valores padrão são critério da Issue #229 (ADR-0003 D7 e ADR-0004 D6).
  assert {
    condition     = var.variaveis_web.Email__DailyLimit == "300"
    error_message = "O padrão de Email__DailyLimit é 300 (ADR-0003 D7)."
  }
  assert {
    condition     = var.variaveis_web.Ai__TimeoutSeconds == "90"
    error_message = "O padrão de Ai__TimeoutSeconds é 90 (ADR-0004 D6)."
  }
  assert {
    condition     = var.variaveis_web.Ai__DailyQuotaPerAdmin == "60"
    error_message = "O padrão de Ai__DailyQuotaPerAdmin é 60 (ADR-0004 D6)."
  }
  assert {
    condition     = var.variaveis_web.Ai__DailyGlobalLimit == "300"
    error_message = "O padrão de Ai__DailyGlobalLimit é 300 (ADR-0004 D6)."
  }
  assert {
    condition     = output.dns_dominio_proprio == { homologacao = [] }
    error_message = "Sem dominio_proprio não pode existir railway_custom_domain nem registro DNS a cadastrar."
  }
}

run "dominio_proprio_cria_o_recurso_e_as_saidas" {
  command = plan

  variables {
    ambientes = { homologacao = { seed_enabled = true, dominio_proprio = "painel.example.org" } }
  }

  assert {
    condition = output.dns_dominio_proprio["homologacao"] == [
      { tipo = "CNAME", nome = "painel", zona = "example.org", valor = "abc123.up.railway.app" },
      { tipo = "TXT", nome = "_railway-verify.painel", zona = "example.org", valor = "railway-verify=sintetico" },
    ]
    error_message = "Com dominio_proprio, a saída traz o CNAME e o TXT de verificação que a Railway devolve."
  }
  assert {
    condition     = output.ambientes["homologacao"].url_base_app == "https://painel.example.org"
    error_message = "Com dominio_proprio, App__PublicBaseUrl vale https://<domínio> por padrão."
  }
  assert {
    condition     = contains(output.ambientes["homologacao"].variaveis_web, "App__PublicBaseUrl")
    error_message = "App__PublicBaseUrl precisa ser enviada ao serviço web quando há domínio próprio."
  }
}

run "url_base_explicita_vence_o_dominio_proprio" {
  command = plan

  variables {
    ambientes     = { homologacao = { seed_enabled = true, dominio_proprio = "painel.example.org" } }
    variaveis_web = { App__PublicBaseUrl = "https://outro.example.org" }
  }

  assert {
    condition     = output.ambientes["homologacao"].url_base_app == "https://outro.example.org"
    error_message = "Valor explícito de App__PublicBaseUrl em variaveis_web vence o domínio próprio."
  }
}

run "recusa_dominio_com_esquema" {
  command = plan

  variables {
    ambientes = { homologacao = { seed_enabled = true, dominio_proprio = "https://painel.example.org" } }
  }

  expect_failures = [var.ambientes]
}

run "recusa_dominio_com_barra" {
  command = plan

  variables {
    ambientes = { homologacao = { seed_enabled = true, dominio_proprio = "painel.example.org/" } }
  }

  expect_failures = [var.ambientes]
}

run "producao_ligada_sem_seed" {
  command = plan

  variables {
    ambientes = { producao = {} }
    variaveis_web = {
      Email__Provider    = "Brevo"
      Brevo__SenderEmail = "nao-responda@example.org"
      Brevo__SenderName  = "Remetente sintético"
      App__PublicBaseUrl = "https://painel.example.org"
    }
    brevo_api_key = "chave-sintetica"
  }

  assert {
    condition     = length(setintersection(output.ambientes["producao"].variaveis_web, ["Seed__Enabled", "HELINHO_SEED_PASSWORD", "HELINHO_SEED_STUDENT_PASSWORD"])) == 0
    error_message = "Produção não pode receber as variáveis do seed."
  }
  assert {
    condition     = contains(output.ambientes["producao"].variaveis_web, "Brevo__ApiKey")
    error_message = "Segredo com valor precisa ser enviado."
  }
  assert {
    condition     = output.ambientes["producao"].provedor_ia == "Off"
    error_message = "Sem Ai__Provider explícito, a IA é Off em producao (ADR-0004 D9); o Fake de homologacao está em provedores.tftest.hcl."
  }
}

# ADR-0008: um estado por ambiente; homologação e produção nunca dividem o mesmo estado.
run "recusa_dois_ambientes_no_mesmo_estado" {
  command = plan

  variables {
    ambientes = { homologacao = { seed_enabled = true }, producao = {} }
  }

  expect_failures = [var.ambientes]
}

run "recusa_estado_sem_ambiente" {
  command = plan

  variables {
    ambientes = {}
  }

  expect_failures = [var.ambientes]
}

run "recusa_seed_em_producao" {
  command = plan

  variables {
    ambientes = { producao = { seed_enabled = true } }
  }

  expect_failures = [var.ambientes]
}

run "recusa_ambiente_desconhecido" {
  command = plan

  variables {
    ambientes = { desenvolvimento = {} }
  }

  expect_failures = [var.ambientes]
}

run "recusa_seed_sem_senha" {
  command = plan

  variables {
    seed_password = null
  }

  expect_failures = [var.seed_password]
}

run "recusa_senha_fraca" {
  command = plan

  variables {
    seed_password = "fraca"
  }

  expect_failures = [var.seed_password]
}

run "recusa_seed_sem_senha_de_aluno" {
  command = plan

  variables {
    seed_student_password = null
  }

  expect_failures = [var.seed_student_password]
}

run "recusa_senha_de_aluno_fraca" {
  command = plan

  variables {
    seed_student_password = "fraca"
  }

  expect_failures = [var.seed_student_password]
}

run "recusa_senha_de_aluno_igual_a_do_painel" {
  command = plan

  variables {
    seed_student_password = "Sintetica-de-teste-1!"
  }

  expect_failures = [var.seed_student_password]
}

run "recusa_provedor_real_sem_chave" {
  command = plan

  variables {
    variaveis_web = { Email__Provider = "Brevo", Brevo__SenderEmail = "nao-responda@example.org", Brevo__SenderName = "Remetente sintético", App__PublicBaseUrl = "https://painel.example.org", Ai__Provider = "Anthropic", Ai__Model = "modelo-sintetico-1" }
  }

  expect_failures = [var.brevo_api_key, var.ai_api_key]
}

# `null` explícito não escapa da validação: com `nullable = false` vale o padrão vazio.
run "recusa_chave_nula_com_provedor_real" {
  command = plan

  variables {
    variaveis_web = { Email__Provider = "Brevo", Brevo__SenderEmail = "nao-responda@example.org", Brevo__SenderName = "Remetente sintético", App__PublicBaseUrl = "https://painel.example.org", Ai__Provider = "Anthropic", Ai__Model = "modelo-sintetico-1" }
    brevo_api_key = null
    ai_api_key    = null
  }

  expect_failures = [var.brevo_api_key, var.ai_api_key]
}

run "nulo_explicito_vale_o_padrao" {
  command = plan

  variables {
    ambientes   = null
    regiao      = null
    auto_deploy = null
  }

  assert {
    condition     = keys(output.ambientes) == ["homologacao"]
    error_message = "`null` explícito deve cair no padrão, não em erro nem em valor vazio."
  }
}

run "aceita_imagem_postgres_pela_tag_da_major" {
  command = plan

  variables {
    postgres_imagem = "ghcr.io/railwayapp-templates/postgres-ssl:17"
  }

  assert {
    condition     = keys(output.ambientes) == ["homologacao"]
    error_message = "A imagem da Railway pela tag 17, sem digest, deve ser aceita (o PITR exige a tag da versão maior)."
  }
}

run "recusa_imagem_postgres_com_digest" {
  command = plan

  variables {
    postgres_imagem = "ghcr.io/railwayapp-templates/postgres-ssl:17@sha256:0000000000000000000000000000000000000000000000000000000000000000"
  }

  expect_failures = [var.postgres_imagem]
}

run "recusa_imagem_postgres_com_versao_menor" {
  command = plan

  variables {
    postgres_imagem = "ghcr.io/railwayapp-templates/postgres-ssl:17.12"
  }

  expect_failures = [var.postgres_imagem]
}

run "recusa_imagem_postgres_de_outra_major" {
  command = plan

  variables {
    postgres_imagem = "ghcr.io/railwayapp-templates/postgres-ssl:16"
  }

  expect_failures = [var.postgres_imagem]
}

run "recusa_imagem_postgres_digest_curto" {
  command = plan

  variables {
    postgres_imagem = "ghcr.io/railwayapp-templates/postgres-ssl:17@sha256:000000000000000000000000000000000000000000000000000000000000000"
  }

  expect_failures = [var.postgres_imagem]
}

run "recusa_imagem_postgres_digest_maiusculo" {
  command = plan

  variables {
    postgres_imagem = "ghcr.io/railwayapp-templates/postgres-ssl:17@sha256:ABCDEF0000000000000000000000000000000000000000000000000000000000"
  }

  expect_failures = [var.postgres_imagem]
}

run "recusa_imagem_postgres_com_minor" {
  command = plan

  variables {
    postgres_imagem = "ghcr.io/railwayapp-templates/postgres-ssl:17.12@sha256:0000000000000000000000000000000000000000000000000000000000000000"
  }

  expect_failures = [var.postgres_imagem]
}

# A imagem oficial não liga o PITR (ADR-0011 §5.1 e §13 item 2).
run "recusa_imagem_postgres_oficial" {
  command = plan

  variables {
    postgres_imagem = "postgres:17.12@sha256:0000000000000000000000000000000000000000000000000000000000000000"
  }

  expect_failures = [var.postgres_imagem]
}
