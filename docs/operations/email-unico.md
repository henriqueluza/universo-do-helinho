# Runbook — e-mail único nas contas (migração `AddUniqueEmailIndex`)

**Para quem:** Henrique, antes do deploy que leva a migração `AddUniqueEmailIndex` a cada ambiente (homologação e produção). **Escrito em:** 01/12/2026 (Issue #274).
**Base:** ADR-0007 §4 (#274); `producao-deploy.md` ("Migração compatível").

## O que a migração faz

Troca o `EmailIndex` de `AspNetUsers.NormalizedEmail` por um índice **único** onde `NormalizedEmail` não é nulo. Conta sem e-mail continua aceita. A versão anterior do código funciona com o índice novo: ela já recusa e-mail repetido no cadastro de administrador (#184).

A troca roda numa transação só. **Se houver duas contas com o mesmo e-mail, a criação do índice falha, a transação volta e nada é apagado.** O pre-deploy `migrate` falha, o deploy não fica ativo e a versão anterior continua no ar com o índice antigo.

## 1. Antes do deploy: procurar duplicatas

No banco do ambiente (painel da Railway → Postgres do ambiente → **Data** → **Query**), rode:

```sql
SELECT "NormalizedEmail", COUNT(*) AS contas, STRING_AGG("UserName", ', ' ORDER BY "UserName") AS usuarios
  FROM "AspNetUsers"
 WHERE "NormalizedEmail" IS NOT NULL
 GROUP BY "NormalizedEmail"
HAVING COUNT(*) > 1;
```

- **Nenhuma linha:** pode publicar.
- **Alguma linha:** não publique. Siga o passo 2 para cada linha.

## 2. Se houver duplicata

Não apague conta para destravar a migração. Para cada e-mail repetido:

1. Veja as contas e os papéis:

   ```sql
   SELECT u."Id", u."UserName", u."Email", u."PasswordHash" IS NOT NULL AS tem_senha, r."Name" AS papel
     FROM "AspNetUsers" u
     LEFT JOIN "AspNetUserRoles" ur ON ur."UserId" = u."Id"
     LEFT JOIN "AspNetRoles" r ON r."Id" = ur."RoleId"
    WHERE u."NormalizedEmail" = '<E-MAIL EM MAIÚSCULAS>';
   ```

2. Decida qual conta fica com o e-mail (normalmente a que tem senha e está em uso).
3. Nas outras:
   - **Administrador convidado que nunca definiu senha** (`tem_senha` falso): use **Cancelar convite** na lista de **Administradores** do painel (apaga a conta; a ação só existe para conta sem senha).
   - **Conta com senha:** peça à unidade o e-mail correto e corrija só essa conta, trocando também o carimbo de segurança (derruba sessões e links antigos):

     ```sql
     UPDATE "AspNetUsers"
        SET "Email" = '<novo e-mail>', "NormalizedEmail" = UPPER('<novo e-mail>'),
            "SecurityStamp" = gen_random_uuid()::text, "ConcurrencyStamp" = gen_random_uuid()::text
      WHERE "Id" = '<Id da conta>';
     ```

     `UPPER` só bate com a normalização do Identity em endereço ASCII; com acento, normalize o endereço fora do banco.
4. Rode a consulta do passo 1 de novo até não voltar nenhuma linha, e então publique.

## 3. Depois do deploy

**✔ Confira:** a migração aparece aplicada e o índice é único:

```sql
SELECT "MigrationId" FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_AddUniqueEmailIndex';
SELECT indexdef FROM pg_indexes WHERE tablename = 'AspNetUsers' AND indexname = 'EmailIndex';
-- esperado: CREATE UNIQUE INDEX "EmailIndex" ... WHERE ("NormalizedEmail" IS NOT NULL)
```

Se o deploy falhou no `migrate` com `23505` (`could not create unique index "EmailIndex"`), houve duplicata: volte ao passo 1. Nada foi alterado no banco.
