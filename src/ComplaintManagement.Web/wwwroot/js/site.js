// Site-wide behaviour. No inline scripts are allowed by the CSP, so everything hooks in via data-* attributes.
(function () {
  'use strict';
  const csrf = document.querySelector('meta[name="csrf-token"]')?.content ?? '';
  window.cms = { csrf, fetchJson };

  /** fetch() helper that sends the anti-forgery header for unsafe methods. */
  async function fetchJson(url, options = {}) {
    const headers = Object.assign({ 'Accept': 'application/json', 'RequestVerificationToken': csrf }, options.headers || {});
    const response = await fetch(url, Object.assign({ credentials: 'same-origin' }, options, { headers }));
    if (!response.ok) throw new Error('HTTP ' + response.status);
    return response.status === 204 ? null : response.json();
  }

  // Mobile menu
  document.getElementById('menu-toggle')?.addEventListener('click', () => document.getElementById('sidebar')?.classList.toggle('open'));

  // Confirm dialogs: <button data-confirm="Are you sure?">
  document.addEventListener('click', (e) => {
    const el = e.target.closest('[data-confirm]');
    if (el && !window.confirm(el.dataset.confirm)) { e.preventDefault(); e.stopPropagation(); }
  }, true);

  // Disable submit buttons after click (slow Qwen calls) to avoid double submits.
  document.addEventListener('submit', (e) => {
    const button = e.submitter;
    if (button && button.dataset.busy) { setTimeout(() => { button.disabled = true; button.textContent = button.dataset.busy; }, 0); }
  });

  // Bulk selection on the complaint list
  const all = document.querySelector('[data-check-all]');
  const rows = () => Array.from(document.querySelectorAll('[data-row-check]'));
  const counter = document.getElementById('selected-count');
  const refresh = () => { if (counter) counter.textContent = rows().filter(r => r.checked).length; };
  all?.addEventListener('change', () => { rows().forEach(r => r.checked = all.checked); refresh(); });
  document.addEventListener('change', (e) => { if (e.target.matches('[data-row-check]')) refresh(); });

  // Show only the option fields relevant to the chosen bulk action
  const action = document.getElementById('bulk-action');
  const syncBulk = () => document.querySelectorAll('.bulk-opt').forEach(o => o.classList.toggle('show', o.dataset.for === action.value));
  action?.addEventListener('change', syncBulk); if (action) syncBulk();
})();
