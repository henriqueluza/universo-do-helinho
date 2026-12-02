# Segredo nunca tem valor real em `default` (`null` ou vazio = não definido) e leva `sensitive = true`.
# `nullable = false`: `null` explícito vale o padrão e não escapa das validações. Só `workspace_id` e
# `seed_password`/`seed_student_password` aceitam `null`, que neles quer dizer "não definido".

variable "workspace_id" {
  description = "Id do workspace da Railway. Obrigatório se o token enxergar mais de um workspace."
  type        = string
  default     = null
}

variable "ambientes" {
  description = "Ambiente a criar, com um projeto Railway: exatamente uma chave por estado (ADR-0008). `producao` nasce desligada e só existe se for declarada aqui, com o backend dela."
  type = map(object({
    seed_enabled = optional(bool, false)
    subdominio   = optional(string) # padrão: helinho-<ambiente>; precisa ser único em up.railway.app
    # Domínio próprio do serviço web (FQDN em minúsculas, sem esquema nem barra); vazio = só o *.up.railway.app.
    dominio_proprio = optional(string, "")
    # Provedor de IA deste ambiente (Off, Fake ou Anthropic); vence variaveis_web.Ai__Provider (Issue #350).
    ai_provider = optional(string)
  }))
  default  = { homologacao = { seed_enabled = true } }
  nullable = false

  # ADR-0008: um estado por ambiente. Cada execução declara um ambiente só, com o backend e a credencial dele.
  validation {
    condition     = length(var.ambientes) == 1
    error_message = "Declare exatamente um ambiente: cada um tem estado, bucket e credencial próprios (ADR-0008). Para produção, use estado/producao.s3.tfbackend."
  }
  validation {
    condition     = alltrue([for nome in keys(var.ambientes) : contains(["homologacao", "producao"], nome)])
    error_message = "Ambientes aceitos: homologacao e producao."
  }
  validation {
    condition     = alltrue([for nome, a in var.ambientes : nome == "homologacao" || !a.seed_enabled])
    error_message = "O seed sintético só pode ser ligado em homologacao."
  }
  validation {
    condition = alltrue([
      for a in var.ambientes : a.dominio_proprio == "" || can(regex("^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\\.)+[a-z]{2,63}$", a.dominio_proprio))
    ])
    error_message = "dominio_proprio aceita só o nome do host em minúsculas, como painel.example.org: sem https://, sem barra, sem porta e sem curinga."
  }
  validation {
    condition     = alltrue([for a in var.ambientes : contains(["Off", "Fake", "Anthropic"], coalesce(a.ai_provider, "Off"))])
    error_message = "ambientes.<nome>.ai_provider aceita Off, Fake ou Anthropic."
  }
}

variable "repositorio" {
  description = "Repositório GitHub do serviço web, no formato dono/nome."
  type        = string
  default     = "henriqueluza/universo-do-helinho"
  nullable    = false
}

variable "branch" {
  description = "Branch que a Railway implanta."
  type        = string
  default     = "main"
  nullable    = false
}

variable "auto_deploy" {
  description = "Implantar a cada push na branch. Desligado, a publicação é manual (Deploy Latest Commit no painel)."
  type        = bool
  default     = false
  nullable    = false
}

variable "regiao" {
  description = "Região da Railway do serviço web e do banco."
  type        = string
  default     = "us-east4-eqdc4a"
  nullable    = false
}

variable "serverless" {
  description = "Deixar o serviço web dormir quando ocioso."
  type        = bool
  default     = false
  nullable    = false
}

variable "postgres_imagem" {
  description = "Imagem oficial do PostgreSQL 17, com a minor e o digest (lista de manifestos) fixados."
  type        = string
  default     = "postgres:17.12@sha256:97fb53376be3e4fb1a8a61421daa69dcc3bf2fa39bda3259f5245f9a455af1a9"
  nullable    = false

  validation {
    condition     = can(regex("^postgres:17\\.[0-9]+@sha256:[0-9a-f]{64}$", var.postgres_imagem))
    error_message = "Use a imagem oficial no formato postgres:17.<minor>@sha256:<64 hex>."
  }
}

variable "seed_password" {
  description = "Senha dos usuários do seed sintético (HELINHO_SEED_PASSWORD). Obrigatória enquanto algum ambiente tiver seed_enabled."
  type        = string
  sensitive   = true
  default     = null

  validation {
    condition = !anytrue([for a in var.ambientes : a.seed_enabled]) || alltrue([
      for padrao in ["^.{16,}$", "[a-z]", "[A-Z]", "[0-9]", "[^a-zA-Z0-9]"] : can(regex(padrao, var.seed_password))
    ])
    error_message = "Com o seed ligado, defina TF_VAR_seed_password com 16 ou mais caracteres, com minúscula, maiúscula, dígito e símbolo."
  }
}

