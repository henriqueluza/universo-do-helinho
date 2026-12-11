output "url_publica" {
  value = "https://${railway_service_domain.web.domain}"
}

output "resumo" {
  value = {
    projeto_id          = railway_project.this.id
    ambiente_id         = railway_project.this.default_environment.id
    servico_web         = railway_service.web.name
    servico_web_id      = railway_service.web.id
    servico_postgres    = railway_service.postgres.name
    servico_postgres_id = railway_service.postgres.id
    variaveis_web       = local.nomes_web
    url_base_app        = local.url_base_app
    provedor_email      = var.variaveis_web.Email__Provider
    provedor_ia         = var.variaveis_web.Ai__Provider
    provedor_push       = var.variaveis_web.Push__Provider
  }
}

# `nome` é relativo à `zona`, como a Railway devolve. O TXT prova a posse do domínio e é público: não é segredo.
output "dns_dominio_proprio" {
  value = flatten([for d in railway_custom_domain.web : [
    { tipo = "CNAME", nome = d.host_label, zona = d.zone, valor = d.dns_record_value },
    { tipo = "TXT", nome = d.verification_host_label, zona = d.zone, valor = d.verification_record_value },
  ]])
}

# Só para o `terraform test`: o recurso do módulo filho não é endereçável em `assert` no root.
output "watch_patterns" {
  value = railway_service.web.watch_patterns
}

# Só para o `terraform test` (ADR-0011 §5.2): imagem do banco e nomes (sem valor) das variáveis que o Terraform gerencia nele.
output "postgres" {
  value = {
    imagem    = railway_service.postgres.source_image
    variaveis = [for v in railway_variable_collection.postgres.variables : v.name]
  }
}
