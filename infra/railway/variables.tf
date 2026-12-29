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
    # Provedor de push deste ambiente (Off, Fake ou Fcm); vence variaveis_web.Push__Provider (ADR-0010 §9).
    push_provider = optional(string)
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
  validation {
    condition     = alltrue([for a in var.ambientes : contains(["Off", "Fake", "Fcm"], coalesce(a.push_provider, "Off"))])
    error_message = "ambientes.<nome>.push_provider aceita Off, Fake ou Fcm."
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
  description = "Imagem Postgres 17 da Railway (postgres-ssl, a que liga o PITR; ADR-0011 §5.2), pela tag da versão maior e sem digest: a Railway recusa o PITR com a imagem fixada por digest (#527)."
  type        = string
  default     = "ghcr.io/railwayapp-templates/postgres-ssl:17"
  nullable    = false

  validation {
    condition     = var.postgres_imagem == "ghcr.io/railwayapp-templates/postgres-ssl:17"
    error_message = "Use ghcr.io/railwayapp-templates/postgres-ssl:17, sem digest e sem versão menor: a Railway só liga o PITR com a tag da versão maior (ADR-0011 §5.2, #527)."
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
    # Push (ADR-0010 §9). ambientes.<nome>.push_provider vence; omitido ou vazio: Fake em homologacao, Off em producao.
    Push__Provider       = optional(string)
    Push__Fcm__ProjectId = optional(string, "")
    # Avisos manuais por unidade por dia (ADR-0010 §6). Vazio: o padrão da aplicação (2). Só a homologação muda, para teste.
    Push__NoticeDailyLimit = optional(string, "")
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
  validation {
    condition     = contains(["Off", "Fake", "Fcm"], coalesce(var.variaveis_web.Push__Provider, "Off"))
    error_message = "Push__Provider aceita Off, Fake ou Fcm."
  }
  validation {
    condition     = var.variaveis_web.Push__NoticeDailyLimit == "" || can(regex("^([1-9][0-9]?|100)$", var.variaveis_web.Push__NoticeDailyLimit))
    error_message = "Push__NoticeDailyLimit é um inteiro de 1 a 100 (vazio: o padrão da aplicação, 2)."
  }
  validation {
    condition     = var.variaveis_web.Push__NoticeDailyLimit == "" || !contains(keys(var.ambientes), "producao")
    error_message = "Push__NoticeDailyLimit só muda na homologacao: em producao vale o limite da regra (ADR-0010 §6)."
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
  # ADR-0010 §9 e §11: o mesmo desenho da IA. Fcm exige o id do projeto Firebase e, em producao, só liga pelo ambiente.
  validation {
    condition     = var.variaveis_web.Push__Fcm__ProjectId == "" || can(regex("^[a-z][a-z0-9-]{4,28}[a-z0-9]$", var.variaveis_web.Push__Fcm__ProjectId))
    error_message = "Push__Fcm__ProjectId é o id do projeto Firebase: 6 a 30 caracteres, minúsculas, dígitos e hífen, começando por letra e sem hífen no fim."
  }
  validation {
    condition = alltrue([for a in var.ambientes : coalesce(a.push_provider, var.variaveis_web.Push__Provider, "Off") != "Fcm"]) || (
    var.variaveis_web.Push__Fcm__ProjectId != "")
    error_message = "Fcm (em ambientes.<nome>.push_provider ou variaveis_web.Push__Provider) exige Push__Fcm__ProjectId."
  }
  validation {
    condition = var.variaveis_web.Push__Provider != "Fcm" || alltrue([
    for nome, a in var.ambientes : nome != "producao" || (a.push_provider != null && a.push_provider != "")])
    error_message = "Em producao, ligue Fcm por ambientes.producao.push_provider, não por variaveis_web.Push__Provider."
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

variable "fcm_service_account_json" {
  description = "Push__Fcm__ServiceAccountJson: JSON inteiro da chave da conta de serviço do Firebase, numa linha (ADR-0010 §9). Obrigatório com provedor de push efetivo Fcm; só é enviado ao ambiente com esse provedor."
  type        = string
  sensitive   = true
  default     = ""
  nullable    = false

  validation {
    condition     = alltrue([for a in var.ambientes : coalesce(a.push_provider, var.variaveis_web.Push__Provider, "Off") != "Fcm"]) || var.fcm_service_account_json != ""
    error_message = "Fcm (em ambientes.<nome>.push_provider ou variaveis_web.Push__Provider) exige TF_VAR_fcm_service_account_json."
  }
  # Só a forma: o valor nunca aparece na mensagem. A aplicação refaz a conferência na subida (ValidateOnStart).
  validation {
    condition = var.fcm_service_account_json == "" || (can(jsondecode(var.fcm_service_account_json)) && alltrue([
      try(jsondecode(var.fcm_service_account_json).type == "service_account", false),
      try(length(jsondecode(var.fcm_service_account_json).client_email) > 0, false),
      try(length(jsondecode(var.fcm_service_account_json).private_key) > 0, false),
    ]))
    error_message = "fcm_service_account_json precisa ser o JSON da chave de uma conta de serviço: objeto com \"type\": \"service_account\", client_email e private_key."
  }
}

# ADR-0011 §5.6 (H11): um certificado por ambiente, para quem acessa um projeto não decifrar as chaves do outro.
variable "data_protection_certificados" {
  description = "Certificado X.509 que cifra em repouso as chaves do Data Protection, por ambiente: PFX em base64 numa linha e senha. Só o do ambiente desta execução é enviado (DataProtection__Certificate*); anterior_* vira DataProtection__PreviousCertificate* na rotação e só decifra. Obrigatório em producao."
  type = map(object({
    pfx_base64          = string
    senha               = string
    anterior_pfx_base64 = optional(string, "")
    anterior_senha      = optional(string, "")
  }))
  sensitive = true
  default   = {}
  nullable  = false

  validation {
    condition     = alltrue([for nome in keys(var.data_protection_certificados) : contains(["homologacao", "producao"], nome)])
    error_message = "data_protection_certificados aceita só as chaves homologacao e producao."
  }
  validation {
    condition     = !contains(keys(var.ambientes), "producao") || contains(keys(var.data_protection_certificados), "producao")
    error_message = "producao exige data_protection_certificados.producao: sem o certificado a aplicação não sobe em Production (ADR-0011 §5.6)."
  }
  # Só a forma: o valor nunca aparece na mensagem. A aplicação abre o PFX e confere chave privada e RSA na subida.
  validation {
    condition = alltrue([for c in var.data_protection_certificados : c.pfx_base64 != "" && c.anterior_pfx_base64 != c.pfx_base64 && alltrue([
      for pfx in compact([c.pfx_base64, c.anterior_pfx_base64]) : length(pfx) % 4 == 0 && can(regex("^[A-Za-z0-9+/]+={0,2}$", pfx))
    ])])
    error_message = "pfx_base64 (obrigatório) e anterior_pfx_base64 (se preenchido, diferente do atual) são o PFX em base64 padrão numa linha: base64 < arquivo.pfx | tr -d '\\n'."
  }
  validation {
    condition = alltrue([for c in var.data_protection_certificados :
    c.senha != "" && (c.anterior_pfx_base64 == "") == (c.anterior_senha == "") && !can(regex("[\\r\\n]", "${c.senha}${c.anterior_senha}"))])
    error_message = "senha é obrigatória e sem quebra de linha; anterior_senha vem junto com anterior_pfx_base64, e só com ele."
  }
}
