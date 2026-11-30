(function () {
  var KEY = 'samos-theme', root = document.documentElement;
  try { var saved = localStorage.getItem(KEY); if (saved) root.setAttribute('data-bs-theme', saved); } catch (e) { }

  document.addEventListener('DOMContentLoaded', function () {
    var btn = document.getElementById('themeToggle');
    function icon() { if (btn) btn.innerHTML = '<i class="bi ' + (root.getAttribute('data-bs-theme') === 'dark' ? 'bi-sun' : 'bi-moon-stars') + '"></i>'; }
    if (btn) btn.addEventListener('click', function () {
      var next = root.getAttribute('data-bs-theme') === 'dark' ? 'light' : 'dark';
      root.setAttribute('data-bs-theme', next);
      try { localStorage.setItem(KEY, next); } catch (e) { }
      icon();
    });
    icon();

    // Paleta Ctrl K: navega pelos itens do menu lateral aos quais o usuário tem acesso.
    var items = Array.prototype.map.call(document.querySelectorAll('.axis-sidebar a.axis-side-item'), function (a) {
      var group = ''; var p = a.previousElementSibling;
      while (p) { if (p.classList.contains('axis-side-title')) { group = p.textContent.trim(); break; } p = p.previousElementSibling; }
      return { text: a.textContent.replace(/\s+/g, ' ').trim(), href: a.getAttribute('href'), group: group };
    });
    var cmd = document.createElement('div'); cmd.id = 'axisCmd';
    cmd.innerHTML = '<div class="box"><input type="text" placeholder="Ir para… (Esc fecha)" autocomplete="off"><div class="list"></div></div>';
    document.body.appendChild(cmd);
    var input = cmd.querySelector('input'), list = cmd.querySelector('.list'), sel = 0, shown = [];
    function render() {
      var q = input.value.trim().toLowerCase();
      shown = items.filter(function (i) { return !q || (i.text + ' ' + i.group).toLowerCase().indexOf(q) >= 0; }).slice(0, 8).concat(remote);
      sel = Math.min(sel, Math.max(shown.length - 1, 0));
      list.innerHTML = '';
      shown.forEach(function (i, n) {
        var a = document.createElement('a'); a.href = i.href; if (n === sel) a.className = 'sel';
        a.textContent = i.text; var s = document.createElement('small'); s.textContent = i.group; a.appendChild(s); list.appendChild(a);
      });
      if (!shown.length) list.innerHTML = '<div class="p-3 text-muted small">Nada encontrado.</div>';
    }
    var remote = [], timer = 0;
    function search() {
      clearTimeout(timer);
      var q = input.value.trim();
      if (q.length < 2) { remote = []; render(); return; }
      timer = setTimeout(function () {
        fetch('/Search/Query?q=' + encodeURIComponent(q), { credentials: 'same-origin' })
          .then(function (r) { return r.ok ? r.json() : []; })
          .then(function (d) { if (input.value.trim() === q) { remote = d; render(); } })
          .catch(function () { });
      }, 200);
    }
    function open() { cmd.classList.add('on'); input.value = ''; sel = 0; remote = []; render(); input.focus(); }
    function close() { cmd.classList.remove('on'); }
    var trig = document.getElementById('searchTrigger'); if (trig) trig.addEventListener('click', open);
    cmd.addEventListener('click', function (e) { if (e.target === cmd) close(); });
    input.addEventListener('input', function () { sel = 0; render(); search(); });
    input.addEventListener('keydown', function (e) {
      if (e.key === 'ArrowDown') { sel = Math.min(sel + 1, shown.length - 1); render(); e.preventDefault(); }
      else if (e.key === 'ArrowUp') { sel = Math.max(sel - 1, 0); render(); e.preventDefault(); }
      else if (e.key === 'Enter' && shown[sel]) { window.location.href = shown[sel].href; }
    });
    document.addEventListener('keydown', function (e) {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); open(); }
      else if (e.key === 'Escape') close();
    });
  });
})();
