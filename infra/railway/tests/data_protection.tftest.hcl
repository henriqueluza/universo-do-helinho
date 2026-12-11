# `terraform test` do certificado do Data Protection por ambiente (ADR-0011 §5.6): providers simulados, só `plan`
# em memória, sem token. PFX e senhas sintéticos: base64 de texto, não um certificado real.
mock_provider "railway" {
  # Ids e domínio gerados já no `plan`: as saídas ficam conhecidas e podem ser varridas.
  override_during = plan
  mock_resource "railway_project" {
    defaults = { id = "00000000-0000-4000-8000-000000000001", default_environment = { id = "00000000-0000-4000-8000-000000000002" } }
  }
  mock_resource "railway_service" { defaults = { id = "00000000-0000-4000-8000-000000000003" } }
  mock_resource "railway_service_domain" { defaults = { domain = "helinho-homologacao.up.railway.app" } }
}
mock_provider "random" {}

variables {
  seed_password         = "Sintetica-de-teste-1!"
  seed_student_password = "Sintetica-de-aluno-2!"
}

run "sem_certificado_nada_e_enviado_fora_de_producao" {
  command = plan
  assert {
    condition     = length([for n in output.ambientes["homologacao"].variaveis_web : n if startswith(n, "DataProtection__")]) == 0
    error_message = "Sem data_protection_certificados, homologacao não recebe variável DataProtection__*."
  }
}

run "certificado_de_um_ambiente_nao_vai_ao_outro" {
  command = plan
  variables {
    data_protection_certificados = { producao = { pfx_base64 = "c2ludGV0aWNvLXByb2R1Y2Fv", senha = "Sintetica-pfx-prod-3!" } }
  }
  assert {
    condition     = length([for n in output.ambientes["homologacao"].variaveis_web : n if startswith(n, "DataProtection__")]) == 0
    error_message = "O certificado de producao não pode ir à homologacao."
  }
}

run "certificado_e_rotacao_enviados_sem_valor_nas_saidas" {
  command = plan
  variables {
    data_protection_certificados = { homologacao = {
      pfx_base64 = "c2ludGV0aWNvLW5vdm8=", senha = "Sintetica-pfx-novo-4!", anterior_pfx_base64 = "c2ludGV0aWNvLWFudGlnbw==", anterior_senha = "Sintetica-pfx-antigo-5!"
    } }
  }
  assert {
    condition = toset([for n in output.ambientes["homologacao"].variaveis_web : n if startswith(n, "DataProtection__")]) == toset([
      "DataProtection__CertificatePfxBase64", "DataProtection__CertificatePassword",
      "DataProtection__PreviousCertificatePfxBase64", "DataProtection__PreviousCertificatePassword",
    ])
    error_message = "Com certificado e anterior, homologacao recebe as quatro variáveis DataProtection__*."
  }
  assert {
    condition = alltrue([for s in ["c2ludGV0aWNvLW5vdm8=", "Sintetica-pfx-novo-4!", "c2ludGV0aWNvLWFudGlnbw==", "Sintetica-pfx-antigo-5!"] :
      !strcontains(jsonencode([output.ambientes, output.url_publica, output.url_api, output.dns_dominio_proprio]), s)
    ])
    error_message = "Nenhuma saída do root pode trazer o PFX ou a senha do Data Protection."
  }
}

run "producao_com_o_proprio_certificado" {
  command = plan
  variables {
    ambientes                    = { producao = {} }
    data_protection_certificados = { producao = { pfx_base64 = "c2ludGV0aWNvLXByb2R1Y2Fv", senha = "Sintetica-pfx-prod-3!" } }
  }
  assert {
    condition = toset([for n in output.ambientes["producao"].variaveis_web : n if startswith(n, "DataProtection__")]) == toset([
      "DataProtection__CertificatePfxBase64", "DataProtection__CertificatePassword",
    ])
    error_message = "producao recebe o próprio certificado e a senha; sem anterior, as variáveis Previous* não são enviadas."
  }
}

run "recusa_producao_sem_certificado" {
  command = plan
  variables {
    ambientes                    = { producao = {} }
    data_protection_certificados = { homologacao = { pfx_base64 = "c2ludGV0aWNvLW5vdm8=", senha = "Sintetica-pfx-novo-4!" } }
  }
  expect_failures = [var.data_protection_certificados]
}

run "recusa_ambiente_desconhecido" {
  command = plan
  variables {
    data_protection_certificados = { staging = { pfx_base64 = "c2ludGV0aWNvLW5vdm8=", senha = "Sintetica-pfx-novo-4!" } }
  }
  expect_failures = [var.data_protection_certificados]
}

run "recusa_pfx_que_nao_e_base64_numa_linha" {
  command = plan
  variables {
    data_protection_certificados = { homologacao = { pfx_base64 = "c2ludGV0aWNv\nLW5vdm8=", senha = "Sintetica-pfx-novo-4!" } }
  }
  expect_failures = [var.data_protection_certificados]
}

run "recusa_base64_com_tamanho_invalido" {
  command = plan
  variables {
    data_protection_certificados = { homologacao = { pfx_base64 = "c2ludGV0aWNvL", senha = "Sintetica-pfx-novo-4!" } }
  }
  expect_failures = [var.data_protection_certificados]
}

run "recusa_pfx_sem_senha" {
  command = plan
  variables {
    data_protection_certificados = { homologacao = { pfx_base64 = "c2ludGV0aWNvLW5vdm8=", senha = "" } }
  }
  expect_failures = [var.data_protection_certificados]
}

run "recusa_anterior_sem_senha" {
  command = plan
  variables {
    data_protection_certificados = { homologacao = {
      pfx_base64 = "c2ludGV0aWNvLW5vdm8=", senha = "Sintetica-pfx-novo-4!", anterior_pfx_base64 = "c2ludGV0aWNvLWFudGlnbw=="
    } }
  }
  expect_failures = [var.data_protection_certificados]
}

run "recusa_anterior_igual_ao_atual" {
  command = plan
  variables {
    data_protection_certificados = { homologacao = {
      pfx_base64 = "c2ludGV0aWNvLW5vdm8=", senha = "Sintetica-pfx-novo-4!", anterior_pfx_base64 = "c2ludGV0aWNvLW5vdm8=", anterior_senha = "Sintetica-pfx-novo-4!"
    } }
  }
  expect_failures = [var.data_protection_certificados]
}
