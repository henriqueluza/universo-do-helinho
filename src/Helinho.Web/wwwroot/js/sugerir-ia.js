'use strict';
// "Sugerir com IA" no criador (ADR-0004 §15, #341): com JavaScript, o POST pede JSON e preenche os campos sem
// recarregar a página. Sem JavaScript, ou se a resposta falhar, o envio normal do formulário continua valendo
// (o painel.js cuida do retorno enquanto espera). Nada é salvo aqui. Texto sempre por textContent/value.
(() => {
  const form = document.querySelector('[data-maker] form');
  const resultado = document.getElementById('ia-resultado');
  const status = document.querySelector('[data-sugerir-aviso]');
  if (!form || !resultado || !form.querySelector('[data-sugerir]')) return;
  let envioNormal = false;

  const nota = (texto, aviso) => {
    resultado.replaceChildren();
    const caixa = document.createElement('div');
    caixa.className = aviso ? 'note' : 'note ai';
    const span = document.createElement('span');
    span.textContent = texto;
    caixa.append(span);
    resultado.append(caixa);
    return span;
  };
  const preencher = (d) => {
    const campo = (id, v) => {
      const el = document.getElementById(id);
      if (!el) return;
      el.value = v ?? '';
      el.classList.add('ai-filled');
      el.dispatchEvent(new Event('input', { bubbles: true }));
    };
    campo('Input_Statement', d.statement);
    campo('Input_Explanation', d.explanation);
    ['A', 'B', 'C', 'D'].forEach((letra, i) => campo(`Input_Option${letra}`, d.options[i]));
    const radios = form.querySelectorAll('input[name="Input.Correct"]');
    radios.forEach((r, i) => { r.checked = i === d.correct; });
    radios[d.correct]?.dispatchEvent(new Event('change', { bubbles: true }));
  };
  const ocultoDoPedido = (id) => {
    let oculto = form.querySelector('input[name="AiJobId"]');
    if (!oculto) {
      oculto = document.createElement('input');
      oculto.type = 'hidden';
      oculto.name = 'AiJobId';
      form.prepend(oculto);
    }
    oculto.value = id ?? '';
  };

  // Devolve false quando não houve resposta útil (rede, 4xx/5xx, JSON inválido): quem chamou cai no envio normal.
  const pedir = async (botao, substituir) => {
    const dados = new FormData(form);
    if (substituir) dados.set('Substituir', 'true');
    try {
      const r = await fetch(botao.getAttribute('formaction') ?? form.action, {
        method: 'POST', body: dados, credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
      });
      if (!r.ok) return false;
      const d = await r.json();
      if (d.state === 'Filled' && d.draft) {
        preencher(d.draft);
        ocultoDoPedido(d.aiJobId);
        nota('Sugerida pela IA · confira antes de salvar. Os campos foram preenchidos; nada foi salvo ainda.', false);
      } else if (d.state === 'Confirm') {
        const span = nota('Você já escreveu neste formulário. A sugestão da IA vai trocar o que está nos campos. ', false);
        const trocar = document.createElement('button');
        trocar.type = 'button';
        trocar.className = 'btn btn-ai btn-sm';
        trocar.textContent = 'Trocar pela sugestão';
        trocar.addEventListener('click', () => executar(trocar, botao, true));
        span.append(trocar);
      } else {
        nota(d.message ?? d.errors?.[0] ?? 'Não foi possível pedir a sugestão agora. Tente mais tarde.', true);
      }
      // Só #ia-resultado anuncia o resultado (role="status"); o aviso de "sugerindo" é limpo para não duplicar.
      if (status) status.textContent = '';
      // No Confirm o foco vai para o botão "Trocar pela sugestão"; nos outros, para o resultado (tabindex para poder receber foco).
      if (d.state === 'Confirm') resultado.querySelector('button')?.focus();
      else { resultado.tabIndex = -1; resultado.focus(); }
      return true;
    } catch (_) {
      return false;
    }
  };

  const executar = async (ocupado, botaoDoPedido, substituir) => {
    if (ocupado.getAttribute('aria-busy') === 'true') return;
    const rotulo = ocupado.querySelector('[data-sugerir-rotulo]');
    const original = rotulo?.textContent ?? ocupado.textContent;
    ocupado.setAttribute('aria-busy', 'true');
    if (rotulo) rotulo.textContent = 'Sugerindo…'; else ocupado.textContent = 'Sugerindo…';
    if (status) status.textContent = 'Pedindo a sugestão à IA. Pode levar alguns segundos.';
    const ok = await pedir(botaoDoPedido, substituir);
    ocupado.removeAttribute('aria-busy');
    if (rotulo) rotulo.textContent = original; else ocupado.textContent = original;
    if (!ok) {
      envioNormal = true;
      form.requestSubmit(botaoDoPedido);
    }
  };

  // Em captura, antes do painel.js: com JS a página não recarrega.
  form.addEventListener('submit', (e) => {
    const botao = e.submitter;
    if (envioNormal || !botao || !botao.hasAttribute('data-sugerir')) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    executar(botao, botao, botao.name === 'Substituir');
  }, true);
})();
