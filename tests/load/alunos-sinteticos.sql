-- Alunos sintéticos para o teste de carga (Issue #473). Só para o banco descartável de tests/load/compose.yaml.
-- Clona os alunos aprovados do seed (aluno01..aluno10, todos fictícios), em rodízio: mesma unidade, mesma faixa
-- etária e o mesmo hash de senha do seed (HELINHO_SEED_STUDENT_PASSWORD). Logins carga0001..cargaNNNN.
-- Uso: psql -v alunos=500 -f alunos-sinteticos.sql
\set ON_ERROR_STOP on

BEGIN;

CREATE TEMP TABLE modelo ON COMMIT DROP AS
SELECT row_number() OVER (ORDER BY s."Enrollment") - 1 AS ordem, s.*, u."PasswordHash"
FROM "Students" s
JOIN "AspNetUsers" u ON u."Id" = s."UserId"
WHERE s."GuardianApproved" AND s."Enrollment" < '9000000';

DO $$
BEGIN
  IF (SELECT count(*) FROM modelo) = 0 THEN
    RAISE EXCEPTION 'Seed sintético ausente: rode o migrate com Seed__Enabled=true antes.';
  END IF;
END $$;

CREATE TEMP TABLE novos ON COMMIT DROP AS
SELECT n,
       lpad(n::text, 4, '0') AS nnnn,
       gen_random_uuid() AS user_id,
       gen_random_uuid() AS student_id,
       m.*
FROM generate_series(1, :alunos) AS n
JOIN modelo m ON m.ordem = n % (SELECT count(*) FROM modelo);

INSERT INTO "AspNetUsers" ("Id", "UnitId", "UserName", "NormalizedUserName", "Email", "NormalizedEmail",
  "EmailConfirmed", "PasswordHash", "SecurityStamp", "ConcurrencyStamp", "PhoneNumberConfirmed",
  "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
SELECT user_id, "UnitId", 'carga' || nnnn, upper('carga' || nnnn), 'carga' || nnnn || '@helinho.example',
  upper('carga' || nnnn || '@helinho.example'), true, "PasswordHash", replace(gen_random_uuid()::text, '-', ''),
  replace(gen_random_uuid()::text, '-', ''), false, false, true, 0
FROM novos;

INSERT INTO "AspNetUserRoles" ("UserId", "RoleId")
SELECT user_id, (SELECT "Id" FROM "AspNetRoles" WHERE "Name" = 'Student') FROM novos;

INSERT INTO "Students" ("Id", "UserId", "UnitId", "Enrollment", "FullName", "Address", "BirthDate",
  "GuardianName", "ClassName", "GuardianApproved", "Avatar", "Xp", "GuardianEmail", "GuardianApprovedAt")
SELECT student_id, user_id, "UnitId", (9000000 + n)::text, 'Aluno de Carga ' || nnnn, 'Rua Inexistente, Bairro Fictício',
  "BirthDate", 'Responsável Fictício ' || nnnn, "ClassName", true, "Avatar", 0,
  'responsavel-carga' || nnnn || '@example.org', now()
FROM novos;

COMMIT;

SELECT count(*) AS alunos_de_carga FROM "Students" WHERE "Enrollment" >= '9000000';
