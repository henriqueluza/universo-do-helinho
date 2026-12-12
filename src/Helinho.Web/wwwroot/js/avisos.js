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
})();
