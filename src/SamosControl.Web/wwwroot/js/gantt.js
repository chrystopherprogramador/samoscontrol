(function () {
  var el = document.getElementById('gantt');
  if (!el) return;
  function node(tag, cls, text) { var n = document.createElement(tag); if (cls) n.className = cls; if (text != null) n.textContent = text; return n; }
  fetch(el.dataset.url, { credentials: 'same-origin' }).then(function (r) { return r.json(); }).then(function (rows) {
    if (!rows.length) { el.appendChild(node('div', 'text-muted p-3', 'Nenhuma atividade no projeto.')); return; }
    var day = 86400000;
    var t0 = Math.min.apply(null, rows.map(function (r) { return Date.parse(r.start); }));
    var t1 = Math.max.apply(null, rows.map(function (r) { return Date.parse(r.end); }));
    var days = Math.round((t1 - t0) / day) + 1, px = Math.max(14, Math.min(40, Math.floor(900 / days)));
    var wrap = node('div'); wrap.style.minWidth = (260 + days * px) + 'px';
    var head = node('div', 'd-flex small text-muted border-bottom'); head.appendChild(Object.assign(node('div', '', 'Atividade'), { style: 'width:260px;flex:none' }));
    var scale = node('div'); scale.style.cssText = 'position:relative;height:18px;width:' + (days * px) + 'px';
    for (var i = 0; i < days; i += Math.max(1, Math.ceil(70 / px))) {
      var d = new Date(t0 + i * day), l = node('span', '', ('0' + d.getUTCDate()).slice(-2) + '/' + ('0' + (d.getUTCMonth() + 1)).slice(-2));
      l.style.cssText = 'position:absolute;left:' + (i * px) + 'px;font-size:10px'; scale.appendChild(l);
    }
    head.appendChild(scale); wrap.appendChild(head);
    rows.forEach(function (r) {
      var line = node('div', 'd-flex align-items-center border-bottom'); line.style.height = '28px';
      var name = node('div', 'text-truncate small pe-2', r.title); name.style.cssText = 'width:260px;flex:none'; name.title = r.title + ' (' + r.status + ')';
      var lane = node('div'); lane.style.cssText = 'position:relative;height:20px;width:' + (days * px) + 'px';
      var s = Math.round((Date.parse(r.start) - t0) / day), w = Math.round((Date.parse(r.end) - Date.parse(r.start)) / day) + 1;
      var bar = node('div', r.conflict ? 'bg-warning' : r.critical ? 'bg-danger' : r.status === 'Concluído' ? 'bg-success' : 'bg-primary');
      bar.style.cssText = 'position:absolute;top:3px;height:14px;border-radius:3px;opacity:.9;left:' + (s * px) + 'px;width:' + (w * px) + 'px';
      bar.title = r.start + ' → ' + r.end + (r.dependsOn.length ? ' · depende de ' + r.dependsOn.length : '');
      lane.appendChild(bar); line.appendChild(name); line.appendChild(lane); wrap.appendChild(line);
    });
    el.appendChild(wrap);
  }).catch(function () { el.appendChild(node('div', 'text-danger p-3', 'Não foi possível carregar o cronograma.')); });
})();
