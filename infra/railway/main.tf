locals {
  # O modo da aplicação segue o nome do ambiente: não há como pedir Development nem seed em modo Production.
  aspnetcore_environment = { homologacao = "Staging", producao = "Production" }
  # ADR-0004 D9: sem valor explícito, a IA é fake em homologação e desligada em produção.
  ai_provider_padrao = { homologacao = "Fake", producao = "Off" }
  # Provedor efetivo (Issue #350): o do ambiente vence o de variaveis_web, que vence o padrão.
  provedor_ia = { for nome, a in var.ambientes : nome => coalesce(a.ai_provider, var.variaveis_web.Ai__Provider, lookup(local.ai_provider_padrao, nome, "Off")) }
  # Push (ADR-0010 §9), na mesma forma da IA: o do ambiente vence o de variaveis_web, que vence o padrão.
  push_provider_padrao = { homologacao = "Fake", producao = "Off" }
  provedor_push        = { for nome, a in var.ambientes : nome => coalesce(a.push_provider, var.variaveis_web.Push__Provider, lookup(local.push_provider_padrao, nome, "Off")) }
}

# Um projeto Railway por ambiente (ADR-0002 §5.2): o provider só lê serviço e volume no ambiente padrão do projeto.
module "ambiente" {
  source   = "./modules/ambiente"
  for_each = var.ambientes

  nome                   = each.key
  workspace_id           = var.workspace_id
  aspnetcore_environment = local.aspnetcore_environment[each.key]
  subdominio             = coalesce(each.value.subdominio, "helinho-${each.key}")
  dominio_proprio        = each.value.dominio_proprio
  repositorio            = var.repositorio
  branch                 = var.branch
  auto_deploy            = var.auto_deploy && each.key != "producao" # produção só publica à mão (ADR-0002 §7.5)
  regiao                 = var.regiao
  serverless             = var.serverless
  postgres_imagem        = var.postgres_imagem
  seed_enabled           = each.value.seed_enabled
  seed_password          = each.value.seed_enabled ? var.seed_password : null
  seed_student_password  = each.value.seed_enabled ? var.seed_student_password : null
  variaveis_web          = merge(var.variaveis_web, { Ai__Provider = local.provedor_ia[each.key], Push__Provider = local.provedor_push[each.key] })
  # A chave só vai ao ambiente cujo provedor a usa (Issue #350); vazio não é enviado.
  segredos_web = {
    Brevo__ApiKey        = var.variaveis_web.Email__Provider == "Brevo" ? var.brevo_api_key : ""
    Brevo__WebhookSecret = var.brevo_webhook_secret
    Ai__ApiKey           = local.provedor_ia[each.key] == "Anthropic" ? var.ai_api_key : ""
    # ADR-0010 §9: o JSON da conta de serviço só vai ao ambiente com Fcm.
    Push__Fcm__ServiceAccountJson = local.provedor_push[each.key] == "Fcm" ? var.fcm_service_account_json : ""
    # ADR-0011 §5.6: o certificado do Data Protection de cada ambiente só vai a ele.
    DataProtection__CertificatePfxBase64         = try(var.data_protection_certificados[each.key].pfx_base64, "")
    DataProtection__CertificatePassword          = try(var.data_protection_certificados[each.key].senha, "")
    DataProtection__PreviousCertificatePfxBase64 = try(var.data_protection_certificados[each.key].anterior_pfx_base64, "")
    DataProtection__PreviousCertificatePassword  = try(var.data_protection_certificados[each.key].anterior_senha, "")
  }
}
