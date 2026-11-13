// Near-real-time dashboard: polls the JSON API and redraws numbers and charts. DOM is built with textContent
// (never innerHTML), so data from the API cannot inject markup.
(function () {
  'use strict';
  const root = document.getElementById('dashboard');
  if (!root) return;
  const interval = (parseInt(root.dataset.refreshSeconds, 10) || 15) * 1000;

  function renderKpis(k) {
    document.querySelectorAll('[data-kpi]').forEach(el => {
      const v = k[el.dataset.kpi];
      if (v === undefined) return;
      el.textContent = el.dataset.decimals ? Number(v).toFixed(parseInt(el.dataset.decimals, 10)) : String(v);
    });
  }

  function renderBars(id, items) {
    const box = document.getElementById(id);
    if (!box) return;
    const max = Math.max(1, ...items.map(i => i.total));
    box.replaceChildren(...items.map(i => {
      const row = document.createElement('div'); row.className = 'bar-row';
      const label = document.createElement('span'); label.textContent = i.name.replace(/([a-z])([A-Z])/g, '$1 $2');
      const track = document.createElement('div'); track.className = 'bar-track';
      const fill = document.createElement('div'); fill.className = 'bar-fill c-' + i.name.toLowerCase();
      fill.style.width = (i.total / max * 100) + '%';
      track.appendChild(fill);
      const count = document.createElement('strong'); count.textContent = i.total;
      row.append(label, track, count);
      return row;
    }));
  }

  function renderTrend(points) {
    const box = document.getElementById('chart-trend');
    if (!box || !points.length) return;
    const NS = 'http://www.w3.org/2000/svg', W = 600, H = 190, P = 24;
    const max = Math.max(1, ...points.map(p => Math.max(p.created, p.resolved)));
    const x = i => P + i * (W - 2 * P) / Math.max(1, points.length - 1);
    const y = v => H - P - v * (H - 2 * P) / max;
    const svg = document.createElementNS(NS, 'svg'); svg.setAttribute('viewBox', `0 0 ${W} ${H}`); svg.setAttribute('role', 'img');
    svg.setAttribute('aria-label', 'Complaints received and resolved per day');
    [0, .5, 1].forEach(f => {
      const line = document.createElementNS(NS, 'line');
      line.setAttribute('x1', P); line.setAttribute('x2', W - P); line.setAttribute('y1', y(max * f)); line.setAttribute('y2', y(max * f));
      line.setAttribute('stroke', '#e3e7ef'); svg.appendChild(line);
      const t = document.createElementNS(NS, 'text'); t.setAttribute('x', 2); t.setAttribute('y', y(max * f) + 4); t.setAttribute('font-size', '10'); t.setAttribute('fill', '#66708a');
      t.textContent = Math.round(max * f); svg.appendChild(t);
    });
    const series = (key, color) => {
      const path = document.createElementNS(NS, 'polyline');
      path.setAttribute('points', points.map((p, i) => `${x(i)},${y(p[key])}`).join(' '));
      path.setAttribute('fill', 'none'); path.setAttribute('stroke', color); path.setAttribute('stroke-width', '2.5'); path.setAttribute('stroke-linejoin', 'round');
      svg.appendChild(path);
      points.forEach((p, i) => {
        const c = document.createElementNS(NS, 'circle'); c.setAttribute('cx', x(i)); c.setAttribute('cy', y(p[key])); c.setAttribute('r', 3); c.setAttribute('fill', color);
        const title = document.createElementNS(NS, 'title'); title.textContent = `${p.day.substring(0, 10)}: ${p[key]} ${key}`; c.appendChild(title); svg.appendChild(c);
      });
    };
    series('created', '#3563e9'); series('resolved', '#16875a');
    [0, Math.floor(points.length / 2), points.length - 1].forEach(i => {
      const t = document.createElementNS(NS, 'text'); t.setAttribute('x', x(i)); t.setAttribute('y', H - 6); t.setAttribute('font-size', '10'); t.setAttribute('text-anchor', 'middle'); t.setAttribute('fill', '#66708a');
      t.textContent = points[i].day.substring(5, 10); svg.appendChild(t);
    });
    box.replaceChildren(svg);
  }

  async function load() {
    try {
      const [summary, trend] = await Promise.all([window.cms.fetchJson('/api/dashboard/summary'), window.cms.fetchJson('/api/dashboard/trend?days=14')]);
      renderKpis(summary.kpis);
      renderBars('chart-status', summary.byStatus);
      renderBars('chart-priority', summary.byPriority);
      renderBars('chart-sentiment', summary.bySentiment);
      renderTrend(trend);
      document.getElementById('updated-at').textContent = 'updated ' + new Date().toLocaleTimeString();
    } catch (e) {
      document.getElementById('updated-at').textContent = 'update failed - retrying';
    }
  }
  load();
  setInterval(() => { if (!document.hidden) load(); }, interval);
})();
