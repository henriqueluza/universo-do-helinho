// Roteiro de carga do jogo (Issue #473, ADR-0011 §7). k6 2.4.0, imagem fixada em tests/load/compose.yaml.
// Cada VU é um aluno sintético (carga0001..cargaNNNN, de alunos-sinteticos.sql) jogando como o app Unity:
// login, Home, quiz (pergunta e resposta), Perfil e registro do token de push. Só local: BASE_URL aponta para a
// pilha de tests/load/compose.yaml. Contra homologação, só o Henrique, pelo passo a passo do relatório.
import http from 'k6/http';
import exec from 'k6/execution';
import { check, sleep } from 'k6';

const BASE = __ENV.BASE_URL || 'http://web:8080/api';
const ALUNOS = Number(__ENV.ALUNOS || 500);
const SENHA = __ENV.SENHA_ALUNO;
const CENARIO = __ENV.CENARIO || 'pico';
const HOST = BASE.replace(/^https?:\/\//, '').split(/[/:]/)[0];
const LOCAL = ['web', 'localhost', '127.0.0.1'].includes(HOST);
// Contas fixas (só para a repetição na homologação, com os alunos do seed): USUARIOS=aluno01,aluno02,...
const USUARIOS = (__ENV.USUARIOS || '').split(',').filter((u) => u);
const TIPOS = ['ambiental', 'conhecimento', 'esportivo', 'cultural', 'diversidade'];

// pico: todos os alunos entram no primeiro minuto do evento e jogam por 5 minutos.
// login: todos tocam "Entrar" no mesmo instante (pior caso do login, que é o passo mais caro: PBKDF2).
const CENARIOS = {
  pico: {
    executor: 'ramping-vus',
    startVUs: 0,
    stages: [
      { duration: '1m', target: ALUNOS },
      { duration: '5m', target: ALUNOS },
      { duration: '30s', target: 0 },
    ],
    gracefulRampDown: '30s',
  },
  login: { executor: 'per-vu-iterations', vus: ALUNOS, iterations: 1, maxDuration: '3m' },
};

const ROTAS = ['POST /login', 'GET /profile', 'GET /live-event', 'GET /quizzes/progress', 'GET /quests/daily',
  'POST /devices/push-token', 'GET /quiz/random', 'POST /quiz/{id}/answer', 'GET /user/stats', 'GET /user/badges',
  'GET /user/inventory'];

// Metas propostas no relatório (docs/operations/teste-de-carga.md). Os limiares por rota existem também para o
// resumo trazer p50/p95/p99 de cada uma.
const thresholds = { http_req_failed: ['rate<0.01'], checks: ['rate>0.99'] };
for (const rota of ROTAS) {
  thresholds[`http_req_duration{name:${rota}}`] = [rota === 'POST /login' ? 'p(95)<1500' : 'p(95)<500'];
}

export const options = {
  scenarios: { [CENARIO]: CENARIOS[CENARIO] },
  thresholds,
  summaryTrendStats: ['avg', 'min', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
  setupTimeout: '30s',
};

export function setup() {
  if (!SENHA) {
    throw new Error('Defina SENHA_ALUNO (rode pelo tests/load/rodar.sh).');
  }
  // Trava: fora da pilha local, só com ALVO_REMOTO igual ao host, posto pelo Henrique, e nunca produção.
  if (!LOCAL && (__ENV.ALVO_REMOTO !== HOST || HOST.includes('producao'))) {
    throw new Error(`Alvo ${HOST} não é local. Só o Henrique repete na homologação (ALVO_REMOTO=${HOST}).`);
  }
}

let token = null; // estado por VU: o app guarda o token só em memória (rotas-api.md §3.1)

function cabecalhos(id) {
  // Só na pilha local, como a borda da Railway: IP do aparelho em X-Real-IP (um por aluno) e TLS terminado no proxy.
  const h = LOCAL
    ? { 'X-Real-IP': `10.${(id >> 16) & 255}.${(id >> 8) & 255}.${id & 255}`, 'X-Forwarded-Proto': 'https' }
    : {};
  h['Content-Type'] = 'application/json';
  if (token) {
    h.Authorization = `Bearer ${token}`;
  }
  return h;
}

function chamar(metodo, caminho, nome, corpo, esperado) {
  const id = exec.vu.idInTest;
  const params = { headers: cabecalhos(id), tags: { name: nome } };
  const res = metodo === 'GET'
    ? http.get(`${BASE}${caminho}`, params)
    : http.post(`${BASE}${caminho}`, corpo === undefined ? null : JSON.stringify(corpo), params);
  check(res, { [`${nome} ${esperado}`]: (r) => r.status === esperado });
  if (res.status === 401 && nome !== 'POST /login') {
    token = null; // token vencido ou revogado: o app volta ao login
  }
  return res;
}

function pausa(min, max) {
  sleep(min + Math.random() * (max - min));
}

function entrar() {
  const id = exec.vu.idInTest;
  const usuario = USUARIOS.length
    ? USUARIOS[(id - 1) % USUARIOS.length]
    : `carga${String(((id - 1) % ALUNOS) + 1).padStart(4, '0')}`;
  const res = chamar('POST', '/login', 'POST /login', { username: usuario, password: SENHA }, 200);
  token = res.status === 200 ? res.json('token') : null;
  if (!token) {
    return false;
  }

  // Home: perfil, faixa do evento, progresso dos quizzes e missões.
  chamar('GET', '/profile', 'GET /profile', undefined, 200);
  chamar('GET', '/live-event', 'GET /live-event', undefined, 200);
  chamar('GET', '/quizzes/progress', 'GET /quizzes/progress', undefined, 200);
  chamar('GET', '/quests/daily', 'GET /quests/daily', undefined, 200);
  // P24: o jogo registra o token do Firebase depois de todo login (token sintético, do tamanho de um token FCM).
  const fcm = `carga-${id}-${'x'.repeat(150)}`;
  chamar('POST', '/devices/push-token', 'POST /devices/push-token', { token: fcm, platform: 'android' }, 204);
  return true;
}

function rodadaDeQuiz() {
  const tipo = TIPOS[Math.floor(Math.random() * TIPOS.length)];
  for (let i = 0; i < 3 && token; i++) {
    const pergunta = chamar('GET', `/quiz/random?quiz_type=${tipo}`, 'GET /quiz/random', undefined, 200);
    if (pergunta.status !== 200) {
      return;
    }
    const opcoes = pergunta.json('options') || [];
    pausa(3, 10); // a criança lê e escolhe (time_limit de 30 s)
    const escolha = opcoes.length ? opcoes[Math.floor(Math.random() * opcoes.length)].id : '';
    const resposta = chamar('POST', `/quiz/${pergunta.json('question_id')}/answer`, 'POST /quiz/{id}/answer',
      { option_id: escolha }, 200);
    pausa(2, 4); // tela de feedback
    if (resposta.status !== 200 || !resposta.json('has_next')) {
      return;
    }
  }
}

function perfil() {
  chamar('GET', '/profile', 'GET /profile', undefined, 200);
  chamar('GET', '/user/stats', 'GET /user/stats', undefined, 200);
  chamar('GET', '/user/badges?page=1', 'GET /user/badges', undefined, 200);
  chamar('GET', '/user/inventory', 'GET /user/inventory', undefined, 200);
}

export default function () {
  if (CENARIO === 'login') {
    entrar();
    return;
  }

  if (!token && !entrar()) {
    pausa(5, 10); // falha de login: o app mostra o aviso e a criança tenta de novo
    return;
  }

  pausa(1, 3);
  rodadaDeQuiz();
  if (Math.random() < 0.3) {
    pausa(1, 3);
    perfil();
  }
  pausa(1, 3);
  chamar('GET', '/quizzes/progress', 'GET /quizzes/progress', undefined, 200); // de volta ao mapa
}
