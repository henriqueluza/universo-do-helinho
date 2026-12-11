# `terraform test` do `nonsensitive()` de `local.nomes_web` (Issue #320): só os nomes perdem a marca de sensível.
# Providers simulados, só `plan` em memória, sem token. Segredos sintéticos e sem formato de chave real.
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
  seed_password            = "Sintetica-seed-A1!"
  seed_student_password    = "Sintetica-aluno-B2!"
  brevo_api_key            = "sintetica-brevo-chave-C3"
  brevo_webhook_secret     = "sintetico-webhook-segredo-D4-com-32-ou-mais"
  ai_api_key               = "sintetica-ia-chave-E5"
  fcm_service_account_json = jsonencode({ type = "service_account", client_email = "push@example.org", private_key = "sintetica-fcm-F6" })
  variaveis_web = {
    Email__Provider      = "Brevo"
    Brevo__SenderEmail   = "nao-responda@example.org"
    Brevo__SenderName    = "Remetente sintético"
    App__PublicBaseUrl   = "https://painel.example.org"
    Ai__Provider         = "Anthropic"
    Ai__Model            = "modelo-sintetico-1"
    Push__Provider       = "Fcm"
    Push__Fcm__ProjectId = "projeto-sintetico"
  }
}

run "saidas_sem_valor_sensivel" {
  command = plan

  assert {
    condition = alltrue([for s in ["Sintetica-seed-A1!", "sintetica-brevo-chave-C3", "sintetico-webhook-segredo-D4-com-32-ou-mais", "sintetica-ia-chave-E5", "sintetica-fcm-F6"] :
      !strcontains(jsonencode([output.ambientes, output.url_publica, output.url_api, output.dns_dominio_proprio]), s)
    ])
    error_message = "Nenhuma saída do root pode trazer o valor de seed_password, brevo_api_key, brevo_webhook_secret, ai_api_key ou fcm_service_account_json."
  }
  assert {
    condition = toset(output.ambientes["homologacao"].variaveis_web) == toset([
      "ASPNETCORE_ENVIRONMENT", "PORT", "ConnectionStrings__Default", "Proxy__TrustForwardedHeaders", "App__PublicBaseUrl",
      "Seed__Enabled", "HELINHO_SEED_PASSWORD", "HELINHO_SEED_STUDENT_PASSWORD", "Email__Provider", "Email__DailyLimit",
      "Brevo__SenderEmail", "Brevo__SenderName", "Brevo__ApiKey", "Brevo__WebhookSecret", "Ai__Provider", "Ai__Model", "Ai__ApiKey",
      "Push__Provider", "Push__Fcm__ProjectId", "Push__Fcm__ServiceAccountJson",
      "Ai__TimeoutSeconds", "Ai__DailyQuotaPerAdmin", "Ai__DailyGlobalLimit", "Api__Auth__TokenLifetime",
      "Api__Auth__MaxFailedAttempts", "Api__Auth__LockoutDuration", "Api__Auth__LoginRateLimit", "Api__Auth__LoginRateWindow",
    ])
    error_message = "variaveis_web da saída tem só os nomes das variáveis enviadas, nenhum valor."
  }
}
