# `terraform test` do push (ADR-0010 §9): providers simulados, só `plan` em memória, sem token.
# O JSON da conta de serviço é sintético, montado com jsonencode e sem chave privada real.
mock_provider "railway" {}
mock_provider "random" {}

variables {
  seed_password         = "Sintetica-de-teste-1!" # valores sintéticos, só para satisfazer a validação
  seed_student_password = "Sintetica-de-aluno-2!"
  # ADR-0011 §5.6: producao exige o certificado do Data Protection (sintético: base64 de texto).
  data_protection_certificados = { producao = { pfx_base64 = "c2ludGV0aWNvLXByb2R1Y2Fv", senha = "Sintetica-pfx-prod-3!" } }
  fcm_service_account_json     = jsonencode({ type = "service_account", client_email = "push@example.org", private_key = "sintetica" })
}

# O JSON fica exportado no shell, mas só vai ao ambiente com Fcm; o padrão é Fake em homologacao e Off em producao.
run "padrao_por_ambiente_sem_segredo" {
  command = plan
  assert {
    condition     = output.ambientes["homologacao"].provedor_push == "Fake" && !contains(output.ambientes["homologacao"].variaveis_web, "Push__Fcm__ServiceAccountJson")
    error_message = "Sem configuração, o push sobe em Fake na homologacao, sem o JSON."
  }
}

run "producao_padrao_off" {
  command = plan
  variables {
    ambientes = { producao = {} }
  }
  assert {
    condition     = output.ambientes["producao"].provedor_push == "Off" && !contains(output.ambientes["producao"].variaveis_web, "Push__Fcm__ServiceAccountJson")
    error_message = "Sem push_provider próprio, a produção fica em Off e sem o JSON."
  }
}

run "variaveis_web_vence_o_padrao" {
  command = plan
  variables {
    variaveis_web = { Push__Provider = "Off" }
  }
  assert {
    condition     = output.ambientes["homologacao"].provedor_push == "Off"
    error_message = "variaveis_web.Push__Provider vence o padrão do ambiente."
  }
}

run "fcm_pelo_ambiente_envia_projeto_e_segredo" {
  command = plan
  variables {
    ambientes     = { homologacao = { seed_enabled = true, push_provider = "Fcm" } }
    variaveis_web = { Push__Fcm__ProjectId = "projeto-sintetico" }
  }
  assert {
    condition = output.ambientes["homologacao"].provedor_push == "Fcm" && length(setsubtract(
    ["Push__Provider", "Push__Fcm__ProjectId", "Push__Fcm__ServiceAccountJson"], output.ambientes["homologacao"].variaveis_web)) == 0
    error_message = "ambientes.homologacao.push_provider = Fcm envia o provedor, o id do projeto e o JSON."
  }
}

run "ambiente_vence_variaveis_web" {
  command = plan
  variables {
    ambientes     = { producao = { push_provider = "Fake" } }
    variaveis_web = { Push__Provider = "Fcm", Push__Fcm__ProjectId = "projeto-sintetico" }
  }
  assert {
    condition     = output.ambientes["producao"].provedor_push == "Fake" && !contains(output.ambientes["producao"].variaveis_web, "Push__Fcm__ServiceAccountJson")
    error_message = "ambientes.<nome>.push_provider vence variaveis_web.Push__Provider, e o JSON não vai com Fake."
  }
}

run "recusa_fcm_de_variaveis_web_em_producao" {
  command = plan
  variables {
    ambientes     = { producao = {} }
    variaveis_web = { Push__Provider = "Fcm", Push__Fcm__ProjectId = "projeto-sintetico" }
  }
  expect_failures = [var.variaveis_web]
}

run "recusa_fcm_sem_projeto" {
  command = plan
  variables {
    ambientes = { homologacao = { seed_enabled = true, push_provider = "Fcm" } }
  }
  expect_failures = [var.variaveis_web]
}

run "recusa_fcm_sem_segredo" {
  command = plan
  variables {
    variaveis_web            = { Push__Provider = "Fcm", Push__Fcm__ProjectId = "projeto-sintetico" }
    fcm_service_account_json = ""
  }
  expect_failures = [var.fcm_service_account_json]
}

run "recusa_id_de_projeto_fora_do_formato" {
  command = plan
  variables {
    variaveis_web = { Push__Fcm__ProjectId = "Projeto_Sintetico" }
  }
  expect_failures = [var.variaveis_web]
}

run "recusa_provedor_desconhecido_no_ambiente" {
  command = plan
  variables {
    ambientes = { homologacao = { seed_enabled = true, push_provider = "Apns" } }
  }
  expect_failures = [var.ambientes]
}

run "recusa_provedor_desconhecido_em_variaveis_web" {
  command = plan
  variables {
    variaveis_web = { Push__Provider = "Apns" }
  }
  expect_failures = [var.variaveis_web]
}

run "recusa_segredo_que_nao_e_json" {
  command = plan
  variables {
    fcm_service_account_json = "nao-e-json"
  }
  expect_failures = [var.fcm_service_account_json]
}

run "recusa_json_que_nao_e_conta_de_servico" {
  command = plan
  variables {
    fcm_service_account_json = jsonencode({ type = "authorized_user", client_email = "push@example.org", private_key = "sintetica" })
  }
  expect_failures = [var.fcm_service_account_json]
}

run "recusa_conta_de_servico_sem_chave_privada" {
  command = plan
  variables {
    fcm_service_account_json = jsonencode({ type = "service_account", client_email = "push@example.org" })
  }
  expect_failures = [var.fcm_service_account_json]
}

# Limite diário de avisos manuais (ADR-0010 §6): só a homologação muda, para teste.
run "limite_de_avisos_sobe_na_homologacao" {
  command = plan
  variables {
    variaveis_web = { Push__NoticeDailyLimit = "100" }
  }
  assert {
    condition     = contains(output.ambientes["homologacao"].variaveis_web, "Push__NoticeDailyLimit")
    error_message = "variaveis_web.Push__NoticeDailyLimit vai ao serviço web da homologacao."
  }
}

run "limite_de_avisos_vazio_nao_e_enviado" {
  command = plan
  assert {
    condition     = !contains(output.ambientes["homologacao"].variaveis_web, "Push__NoticeDailyLimit")
    error_message = "Sem valor, a variável não é enviada e vale o padrão da aplicação."
  }
}

run "recusa_limite_de_avisos_em_producao" {
  command = plan
  variables {
    ambientes     = { producao = {} }
    variaveis_web = { Push__NoticeDailyLimit = "100" }
  }
  expect_failures = [var.variaveis_web]
}

run "recusa_limite_de_avisos_fora_de_1_a_100" {
  command = plan
  variables {
    variaveis_web = { Push__NoticeDailyLimit = "101" }
  }
  expect_failures = [var.variaveis_web]
}
