(function () {
  var ta = document.getElementById('wikiBody');
  if (!ta) return;
  var prev = document.getElementById('wikiPreview'), menu = document.getElementById('slashMenu'), state = document.getElementById('draftState');
  var form = document.getElementById('wikiForm');
  var token = form.querySelector('input[name="__RequestVerificationToken"]');
  var key = 'wiki-draft:' + location.pathname + location.search;
  var timer = null;

  var cmds = [
    ['Título 1', '# '], ['Título 2', '## '], ['Título 3', '### '], ['Lista', '- '], ['Lista numerada', '1. '],
    ['Checklist', '- [ ] '], ['Citação', '> '], ['Divisor', '\n---\n'], ['Link', '[texto](https://)'],
    ['Tabela', '| Coluna A | Coluna B |\n|---|---|\n| valor | valor |'], ['Negrito', '**texto**'], ['Alerta', '> **Atenção:** ']
  ];

  var draft = localStorage.getItem(key);
  if (draft && draft !== ta.value && confirm('Existe um rascunho local não salvo deste artigo. Restaurar?')) ta.value = draft;

  function render() {
    var fd = new FormData(); fd.append('body', ta.value);
    if (token) fd.append('__RequestVerificationToken', token.value);
    fetch(form.action.replace(/Save.*$/, 'Preview'), { method: 'POST', body: fd, credentials: 'same-origin' })
      .then(function (r) { return r.text(); }).then(function (h) { prev.innerHTML = h; }).catch(function () { });
  }
  function schedule() {
    clearTimeout(timer);
    timer = setTimeout(function () {
      render(); localStorage.setItem(key, ta.value); state.textContent = 'Rascunho salvo ' + new Date().toLocaleTimeString('pt-BR');
    }, 600);
  }
  function lineStart() { var v = ta.value, p = ta.selectionStart; return v.lastIndexOf('\n', p - 1) + 1; }
  function hide() { menu.classList.add('d-none'); menu.textContent = ''; }
  function show(filter) {
    var items = cmds.filter(function (c) { return c[0].toLowerCase().indexOf(filter.toLowerCase()) >= 0; });
    menu.textContent = '';
    if (!items.length) { hide(); return; }
    items.forEach(function (c) {
      var b = document.createElement('button'); b.type = 'button'; b.className = 'list-group-item list-group-item-action py-1 small'; b.textContent = c[0];
      b.addEventListener('mousedown', function (e) {
        e.preventDefault();
        var s = lineStart(), p = ta.selectionStart;
        ta.value = ta.value.slice(0, s) + c[1] + ta.value.slice(p);
        ta.selectionStart = ta.selectionEnd = s + c[1].length; hide(); ta.focus(); schedule();
      });
      menu.appendChild(b);
    });
    menu.classList.remove('d-none');
  }
  ta.addEventListener('input', function () {
    var s = lineStart(), seg = ta.value.slice(s, ta.selectionStart);
    if (seg.charAt(0) === '/' && seg.indexOf(' ') < 0) show(seg.slice(1)); else hide();
    schedule();
  });
  ta.addEventListener('keydown', function (e) { if (e.key === 'Escape') hide(); });
  ta.addEventListener('blur', function () { setTimeout(hide, 150); });
  form.addEventListener('submit', function () { localStorage.removeItem(key); });
  render();
})();
