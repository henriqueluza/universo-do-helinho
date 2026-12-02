'use strict';
// Acompanhamento do pedido de IA (ADR-0004 §15): consulta ?handler=Status a cada 2 s, alongando até 5 s,
// por no máximo 2 minutos contados do pedido. Em estado final, recarrega a página. Sem WebSocket, sem SSE.
// Depois do prazo (ou se a consulta falhar), para e fica o link "Atualizar" que o servidor já entrega.
(() => {
  const alvo = document.getElementById('ia-gerando');
  if (!alvo || !alvo.dataset.statusUrl) return;
  const fim = Date.now() + Number(alvo.dataset.pollLeft || 0) * 1000;
  let espera = 2000;

  const consultar = async () => {
    if (Date.now() >= fim) return;
    try {
      const r = await fetch(alvo.dataset.statusUrl, { headers: { Accept: 'application/json' }, credentials: 'same-origin', cache: 'no-store' });
      if (!r.ok) return;
      const dados = await r.json();
      if (dados.final) { location.reload(); return; }
    } catch (_) { return; }
    espera = Math.min(espera + 1000, 5000);
    setTimeout(consultar, espera);
  };
  setTimeout(consultar, espera);
})();
