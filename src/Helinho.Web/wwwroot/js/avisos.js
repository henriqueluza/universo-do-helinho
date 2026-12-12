// Tela /Avisos: a prévia do celular acompanha o formulário. O servidor já entrega a prévia e o número de alunos ao enviar;
// aqui só acompanha a digitação e a escolha da unidade. Texto sempre por textContent.
(() => {
  const raiz = document.querySelector('[data-notice]');
  if (!raiz) return;
  const campo = raiz.querySelector('[data-body]');
  const previa = raiz.querySelector('[data-preview]');
  const contador = raiz.querySelector('[data-chars]');
  const unidade = raiz.querySelector('[data-unit]');
  const titulo = raiz.querySelector('[data-title]');
  const numero = raiz.querySelector('b[data-recipients]');
  const rotulo = raiz.querySelector('[data-recipients-label]');
  // O envio manda \r\n, mas o recado não aceita quebra de linha: o servidor recusa. Aqui só conta.
  const atualizarTexto = () => {
    const texto = campo.value.trim();
    previa.textContent = texto || previa.dataset.empty;
    previa.classList.toggle('is-empty', !texto);
    contador.textContent = `${campo.value.length}/${campo.maxLength}`;
    contador.hidden = false;
  };
  const atualizarAlcance = () => {
    if (!unidade) return;
    const opcao = unidade.selectedOptions[0];
    const alunos = Number(opcao.dataset.recipients);
    titulo.textContent = unidade.value === '' ? titulo.dataset.all : titulo.dataset.one;
    numero.textContent = new Intl.NumberFormat('pt-BR').format(alunos);
    rotulo.textContent = alunos === 1 ? 'aluno recebe' : 'alunos recebem';
  };
  campo.addEventListener('input', atualizarTexto);
  unidade?.addEventListener('change', atualizarAlcance);
  atualizarTexto();
  atualizarAlcance();
  // Um envio por vez (#516): o segundo clique criaria outro recado e gastaria o limite do dia. Padrão do "Sugerir com IA".
  const enviar = campo.form.querySelector('[data-enviar]');
  const rotuloEnviar = enviar.querySelector('[data-enviar-rotulo]');
  const textoEnviar = rotuloEnviar.textContent;
  campo.form.addEventListener('submit', (e) => {
    if (enviar.getAttribute('aria-busy') === 'true') { e.preventDefault(); return; }
    enviar.setAttribute('aria-busy', 'true');
    enviar.setAttribute('aria-disabled', 'true');
    rotuloEnviar.textContent = 'Enviando…';
  });
  // Voltar pelo histórico (bfcache) traz a página como ficou: o botão volta a valer.
  addEventListener('pageshow', (e) => {
    if (!e.persisted) return;
    enviar.removeAttribute('aria-busy');
    enviar.removeAttribute('aria-disabled');
    rotuloEnviar.textContent = textoEnviar;
  });
})();