variable "seed_student_password" {
  description = "Senha dos alunos do seed (HELINHO_SEED_STUDENT_PASSWORD), a credencial entregue ao desenvolvedor do jogo. Obrigatória enquanto algum ambiente tiver seed_enabled e diferente de seed_password."
  type        = string
  sensitive   = true
  default     = null

  validation {
    condition = !anytrue([for a in var.ambientes : a.seed_enabled]) || alltrue([
      for padrao in ["^.{16,}$", "[a-z]", "[A-Z]", "[0-9]", "[^a-zA-Z0-9]"] : can(regex(padrao, var.seed_student_password))
    ])
    error_message = "Com o seed ligado, defina TF_VAR_seed_student_password com 16 ou mais caracteres, com minúscula, maiúscula, dígito e símbolo."
  }
  validation {
    condition     = !anytrue([for a in var.ambientes : a.seed_enabled]) || var.seed_student_password != var.seed_password
    error_message = "TF_VAR_seed_student_password precisa ser diferente de TF_VAR_seed_password: a senha dos alunos não pode abrir o painel."
  }
}

variable "variaveis_web" {
  description = "Configuração sem segredo do serviço web, pelo nome da variável de ambiente. Valor vazio não é enviado à Railway."
  type = object({
    Api__Auth__TokenLifetime     = optional(string, "08:00:00")
    Api__Auth__MaxFailedAttempts = optional(string, "5")
    Api__Auth__LockoutDuration   = optional(string, "00:15:00")
    Api__Auth__LoginRateLimit    = optional(string, "10")
    Api__Auth__LoginRateWindow   = optional(string, "00:01:00")
    # E-mail (ADR-0003 §7 e D7). Com Brevo, remetente e URL pública passam a ser obrigatórios.
    Email__Provider    = optional(string, "Fake")
    Email__DailyLimit  = optional(string, "300") # teto diário de envios; 0 = sem teto
    Brevo__SenderEmail = optional(string, "")
    Brevo__SenderName  = optional(string, "")
    App__PublicBaseUrl = optional(string, "")
    # IA (ADR-0004 §13, §14 e D9). ambientes.<nome>.ai_provider vence; omitido ou vazio: Fake em homologacao, Off em producao.
    Ai__Provider           = optional(string)
    Ai__Model              = optional(string, "")
    Ai__TimeoutSeconds     = optional(string, "90")
    Ai__DailyQuotaPerAdmin = optional(string, "60")
    Ai__DailyGlobalLimit   = optional(string, "300")
  })
  default  = {}
  nullable = false

  validation {
    condition     = contains(["Fake", "Brevo"], var.variaveis_web.Email__Provider)
    error_message = "Email__Provider aceita Fake ou Brevo."
  }
  validation {
    condition     = contains(["Off", "Fake", "Anthropic"], coalesce(var.variaveis_web.Ai__Provider, "Off"))
    error_message = "Ai__Provider aceita Off, Fake ou Anthropic."
  }
  # As quatro validações abaixo repetem no `plan` o que a aplicação recusa na subida: EmailOptions.Errors() (remetente
  # que seja e-mail, nome com até 70 caracteres, URL https absoluta sem caminho) e as AiOptions do ADR-0004 §14. De
  # propósito o `plan` é mais estrito: confere o formato mesmo com Fake, recusa no remetente os sinais de nome e lista
  # (`<>"(),;:`) e, na URL, barra final e maiúscula.
  validation {
    condition = (var.variaveis_web.Brevo__SenderEmail == "" ? var.variaveis_web.Email__Provider != "Brevo" :
    can(regex("^[^@\\s<>\"(),;:]+@[^@\\s<>\"(),;:]+\\.[^@\\s<>\"(),;:]+$", var.variaveis_web.Brevo__SenderEmail)))
    error_message = "Brevo__SenderEmail precisa ser um e-mail válido (só o endereço, sem nome nem os sinais <>\"(),;:) e é obrigatório com Email__Provider = \"Brevo\"."
  }
  validation {
    condition = length(var.variaveis_web.Brevo__SenderName) <= 70 && (
    var.variaveis_web.Email__Provider != "Brevo" || trimspace(var.variaveis_web.Brevo__SenderName) != "")
    error_message = "Brevo__SenderName tem até 70 caracteres e é obrigatório com Email__Provider = \"Brevo\"."
  }
  validation {
    condition = (var.variaveis_web.App__PublicBaseUrl != ""
      ? can(regex("^https://[a-z0-9]([a-z0-9.-]*[a-z0-9])?(:[0-9]{1,5})?$", var.variaveis_web.App__PublicBaseUrl))
    : var.variaveis_web.Email__Provider != "Brevo" || alltrue([for a in var.ambientes : a.dominio_proprio != ""]))
    error_message = "App__PublicBaseUrl precisa ser https://<host em minúsculas>, sem caminho, barra final nem query. Com Email__Provider = \"Brevo\" ela é obrigatória: preencha-a ou defina o dominio_proprio de cada ambiente."
  }
  # Issue #350: em producao, Anthropic só liga por ambientes.producao.ai_provider. O valor de variaveis_web segue o
  # arquivo de um ambiente para o outro e ligaria a IA paga em produção sem querer.
  validation {
    condition = var.variaveis_web.Ai__Provider != "Anthropic" || alltrue([
    for nome, a in var.ambientes : nome != "producao" || (a.ai_provider != null && a.ai_provider != "")])
    error_message = "Em producao, ligue Anthropic por ambientes.producao.ai_provider, não por variaveis_web.Ai__Provider."
  }
  validation {
    condition = alltrue([for a in var.ambientes : coalesce(a.ai_provider, var.variaveis_web.Ai__Provider, "Off") != "Anthropic"]) || (
    can(regex("^[A-Za-z0-9][A-Za-z0-9._-]*$", var.variaveis_web.Ai__Model)) && !can(regex("latest", lower(var.variaveis_web.Ai__Model))))
    error_message = "Anthropic (em ambientes.<nome>.ai_provider ou variaveis_web.Ai__Provider) exige Ai__Model com o identificador exato do modelo, sem apelido \"latest\"."
  }
  # Faixa [mínimo, máximo] de cada inteiro. O `regex` só casa inteiro sem sinal; o que não casa cai no `false` do `try`.
  validation {
    condition = alltrue([
      for nome, faixa in {
        Email__DailyLimit      = [0, 100000]
        Ai__TimeoutSeconds     = [5, 300]
        Ai__DailyQuotaPerAdmin = [1, 10000]
        Ai__DailyGlobalLimit   = [1, 100000]
        } : var.variaveis_web[nome] == "" || try(
        tonumber(regex("^[0-9]{1,6}$", var.variaveis_web[nome])) >= faixa[0] && tonumber(var.variaveis_web[nome]) <= faixa[1],
      false)
    ])
    error_message = "Use inteiros sem sinal: Email__DailyLimit de 0 a 100000 (0 = sem teto), Ai__TimeoutSeconds de 5 a 300, Ai__DailyQuotaPerAdmin de 1 a 10000 e Ai__DailyGlobalLimit de 1 a 100000. Vazio = não enviada (vale o padrão da aplicação)."
  }
}

