# Estado remoto (ADR-0008): um bucket S3-compatível da Railway por ambiente, cada um com credencial própria.
# Configuração parcial: bucket, endpoint e estilo de URL vêm de estado/<ambiente>.s3.tfbackend (fora do git)
#   terraform init -backend-config=estado/homologacao.s3.tfbackend
# A credencial do bucket vem só de AWS_ACCESS_KEY_ID e AWS_SECRET_ACCESS_KEY, no shell do Terraform; nunca em arquivo.
# O CI roda `init -backend=false`, que ignora este bloco e não precisa de credencial.
terraform {
  backend "s3" {
    key          = "infra/railway/terraform.tfstate"
    region       = "auto" # o bucket da Railway não tem região da AWS
    use_lockfile = true   # lock por arquivo `.tflock` com escrita condicional, sem DynamoDB

    # O endpoint não é da AWS: sem STS, IAM nem metadados de EC2.
    skip_credentials_validation = true
    skip_region_validation      = true
    skip_requesting_account_id  = true
    skip_metadata_api_check     = true
    skip_s3_checksum            = true
  }
}
