#!/usr/bin/env bash
# Teste de carga local (Issue #473): sobe tests/load/compose.yaml com os limites do ADR-0011 §7, roda o roteiro k6
# e amostra CPU e memória do web e do banco a cada ~2 s. Tudo descartável: a pilha é derrubada no fim.
# Uso: tests/load/rodar.sh [pico|login] [alunos]     (padrão: pico 500)
# Limites: CARGA_WEB_CPUS=2 CARGA_DB_CPUS=2 tests/load/rodar.sh (padrão 1 vCPU / 1g, os do ADR-0011 §7).
# Saída: tests/load/resultados/<data>-<cenário>-<alunos>/ (resumo-k6.json, k6.log, recursos.csv, consultas.txt, web.log).
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")"

cenario="${1:-pico}"
alunos="${2:-500}"
[[ "$cenario" =~ ^(pico|login)$ ]] || { echo "ERRO: cenário deve ser pico ou login" >&2; exit 2; }
[[ "$alunos" =~ ^[0-9]+$ && "$alunos" -ge 1 && "$alunos" -le 5000 ]] || { echo "ERRO: alunos entre 1 e 5000" >&2; exit 2; }
docker info >/dev/null 2>&1 || { echo "ERRO: o Docker não responde" >&2; exit 1; }

saida="$PWD/resultados/$(date -u +%Y%m%dT%H%M%SZ)-$cenario-$alunos"
mkdir -p "$saida"; git rev-parse HEAD >"$saida/commit.txt" 2>/dev/null || true

# Senhas descartáveis, geradas a cada execução e guardadas só num arquivo temporário (0600) fora do repositório.
rand() { LC_ALL=C tr -dc 'A-Za-z0-9' </dev/urandom | head -c "$1" || true; }
segredos="$(mktemp)"
chmod 600 "$segredos"
{
  echo "CARGA_DB_PASSWORD=$(rand 24)"
  echo "CARGA_SEED_PASSWORD=$(rand 20)Aa1"
  echo "CARGA_STUDENT_PASSWORD=$(rand 20)Bb2"
  echo "CARGA_ALUNOS=$alunos"
  echo "CARGA_CENARIO=$cenario"
  echo "CARGA_SAIDA=$saida"
  for v in CARGA_WEB_CPUS CARGA_DB_CPUS CARGA_WEB_MEM CARGA_DB_MEM; do
    [[ -n "${!v:-}" ]] && echo "$v=${!v}"
  done
} >"$segredos"
dc() { docker compose --env-file "$segredos" "$@"; }

amostrador=""
encerrar() {
  [[ -n "$amostrador" ]] && kill "$amostrador" 2>/dev/null || true
  dc exec -T db psql -U helinho -d helinho -c "SELECT calls, round(total_exec_time) AS total_ms,
    round(mean_exec_time::numeric, 2) AS media_ms, left(regexp_replace(query, '\\s+', ' ', 'g'), 160) AS consulta
    FROM pg_stat_statements ORDER BY total_exec_time DESC LIMIT 15" >"$saida/consultas.txt" 2>&1 || true
  dc logs --no-color web >"$saida/web.log" 2>&1 || true
  dc --profile carga down -v --remove-orphans >/dev/null 2>&1 || true
  rm -f "$segredos"
}
trap encerrar EXIT

echo "==> Subindo banco, migração, seed e $alunos alunos sintéticos (web ${CARGA_WEB_CPUS:-1.0} vCPU / ${CARGA_WEB_MEM:-1g}, banco ${CARGA_DB_CPUS:-1.0} vCPU / ${CARGA_DB_MEM:-1g})..."
dc up -d --build web

for _ in $(seq 1 60); do
  curl -fsS -o /dev/null http://127.0.0.1:18080/health/ready && break
  sleep 2
done
curl -fsS -o /dev/null http://127.0.0.1:18080/health/ready || { echo "ERRO: o web não ficou pronto" >&2; exit 1; }

# Aquecimento (JIT e pool de conexões), fora da medição: 10 logins e a Home, como depois de um deploy já testado.
# O código 99 (meta de latência estourada no frio) é esperado; o que importa é todo login e toda tela responderem.
dc --profile carga run --rm -e ALUNOS=10 -e CENARIO=login k6 >"$saida/aquecimento.log" 2>&1 || true
grep -q "checks_succeeded.*100.00%" "$saida/aquecimento.log" || { echo "ERRO: aquecimento falhou, veja $saida/aquecimento.log" >&2; exit 1; }
dc exec -T db psql -U helinho -d helinho -qc "CREATE EXTENSION IF NOT EXISTS pg_stat_statements; SELECT pg_stat_statements_reset()" >/dev/null

web_id="$(dc ps -q web)"
db_id="$(dc ps -q db)"
echo "momento,servico,cpu_pct,memoria" >"$saida/recursos.csv"
(
  while true; do
    agora="$(date -u +%H:%M:%S)"
    docker stats --no-stream --format '{{.Name}},{{.CPUPerc}},{{.MemUsage}}' "$web_id" "$db_id" \
      | sed -e "s/^helinho-carga-//" -e "s/-1,/,/" -e "s/^/$agora,/" >>"$saida/recursos.csv" || true
  done
) &
amostrador=$!

echo "==> Rodando o cenário '$cenario'..."
set +e
dc --profile carga run --rm k6 >"$saida/k6.log" 2>&1
resultado=$?
set -e
tail -n 80 "$saida/k6.log"

echo
echo "==> Pico de recursos (docker stats; 100% = 1 vCPU; limites: web ${CARGA_WEB_CPUS:-1.0} vCPU / ${CARGA_WEB_MEM:-1g}, banco ${CARGA_DB_CPUS:-1.0} vCPU / ${CARGA_DB_MEM:-1g}):"
awk -F, 'NR > 1 {
    gsub(/%/, "", $3); split($4, m, " / "); v = m[1]; f = 1
    if (v ~ /GiB/) f = 1024; else if (v ~ /KiB/) f = 1 / 1024
    gsub(/[A-Za-z]/, "", v); v = v * f
    n[$2]++; s[$2] += $3; if ($3 > c[$2]) c[$2] = $3; if (v > mm[$2]) mm[$2] = v; ms[$2] += v
  }
  END { for (k in n) printf "  %-4s CPU média %5.1f%%  pico %5.1f%%   memória média %6.1f MiB  pico %6.1f MiB  (%d amostras)\n", k, s[k]/n[k], c[k], ms[k]/n[k], mm[k], n[k] }' \
  "$saida/recursos.csv" | tee "$saida/recursos-resumo.txt"

echo
echo "Resultados em $saida (k6 terminou com código $resultado)."
exit "$resultado"
