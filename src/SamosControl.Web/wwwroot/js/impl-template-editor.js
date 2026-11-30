(function () {
  var host = document.getElementById('tplEditor'); if (!host) return;
  var out = document.getElementById(host.dataset.target), form = out.form;
  var model;
  try { model = JSON.parse(out.value || '[]'); } catch (e) { model = []; }
  model.forEach(function (s) { s.Tasks = s.Tasks || []; });

  function el(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; }
  function field(label, input, col) { var d = el('div', col || 'col-6 col-md-3'); d.appendChild(el('label', 'form-label small mb-0', label)); d.appendChild(input); return d; }
  function inp(type, val, on, extra) {
    var i = el('input', type === 'checkbox' ? 'form-check-input' : 'form-control form-control-sm'); i.type = type;
    if (type === 'checkbox') i.checked = !!val; else i.value = val == null ? '' : val;
    if (extra) Object.keys(extra).forEach(function (k) { i.setAttribute(k, extra[k]); });
    i.addEventListener('input', function () { on(type === 'checkbox' ? i.checked : i.value); sync(); });
    return i;
  }
  function btn(text, cls, fn) { var b = el('button', 'btn btn-sm ' + cls, text); b.type = 'button'; b.addEventListener('click', function () { fn(); render(); sync(); }); return b; }
  function move(arr, i, d) { var j = i + d; if (j < 0 || j >= arr.length) return; var t = arr[i]; arr[i] = arr[j]; arr[j] = t; }
  function nextKey() {
    var used = {}; model.forEach(function (s) { s.Tasks.forEach(function (t) { used[t.Key] = 1; }); });
    for (var n = 1; ; n++) if (!used['T-' + n]) return 'T-' + n;
  }
  function allTasks() { var r = []; model.forEach(function (s) { s.Tasks.forEach(function (t) { r.push(t); }); }); return r; }

  function render() {
    host.innerHTML = '';
    model.forEach(function (s, si) {
      var card = el('div', 'card mb-3');
      var head = el('div', 'card-header d-flex align-items-center gap-2 flex-wrap');
      head.appendChild(el('strong', null, 'Etapa ' + (si + 1)));
      head.appendChild(el('span', 'flex-grow-1'));
      head.appendChild(btn('↑', 'btn-outline-secondary', function () { move(model, si, -1); }));
      head.appendChild(btn('↓', 'btn-outline-secondary', function () { move(model, si, 1); }));
      head.appendChild(btn('Remover etapa', 'btn-outline-danger', function () { if (confirm('Remover a etapa e suas atividades?')) model.splice(si, 1); }));
      card.appendChild(head);
      var body = el('div', 'card-body'), row = el('div', 'row g-2 mb-2');
      row.appendChild(field('Nome da etapa', inp('text', s.Name, function (v) { s.Name = v; }, { maxlength: 120 }), 'col-md-5'));
      row.appendChild(field('Peso', inp('number', s.Weight, function (v) { s.Weight = parseFloat(v) || 0; }, { step: '0.5', min: '0' }), 'col-4 col-md-2'));
      row.appendChild(field('Prazo (dias)', inp('number', s.Days, function (v) { s.Days = parseInt(v, 10) || 0; }, { min: '0' }), 'col-4 col-md-2'));
      var flags = el('div', 'col-md-3 d-flex flex-column justify-content-end small');
      [['Exige etapa anterior concluída', 'RequiresPrevious'], ['Etapa de go-live', 'GoLive']].forEach(function (f) {
        var l = el('label', 'form-check'); l.appendChild(inp('checkbox', s[f[1]], function (v) { s[f[1]] = v; })); l.appendChild(el('span', 'ms-1', f[0])); flags.appendChild(l);
      });
      row.appendChild(flags); body.appendChild(row);

      s.Tasks.forEach(function (t, ti) {
        var tr = el('div', 'border rounded p-2 mb-2');
        var r1 = el('div', 'row g-2 align-items-end');
        r1.appendChild(field('Atividade', inp('text', t.Title, function (v) { t.Title = v; }, { maxlength: 300 }), 'col-md-6'));
        r1.appendChild(field('Peso', inp('number', t.Weight, function (v) { t.Weight = parseFloat(v) || 0; }, { step: '0.5', min: '0' }), 'col-4 col-md-1'));
        var rq = el('label', 'form-check col-4 col-md-2 small'); rq.appendChild(inp('checkbox', t.Required, function (v) { t.Required = v; })); rq.appendChild(el('span', 'ms-1', 'Obrigatória')); r1.appendChild(rq);
        var act = el('div', 'col-md-3 text-end');
        act.appendChild(btn('↑', 'btn-outline-secondary me-1', function () { move(s.Tasks, ti, -1); }));
        act.appendChild(btn('↓', 'btn-outline-secondary me-1', function () { move(s.Tasks, ti, 1); }));
        act.appendChild(btn('Remover', 'btn-outline-danger', function () { s.Tasks.splice(ti, 1); }));
        r1.appendChild(act); tr.appendChild(r1);

        var det = el('details', 'mt-1'); det.appendChild(el('summary', 'small text-muted', 'Opções avançadas (critério, checklist, dependência, condição)'));
        var r2 = el('div', 'row g-2 mt-1');
        r2.appendChild(field('Critério de aceite', inp('text', t.Criteria, function (v) { t.Criteria = v || null; }, { maxlength: 2000 }), 'col-md-6'));
        r2.appendChild(field('Só criar se o contrato mencionar (palavras separadas por |)', inp('text', t.Condition, function (v) { t.Condition = v.trim() || null; }), 'col-md-6'));
        var cl = el('textarea', 'form-control form-control-sm'); cl.rows = 3; cl.value = (t.Checklist || []).join('\n');
        cl.addEventListener('input', function () { var a = cl.value.split('\n').map(function (x) { return x.trim(); }).filter(Boolean); t.Checklist = a.length ? a : null; sync(); });
        r2.appendChild(field('Checklist (um item por linha)', cl, 'col-md-6'));
        var dp = el('select', 'form-select form-select-sm'); dp.multiple = true; dp.size = 4;
        var cur = (t.DependsOn || '').split(',').map(function (x) { return x.trim(); }).filter(Boolean);
        allTasks().forEach(function (o) { if (o === t) return; var op = el('option', null, o.Title || o.Key); op.value = o.Key; op.selected = cur.indexOf(o.Key) >= 0; dp.appendChild(op); });
        dp.addEventListener('change', function () { var a = Array.prototype.filter.call(dp.options, function (o) { return o.selected; }).map(function (o) { return o.value; }); t.DependsOn = a.length ? a.join(',') : null; sync(); });
        r2.appendChild(field('Depende de (Ctrl para vários)', dp, 'col-md-6'));
        det.appendChild(r2); tr.appendChild(det); body.appendChild(tr);
      });
      body.appendChild(btn('+ Atividade', 'btn-outline-primary', function () { s.Tasks.push({ Key: nextKey(), Title: '', Weight: 1, Required: true, Condition: null, DependsOn: null, Checklist: null, Criteria: null }); }));
      card.appendChild(body); host.appendChild(card);
    });
    host.appendChild(btn('+ Nova etapa', 'btn-primary', function () { model.push({ Name: '', Weight: 1, Days: 7, RequiresPrevious: false, GoLive: false, Tasks: [] }); }));
  }

  function sync() { out.value = JSON.stringify(model); }
  form.addEventListener('submit', function (e) {
    var bad = model.length === 0 || model.some(function (s) { return !s.Name.trim() || s.Tasks.some(function (t) { return !t.Title.trim(); }); });
    if (bad) { e.preventDefault(); alert('Preencha o nome de todas as etapas e atividades (e mantenha ao menos uma etapa).'); return; }
    sync();
  });
  render(); sync();
})();