variable "brevo_api_key" {
  description = "Brevo__ApiKey: chave de API da Brevo (ADR-0003). Obrigatória com Email__Provider = \"Brevo\" e só enviada com ele."
  type        = string
  sensitive   = true
  default     = ""
  nullable    = false

  validation {
    condition     = var.variaveis_web.Email__Provider != "Brevo" || var.brevo_api_key != ""
    error_message = "Email__Provider = \"Brevo\" exige TF_VAR_brevo_api_key."
  }
  validation {
    condition     = can(regex("^[!-~]*$", var.brevo_api_key))
    error_message = "brevo_api_key vai em cabeçalho HTTP: não pode ter espaço, quebra de linha nem caractere fora do ASCII visível."
  }
}

variable "brevo_webhook_secret" {
  description = "Brevo__WebhookSecret: valor do cabeçalho X-Helinho-Webhook-Secret do webhook da Brevo (ADR-0003 §12). Vazio = não enviada, e o webhook fica desligado na aplicação."
  type        = string
  sensitive   = true
  default     = ""
  nullable    = false

  validation {
    condition     = var.brevo_webhook_secret == "" || can(regex("^[!-~]{32,}$", var.brevo_webhook_secret))
    error_message = "brevo_webhook_secret, quando preenchido, precisa de 32 ou mais caracteres ASCII visíveis, sem espaço."
  }
}

variable "ai_api_key" {
  description = "Ai__ApiKey: chave de API da Anthropic (ADR-0004). Obrigatória com provedor efetivo Anthropic; só é enviada ao ambiente com esse provedor."
  type        = string
  sensitive   = true
  default     = ""
  nullable    = false

  validation {
    condition     = alltrue([for a in var.ambientes : coalesce(a.ai_provider, var.variaveis_web.Ai__Provider, "Off") != "Anthropic"]) || var.ai_api_key != ""
    error_message = "Anthropic (em ambientes.<nome>.ai_provider ou variaveis_web.Ai__Provider) exige TF_VAR_ai_api_key."
  }
  validation {
    condition     = can(regex("^[!-~]*$", var.ai_api_key))
    error_message = "ai_api_key vai em cabeçalho HTTP: não pode ter espaço, quebra de linha nem caractere fora do ASCII visível."
  }
}
