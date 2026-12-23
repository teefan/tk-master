'use strict';

/* ============================================================================
 * TK Master frontend — vanilla JS SPA, talks to the local ASP.NET Core API.
 * ========================================================================== */

const $ = (sel, el = document) => el.querySelector(sel);
const $$ = (sel, el = document) => Array.from(el.querySelectorAll(sel));

const state = {
  tab: 'dashboard',
  status: null,
  mods: null,
  orderDraft: [],
  orderDirty: false,
  doctorPacks: [],
  doctorSelected: new Set(),
  doctorSelectedInit: false,
  doctorResult: null,
  doctorFilters: { level: '', type: '', q: '' },
  locResult: null,
  locMatches: [],
  extractSourcesLoaded: false,
  extractList: null,
  map: null,
  mapFrameUrl: null,
};

const TABS = {
  dashboard: { title: 'Dashboard', sub: 'Your Three Kingdoms mod workspace at a glance.' },
  mods: { title: 'Mods & Load Order', sub: 'Manage user.script.txt and see every pack on this PC.' },
  doctor: { title: 'Mod Doctor', sub: 'Run RPFM diagnostics across your mods and triage what is broken.' },
  loc: { title: 'Translation Fixer', sub: 'Find a wrong line in any .loc table and patch it without touching the original mod.' },
  extract: { title: 'Extract & Inspect', sub: 'Browse packs and export files or tables as TSV.' },
  map: { title: 'Map — TK Map', sub: 'Open TK Map, the data-driven 3D campaign map viewer.' },
  help: { title: 'Settings & Help', sub: 'Paths, maintenance and how TK Master works.' },
};

/* ------------------------------------------------------------------ helpers */

const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

function fmtBytes(n) {
  if (n === null || n === undefined) return '—';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let i = 0, v = Number(n);
  while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
  return `${i === 0 || v >= 100 ? Math.round(v) : v.toFixed(1)} ${units[i]}`;
}

function fmtDuration(ms) {
  if (ms === null || ms === undefined) return '—';
  return ms < 1000 ? `${ms} ms` : `${(ms / 1000).toFixed(1)} s`;
}

function fmtTime(iso) {
  if (!iso) return '—';
  const d = new Date(iso);
  return isNaN(d.getTime()) ? '—' : d.toLocaleString();
}

function toast(message, type = 'info', ms = 4800) {
  const host = $('#toasts');
  const el = document.createElement('div');
  el.className = `toast ${type}`;
  el.innerHTML = `<span>${esc(message)}</span>`;
  host.appendChild(el);
  setTimeout(() => { el.style.opacity = '0'; el.style.transition = 'opacity .25s'; setTimeout(() => el.remove(), 260); }, ms);
}

async function api(path, body) {
  const opts = { method: body === undefined ? 'GET' : 'POST', headers: {} };
  if (body !== undefined) { opts.headers['Content-Type'] = 'application/json'; opts.body = JSON.stringify(body); }
  let res;
  try { res = await fetch(path, opts); } catch (e) { throw new Error('Cannot reach TK Master backend. Is the app still running?'); }
  let data = null;
  try { data = await res.json(); } catch { /* non-JSON */ }
  if (!res.ok) throw new Error((data && data.error) || `Request failed (HTTP ${res.status})`);
  return data;
}

function setBtnBusy(btn, busy, busyText) {
  if (!btn) return;
  if (busy) {
    if (!btn.dataset.orig) btn.dataset.orig = btn.innerHTML;
    btn.disabled = true;
    btn.innerHTML = `<span class="spinner"></span> ${esc(busyText || 'Working…')}`;
  } else {
    btn.disabled = false;
    if (btn.dataset.orig) { btn.innerHTML = btn.dataset.orig; delete btn.dataset.orig; }
  }
}

function kvRow(key, valueHtml) {
  return `<div class="kv-row"><div class="kv-key">${esc(key)}</div><div class="kv-val">${valueHtml}</div></div>`;
}

/* ------------------------------------------------------------------ navigation */

function showTab(name) {
  if (!TABS[name]) name = 'dashboard';
  state.tab = name;
  $$('.nav-item').forEach((b) => b.classList.toggle('active', b.dataset.tab === name));
  $$('.tab').forEach((s) => s.classList.toggle('active', s.id === `tab-${name}`));
  $('#page-title').textContent = TABS[name].title;
  $('#page-sub').textContent = TABS[name].sub;
  const loaders = { dashboard: loadDashboard, mods: loadMods, doctor: loadDoctor, loc: loadLoc, extract: loadExtract, map: loadMap, help: loadHelp };
  Promise.resolve(loaders[name]()).catch((e) => toast(e.message, 'error'));
}

/* ------------------------------------------------------------------ status */

function renderStatusPills() {
  const s = state.status;
  const r = s && s.rpfm;
  let cls = 'pill-muted', text = 'RPFM: checking…';
  if (r) {
    if (r.connected && r.vanillaLoaded) { cls = 'pill-ok'; text = `RPFM ${r.version || ''} · 3K ready`; }
    else if (r.connected) { cls = 'pill-warn'; text = `RPFM ${r.version || ''} · cache missing`; }
    else if (r.serverReachable) { cls = 'pill-warn'; text = `RPFM ${r.version || ''} · not connected`; }
    else { cls = 'pill-err'; text = 'RPFM offline'; }
  }
  for (const id of ['rpfm-pill', 'sidebar-rpfm']) {
    const el = $('#' + id);
    if (el) { el.className = `pill ${cls}`; el.textContent = text; }
  }
}

async function pollStatus(silent = false) {
  try {
    state.status = await api('/api/status');
    renderStatusPills();
    if (state.tab === 'dashboard') renderDashboard();
    if (state.tab === 'help') renderHelpPaths();
  } catch (e) {
    if (!silent) console.warn(e);
  }
}

async function reconnectRpfm(btn) {
  setBtnBusy(btn, true, 'Connecting…');
  try {
    state.status = await api('/api/rpfm/connect', {});
    renderStatusPills();
    if (state.tab === 'dashboard') renderDashboard();
    const r = state.status.rpfm || {};
    toast(r.connected ? `RPFM ${r.version || ''} connected — 3K ready.` : 'RPFM reconnected (check the status panel).', 'ok');
  } catch (e) {
    toast(e.message, 'error', 7000);
    pollStatus(true);
  } finally {
    if (btn) { setBtnBusy(btn, false); if (btn.dataset.orig) { btn.innerHTML = btn.dataset.orig; delete btn.dataset.orig; } }
  }
}

async function regenerateCache(btn, metaEl) {
  setBtnBusy(btn, true, 'Building cache…');
  if (metaEl) metaEl.textContent = 'Generating the 3K dependency cache (reads the vanilla packs once)…';
  try {
    await api('/api/rpfm/cache', {});
    await pollStatus(true);
    toast('3K dependency cache regenerated.', 'ok');
    if (metaEl) metaEl.textContent = '3K dependency cache is ready.';
  } catch (e) {
    toast(e.message, 'error', 7000);
    if (metaEl) metaEl.textContent = e.message;
  } finally {
    if (btn) { setBtnBusy(btn, false); if (btn.dataset.orig) { btn.innerHTML = btn.dataset.orig; delete btn.dataset.orig; } }
  }
}

/* ------------------------------------------------------------------ dashboard */

async function loadDashboard() {
  if (!state.status) await pollStatus(false);
  renderDashboard();
}

function renderDashboard() {
  const s = state.status;
  const host = $('#dash-content');
  if (!s) return;
  const e = s.env, r = s.rpfm, c = e.counts;

  const rpfmValue = r.connected ? (r.vanillaLoaded ? 'Ready' : 'Cache') : (r.serverReachable ? 'Idle' : 'Offline');
  const rpfmCls = r.connected && r.vanillaLoaded ? 'jade' : (r.connected || r.serverReachable ? 'gold' : 'err');

  let html = '';
  if (!e.valid) {
    html += `<div class="banner banner-warn"><strong>Game install not detected.</strong> Open RPFM once so it saves the 3K path, or start TK Master with <code>--game-dir "/path/to/Total War THREE KINGDOMS"</code>.</div>`;
  }
  if (r.connected && !r.vanillaLoaded) {
    html += `<div class="banner banner-warn"><strong>Dependency cache missing.</strong> Run <em>Regenerate 3K dependency cache</em> before using Mod Doctor or Translation Fixer.</div>`;
  }
  if (r.error && r.connected) {
    html += `<div class="banner banner-err"><strong>RPFM:</strong> ${esc(r.error)}</div>`;
  }

  html += `
    <div class="grid-4">
      <div class="stat"><div class="stat-label">Workshop mods</div><div class="stat-value">${c.workshop}</div>
        <div class="stat-sub">${c.workshopBroken ? `<span class="tag tag-err">${c.workshopBroken} broken link(s)</span>` : 'symlinked by the Feral port'}</div></div>
      <div class="stat gold"><div class="stat-label">Local mods</div><div class="stat-value gold">${c.local}</div>
        <div class="stat-sub">in <code>share/data/data</code> (${c.dataPackCount} packs total)</div></div>
      <div class="stat"><div class="stat-label">Active load order</div><div class="stat-value">${e.loadOrder.length}</div>
        <div class="stat-sub">${e.userScriptExists ? 'user.script.txt present' : 'user.script.txt not created yet'}</div></div>
      <div class="stat"><div class="stat-label">RPFM · 3K data</div><div class="stat-value ${rpfmCls}">${esc(rpfmValue)}</div>
        <div class="stat-sub">${r.connected ? `RPFM ${esc(r.version || '')}${r.vanillaLoaded ? ' · dependency cache loaded' : ' · cache not built'}` : (r.serverReachable ? `RPFM ${esc(r.version || '')} reachable — press Reconnect` : 'server not reachable')}</div></div>
    </div>
    <div class="two-col">
      <div class="card">
        <h2>Environment</h2>
        <div class="kv-table">
          ${kvRow('Game install', e.gameDir ? `${esc(e.gameDir)}<br><span class="muted">detected via ${esc(e.detectedVia || '—')}</span>` : '<span class="tag tag-err">not found</span>')}
          ${kvRow('Data folder', e.dataDir ? esc(e.dataDir) : '—')}
          ${kvRow('Workshop content', e.workshopContentDir ? esc(e.workshopContentDir) : '—')}
          ${kvRow('Workshop symlinks', esc(e.workshopModsDir))}
          ${kvRow('user.script.txt', `${esc(e.userScriptPath)}<br><span class="muted">${e.loadOrder.length} entr${e.loadOrder.length === 1 ? 'y' : 'ies'}${e.loadOrder.length ? ': ' + esc(e.loadOrder.slice(0, 4).join(', ')) + (e.loadOrder.length > 4 ? ', …' : '') : ''}</span>`)}
        </div>
      </div>
      <div>
        <div class="card">
          <h2>RPFM backend</h2>
          <div class="kv-table">
            ${kvRow('Status', r.connected ? '<span class="tag tag-jade">connected</span>' : (r.serverReachable ? '<span class="tag tag-gold">server up, session idle</span>' : '<span class="tag tag-err">offline</span>'))}
            ${kvRow('Version', esc(r.version || '—'))}
            ${kvRow('Game selected', esc(r.game || '—'))}
            ${kvRow('Schema', r.schemaLoaded ? 'loaded (3K)' : 'not loaded')}
            ${kvRow('Vanilla dependencies', r.vanillaLoaded ? 'loaded' : 'not loaded')}
            ${kvRow('Assembly Kit', r.assemblyKitLoaded ? 'loaded' : 'not installed (expected on Linux)')}
            ${kvRow('Started by TK Master', r.startedByUs ? 'yes' : 'no (existing server reused)')}
          </div>
          <div class="row-actions" style="margin-top:12px">
            <button class="btn" data-dash-action="reconnect" type="button">Reconnect</button>
            <button class="btn btn-ghost" data-dash-action="cache" type="button">Regenerate 3K dependency cache</button>
          </div>
        </div>
        <div class="card">
          <h2>Quick actions</h2>
          <div class="row-actions tight">
            <button class="btn" data-goto="mods" type="button">Mods &amp; Load Order</button>
            <button class="btn" data-goto="doctor" type="button">Run Mod Doctor</button>
            <button class="btn" data-goto="loc" type="button">Fix a translation</button>
            <button class="btn btn-ghost" data-goto="extract" type="button">Extract files</button>
            <button class="btn btn-ghost" data-goto="map" type="button">Open Map</button>
          </div>
        </div>
      </div>
    </div>`;
  host.innerHTML = html;
}

/* ------------------------------------------------------------------ mods & load order */

async function loadMods() {
  const inv = await api('/api/mods');
  state.mods = inv;
  state.orderDraft = [...inv.loadOrder];
  state.orderDirty = false;
  renderMods();
}

function allPacks() {
  const inv = state.mods;
  return inv ? [...(inv.local || []), ...(inv.workshop || [])] : [];
}

function findPack(name) {
  const lower = name.toLowerCase();
  return allPacks().find((p) => p.name.toLowerCase() === lower);
}

function updateOrderDirty() {
  if (!state.mods) return;
  state.orderDirty = JSON.stringify(state.orderDraft) !== JSON.stringify(state.mods.loadOrder);
}

function renderMods() {
  const inv = state.mods;
  if (!inv) return;
  $('#mods-script-path').textContent = inv.userScriptPath + (inv.userScriptExists ? '' : '  (not created yet)');

  const dp = $('#mods-dirty-pill');
  dp.className = `pill ${state.orderDirty ? 'pill-warn' : 'pill-ok'}`;
  dp.textContent = state.orderDirty ? 'Unsaved changes' : 'In sync';

  const ol = $('#order-list');
  if (!state.orderDraft.length) {
    ol.innerHTML = `<div class="empty">No mods in <code>user.script.txt</code> yet.<br>Add a pack below, or use the <b>Translation Fixer</b> — it installs its patch pack here automatically.</div>`;
  } else {
    ol.innerHTML = state.orderDraft.map((name, i) => {
      const p = findPack(name);
      const tag = p
        ? `<span class="tag ${p.origin === 'workshop' ? 'tag-info' : 'tag-jade'}">${p.origin === 'workshop' ? 'workshop' : 'local'}</span>`
        : `<span class="tag tag-err">missing</span>`;
      const meta = p ? fmtBytes(p.sizeBytes) : 'not found on disk';
      return `<div class="order-item">
        <span class="order-rank">${i + 1}</span>
        <span class="order-name" title="${esc(name)}">${esc(name)}</span>
        ${tag}<span class="order-meta">${esc(meta)}</span>
        <span class="order-actions">
          <button class="btn btn-icon btn-ghost" data-order-action="up" data-i="${i}" ${i === 0 ? 'disabled' : ''} title="Move up" type="button">↑</button>
          <button class="btn btn-icon btn-ghost" data-order-action="down" data-i="${i}" ${i === state.orderDraft.length - 1 ? 'disabled' : ''} title="Move down" type="button">↓</button>
          <button class="btn btn-icon btn-ghost btn-danger-ghost" data-order-action="remove" data-i="${i}" title="Remove from load order" type="button">✕</button>
        </span>
      </div>`;
    }).join('');
  }

  const sel = $('#mod-add-select');
  const inDraft = new Set(state.orderDraft.map((x) => x.toLowerCase()));
  const avail = allPacks().filter((p) => p.targetExists && !inDraft.has(p.name.toLowerCase())).sort((a, b) => a.name.localeCompare(b.name));
  sel.innerHTML = avail.length
    ? avail.map((p) => `<option value="${esc(p.name)}">${esc(p.name)} · ${p.origin === 'workshop' ? 'workshop' : 'local'} · ${fmtBytes(p.sizeBytes)}</option>`).join('')
    : `<option value="">— every pack is already in the load order —</option>`;
  sel.disabled = !avail.length;
  $('#btn-add-top').disabled = !avail.length;
  $('#btn-save-order').disabled = !state.orderDirty;
  $('#btn-reset-order').disabled = !state.orderDirty;

  renderPackTables();
}

function renderPackTables() {
  const inv = state.mods;
  if (!inv) return;
  const q = ($('#mods-filter').value || '').trim().toLowerCase();
  const inOrder = new Set(state.orderDraft.map((x) => x.toLowerCase()));

  const ws = (inv.workshop || []).filter((p) => !q || p.name.toLowerCase().includes(q));
  $('#mods-ws-count').textContent = String((inv.workshop || []).length);
  $('#table-workshop').innerHTML = `
    <thead><tr><th>Name</th><th class="num">Size</th><th>Link</th><th>Load order</th></tr></thead>
    <tbody>${ws.length ? ws.map((p) => `<tr>
      <td><span class="mono" title="${esc(p.path)}">${esc(p.name)}</span></td>
      <td class="num">${fmtBytes(p.sizeBytes)}</td>
      <td>${p.targetExists ? '<span class="tag tag-jade">linked</span>' : '<span class="tag tag-err">broken link</span>'}</td>
      <td>${inOrder.has(p.name.toLowerCase()) ? '<span class="tag tag-gold">in order</span>' : '<span class="tag tag-muted">not listed</span>'}</td>
    </tr>`).join('') : `<tr><td colspan="4" class="muted">${(inv.workshop || []).length ? 'No match for the filter.' : 'No Workshop mods symlinked in VFS/Local/mods.'}</td></tr>`}</tbody>`;

  const loc = (inv.local || []).filter((p) => !q || p.name.toLowerCase().includes(q));
  $('#mods-local-count').textContent = String((inv.local || []).length);
  $('#table-local').innerHTML = `
    <thead><tr><th>Name</th><th class="num">Size</th><th>Modified</th><th>Load order</th></tr></thead>
    <tbody>${loc.length ? loc.map((p) => `<tr>
      <td><span class="mono" title="${esc(p.path)}">${esc(p.name)}</span></td>
      <td class="num">${fmtBytes(p.sizeBytes)}</td>
      <td class="nowrap muted">${p.modifiedUtc ? new Date(p.modifiedUtc).toLocaleDateString() : '—'}</td>
      <td>${inOrder.has(p.name.toLowerCase()) ? '<span class="tag tag-gold">in order</span>' : '<span class="tag tag-muted">not listed</span>'}</td>
    </tr>`).join('') : `<tr><td colspan="4" class="muted">${(inv.local || []).length ? 'No match for the filter.' : 'No local mod packs in share/data/data.'}</td></tr>`}</tbody>`;
}

async function saveLoadOrder(btn) {
  setBtnBusy(btn, true, 'Saving…');
  try {
    const res = await api('/api/loadorder', { mods: state.orderDraft });
    state.mods = res.inventory;
    state.orderDraft = [...res.inventory.loadOrder];
    state.orderDirty = false;
    renderMods();
    const backup = res.state && res.state.backupPath;
    toast(`Load order saved (${res.state.entries.length} entries).${backup ? ' Previous file backed up.' : ''}`, 'ok');
    pollStatus(true);
  } catch (e) {
    toast(e.message, 'error', 7000);
  } finally {
    setBtnBusy(btn, false);
  }
}

/* ------------------------------------------------------------------ mod doctor */

async function loadDoctor() {
  const res = await api('/api/doctor/packs');
  state.doctorPacks = res.packs || [];
  if (!state.doctorSelectedInit) {
    state.doctorSelected = new Set(state.doctorPacks.filter((p) => p.inLoadOrder && p.targetExists).map((p) => p.path));
    state.doctorSelectedInit = true;
  } else {
    const valid = new Set(state.doctorPacks.filter((p) => p.targetExists).map((p) => p.path));
    state.doctorSelected = new Set([...state.doctorSelected].filter((p) => valid.has(p)));
  }
  renderDoctorPacks();
  if (state.doctorResult) renderDoctorResult();
}

function updateDoctorCount() {
  $('#doctor-selected-count').textContent = `${state.doctorSelected.size} of ${state.doctorPacks.length} pack(s) selected`;
  $('#btn-doctor-run').disabled = state.doctorSelected.size === 0;
}

function renderDoctorPacks() {
  const host = $('#doctor-packs');
  if (!state.doctorPacks.length) {
    host.innerHTML = `<div class="empty">No local or Workshop packs found. Check the Dashboard for the game install.</div>`;
    updateDoctorCount();
    return;
  }
  host.innerHTML = state.doctorPacks.map((p) => {
    const sel = state.doctorSelected.has(p.path);
    const origin = p.origin === 'workshop' ? '<span class="tag tag-info">workshop</span>' : '<span class="tag tag-jade">local</span>';
    const ord = p.inLoadOrder ? '<span class="tag tag-gold">in order</span>' : '';
    return `<label class="check-row" title="${esc(p.path)}">
      <input type="checkbox" data-doc-path="${esc(p.path)}" ${sel ? 'checked' : ''} ${p.targetExists ? '' : 'disabled'}>
      <span class="check-name">${esc(p.name)}</span>${ord}${origin}
      <span class="check-meta">${fmtBytes(p.sizeBytes)}</span>
    </label>`;
  }).join('');
  updateDoctorCount();
}

function applyDoctorPreset(preset) {
  if (preset === 'active') state.doctorSelected = new Set(state.doctorPacks.filter((p) => p.inLoadOrder && p.targetExists).map((p) => p.path));
  else if (preset === 'local') state.doctorSelected = new Set(state.doctorPacks.filter((p) => p.origin === 'local' && p.targetExists).map((p) => p.path));
  else if (preset === 'workshop') state.doctorSelected = new Set(state.doctorPacks.filter((p) => p.origin === 'workshop' && p.targetExists).map((p) => p.path));
  else if (preset === 'none') state.doctorSelected = new Set();
  renderDoctorPacks();
}

async function runDoctor(btn) {
  const paths = [...state.doctorSelected];
  if (!paths.length) { toast('Select at least one pack to check.', 'warn'); return; }
  setBtnBusy(btn, true, `Running diagnostics on ${paths.length} pack(s)…`);
  try {
    const res = await api('/api/doctor/run', { packs: paths });
    state.doctorResult = res;
    state.doctorFilters = { level: '', type: '', q: '' };
    renderDoctorResult();
    const errs = (res.byLevel && res.byLevel.error) || 0;
    toast(`Diagnostics finished: ${res.total} finding(s), ${errs} error(s) — ${fmtDuration(res.durationMs)}.`, errs ? 'warn' : 'ok');
  } catch (e) {
    toast(e.message, 'error', 8000);
  } finally {
    setBtnBusy(btn, false);
  }
}

function doctorOrderedTypes() {
  const res = state.doctorResult;
  if (!res || !res.byType) return [];
  return Object.entries(res.byType).sort((a, b) => b[1] - a[1]);
}

function renderDoctorResult() {
  const res = state.doctorResult;
  if (!res) return;
  $('#doctor-results-card').hidden = false;
  $('#doctor-meta').textContent = `${res.packsChecked} pack(s) checked · ${fmtDuration(res.durationMs)} · ${res.total} finding(s)`;

  const lv = res.byLevel || {};
  const errCount = lv.error || 0, warnCount = lv.warning || 0, infoCount = lv.info || 0;
  const chips = [
    { level: '', cls: '', label: 'All', count: res.total },
    { level: 'error', cls: 'chip-err', label: 'Errors', count: errCount },
    { level: 'warning', cls: 'chip-warn', label: 'Warnings', count: warnCount },
    { level: 'info', cls: 'chip-info', label: 'Info', count: infoCount },
  ];
  let html = chips.map((c) => `<span class="chip clickable ${c.cls} ${state.doctorFilters.level === c.level ? 'active' : ''}" data-chip-level="${c.level}">${c.label} <b>${c.count}</b></span>`).join('');
  html += '<span class="chip" style="cursor:default;opacity:.6">|</span>';
  const types = doctorOrderedTypes();
  html += types.slice(0, 8).map(([t, n]) => `<span class="chip clickable ${state.doctorFilters.type === t ? 'active' : ''}" data-chip-type="${esc(t)}" title="Filter by report type">${esc(t)} <b>${n}</b></span>`).join('');
  if (types.length > 8) html += `<span class="chip" style="cursor:default">+${types.length - 8} more types</span>`;
  $('#doctor-summary').innerHTML = html;

  const typeOptions = ['<option value="">All types</option>'].concat(types.map(([t, n]) => `<option value="${esc(t)}" ${state.doctorFilters.type === t ? 'selected' : ''}>${esc(t)} (${n})</option>`)).join('');
  $('#doctor-filters').innerHTML = `
    <select class="input" id="doc-f-level">
      <option value="">All levels</option>
      <option value="error" ${state.doctorFilters.level === 'error' ? 'selected' : ''}>Errors only</option>
      <option value="warning" ${state.doctorFilters.level === 'warning' ? 'selected' : ''}>Warnings only</option>
      <option value="info" ${state.doctorFilters.level === 'info' ? 'selected' : ''}>Info only</option>
    </select>
    <select class="input" id="doc-f-type">${typeOptions}</select>
    <input class="input grow" id="doc-f-q" placeholder="Filter by pack, path, type or message…" value="${esc(state.doctorFilters.q)}" autocomplete="off">`;

  $('#doc-f-level').addEventListener('change', (e) => { state.doctorFilters.level = e.target.value; renderDoctorResult(); });
  $('#doc-f-type').addEventListener('change', (e) => { state.doctorFilters.type = e.target.value; renderDoctorResult(); });
  $('#doc-f-q').addEventListener('input', (e) => { state.doctorFilters.q = e.target.value; renderDoctorTable(); });

  const noteHtml = (res.notes || []).map((n) => `<div class="note-item">${esc(n)}</div>`).join('');
  $('#doctor-filters').insertAdjacentHTML('afterend', `<div id="doctor-notes" class="notes">${noteHtml}</div>`);
  const oldNotes = $('#doctor-notes');
  // remove any stale duplicate notes block (there should be exactly one after filters)
  $$('#doctor-notes').forEach((el) => { if (el !== oldNotes) el.remove(); });

  renderDoctorTable();
}

function renderDoctorTable() {
  const res = state.doctorResult;
  if (!res) return;
  const f = state.doctorFilters;
  const q = (f.q || '').trim().toLowerCase();
  const filtered = (res.findings || []).filter((r) => {
    if (f.level && r.level !== f.level) return false;
    if (f.type && r.reportType !== f.type) return false;
    if (q) {
      const hay = `${r.pack} ${r.path} ${r.reportType} ${r.message}`.toLowerCase();
      if (!hay.includes(q)) return false;
    }
    return true;
  });
  const MAX_ROWS = 400;
  const shown = filtered.slice(0, MAX_ROWS);
  const levelTag = (lvl) => lvl === 'error' ? '<span class="tag tag-err">error</span>' : lvl === 'warning' ? '<span class="tag tag-warn">warning</span>' : '<span class="tag tag-info">info</span>';
  $('#doctor-table').innerHTML = filtered.length
    ? `<thead><tr><th>Level</th><th>Pack</th><th>Path</th><th>Type</th><th>Message</th></tr></thead>
       <tbody>${shown.map((r) => `<tr>
         <td class="nowrap">${levelTag(r.level)}</td>
         <td class="nowrap" title="${esc(r.pack)}">${esc(r.pack)}</td>
         <td class="path">${esc(r.path || '—')}</td>
         <td class="nowrap"><span class="tag tag-muted">${esc(r.reportType)}</span></td>
         <td class="msg">${esc(r.message)}</td>
       </tr>`).join('')}</tbody>`
    : `<tbody><tr><td colspan="5" class="muted" style="text-align:center;padding:22px">No findings match the current filter.</td></tr></tbody>`;

  const parts = [];
  if (filtered.length) parts.push(`Showing ${shown.length} of ${filtered.length} filtered finding(s)`);
  if (res.truncated) parts.push(`RPFM reported ${res.total} findings; only the first ${res.findings.length} were downloaded`);
  const notes = (res.notes || []).length ? ` Notes: ${res.notes.join(' · ')}` : '';
  $('#doctor-foot').textContent = (filtered.length === 0 && res.total > 0 ? `No findings match the filter (${res.total} total). ` : '') + parts.join(' · ') + '.' + notes;
}

/* ------------------------------------------------------------------ translation fixer */

async function loadLoc() {
  if (!state.status) await pollStatus(true);
}

async function runLocSearch(btn, silent = false) {
  const q = $('#loc-q').value.trim();
  if (!q) { toast('Type a loc key or a piece of text to search for.', 'warn'); return; }
  if (btn) setBtnBusy(btn, true, 'Searching…');
  $('#loc-empty').hidden = true;
  $('#loc-meta').textContent = 'Searching… this can take a few seconds when scanning all sources.';
  $('#loc-notes').innerHTML = '';
  try {
    const res = await api('/api/loc/search', { query: q, mode: $('#loc-mode').value, scope: $('#loc-scope').value, limit: 80 });
    state.locResult = res;
    state.locMatches = res.matches || [];
    renderLocResults();
    if (!silent) {
      if (res.matches && res.matches.length) toast(`${res.matches.length} match(es) found in ${fmtDuration(res.durationMs)}.`, 'ok', 3200);
      else toast('No matches. Try another mode or scope.', 'warn', 3600);
    }
  } catch (e) {
    $('#loc-meta').textContent = '';
    toast(e.message, 'error', 7000);
  } finally {
    if (btn) setBtnBusy(btn, false);
  }
}

function renderLocResults() {
  const res = state.locResult;
  if (!res) return;
  const matches = res.matches || [];
  $('#loc-meta').textContent = `${matches.length} match(es) shown · ${res.scannedFiles} loc file(s) scanned · ${res.scannedPacks} pack(s) · ${fmtDuration(res.durationMs)}${res.truncated ? ' · result limit reached — narrow the query' : ''}`;
  $('#loc-notes').innerHTML = (res.notes || []).map((n) => `<div class="note-item">${esc(n)}</div>`).join('');

  const wrap = $('#loc-table-wrap'), table = $('#loc-table'), empty = $('#loc-empty');
  if (!matches.length) {
    wrap.hidden = true;
    empty.hidden = false;
    empty.innerHTML = `<strong>No matches.</strong><span>Try <em>Key or text</em> mode, another scope, or a shorter fragment (for example “chiến trường” or part of the key).</span>`;
    return;
  }
  empty.hidden = true;
  wrap.hidden = false;
  table.innerHTML = `
    <thead><tr><th>Source</th><th>Key</th><th>Text</th><th></th></tr></thead>
    <tbody>${matches.map((m, i) => `<tr>
      <td class="loc-source"><span class="${m.source === 'game_files' ? 'tag tag-gold' : 'tag tag-info'}">${m.source === 'game_files' ? 'vanilla' : 'mod'}</span><br><span class="muted">${esc(m.sourceLabel)}</span></td>
      <td><div class="loc-key">${esc(m.key)}</div><div class="muted" style="font-size:11px">${esc(m.locPath)} · row ${m.index}</div></td>
      <td><div class="loc-text" title="${esc(m.text)}">${esc(m.text)}</div></td>
      <td class="nowrap"><button class="btn btn-sm" data-loc-edit="${i}" type="button">Edit…</button></td>
    </tr>`).join('')}</tbody>`;
}

function closeModal() {
  const root = $('#modal-root');
  root.classList.add('hidden');
  root.innerHTML = '';
}

function openFixModal(i) {
  const m = state.locMatches[i];
  if (!m) return;
  const root = $('#modal-root');
  const defaultPatch = (state.status && state.status.defaults && state.status.defaults.patchName) || 'zz_translation_patch.pack';
  root.innerHTML = `<div class="modal" role="document">
    <h3>Fix translation line</h3>
    <p class="muted">The original mod is never modified — TK Master writes the fix into a small patch pack placed first in the load order.</p>
    <div class="meta-grid">
      <div class="meta-row"><b>Source</b><span>${esc(m.sourceLabel)}</span></div>
      <div class="meta-row"><b>Loc file</b><span>${esc(m.locPath)}</span></div>
      <div class="meta-row"><b>Key</b><span>${esc(m.key)}</span></div>
    </div>
    <label class="field">Current text</label>
    <div class="orig-box">${esc(m.text) || '<span class="muted">(empty)</span>'}</div>
    <label class="field">New text<textarea id="fix-text" class="input" rows="4" spellcheck="false">${esc(m.text)}</textarea></label>
    <div class="field-row">
      <label class="field">Patch pack name<input id="fix-patch" class="input" value="${esc(defaultPatch)}" spellcheck="false"></label>
      <label class="field">Behaviour<select id="fix-install" class="input">
        <option value="1">Install &amp; put first in load order</option>
        <option value="0">Only save to patches folder</option>
      </select></label>
    </div>
    <p class="hint" style="margin-top:10px">The patch copies this .loc file into a Mod-type pack, changes only this key, and saves to <code>~/.local/share/tk-master/patches/</code>. Reusing a patch name adds fixes to the same patch pack.</p>
    <div class="modal-err" id="fix-err"></div>
    <div class="modal-actions">
      <button class="btn btn-ghost" id="fix-cancel" type="button">Cancel</button>
      <button class="btn btn-primary" id="fix-apply" type="button">Apply fix</button>
    </div>
  </div>`;
  root.classList.remove('hidden');
  $('#fix-cancel').addEventListener('click', closeModal);
  $('#fix-apply').addEventListener('click', () => applyLocFix(m));
  const ta = $('#fix-text');
  ta.focus();
  ta.setSelectionRange(ta.value.length, ta.value.length);
}

async function applyLocFix(m) {
  const btn = $('#fix-apply'), err = $('#fix-err');
  const newText = $('#fix-text').value;
  const patchName = $('#fix-patch').value.trim();
  const install = $('#fix-install').value === '1';
  if (!patchName) { err.textContent = 'Patch pack name is required.'; return; }
  if (newText === m.text) { err.textContent = 'The text is unchanged. Edit it before applying.'; return; }
  err.textContent = '';
  setBtnBusy(btn, true, 'Applying…');
  try {
    const res = await api('/api/loc/fix', { source: m.source, locPath: m.locPath, key: m.key, newText, patchName, install });
    closeModal();
    const banner = $('#loc-fix-banner');
    const bits = [];
    bits.push(`<strong>Patch saved:</strong> <code>${esc(res.savedPath)}</code> (${fmtBytes(res.sizeBytes)})`);
    if (res.installed) bits.push(`installed to <code>${esc(res.dataDirPath)}</code>`);
    if (res.scriptUpdated) bits.push(`<strong>load order updated</strong> — <code>${esc(res.patchName)}</code> is now first${res.backupPath ? ` (previous user.script.txt backed up)` : ''}`);
    bits.push('Restart the game to see the change in game.');
    banner.innerHTML = bits.join(' · ');
    banner.hidden = false;
    toast(`Fix applied to ${res.patchName}.`, 'ok');
    pollStatus(true);
    await runLocSearch(null, true);
  } catch (e) {
    err.textContent = e.message;
  } finally {
    setBtnBusy(btn, false);
  }
}

/* ------------------------------------------------------------------ extract */

async function loadExtract() {
  if (!state.status) await pollStatus(true);
  if (!state.extractSourcesLoaded) {
    const res = await api('/api/doctor/packs');
    const packs = (res.packs || []).filter((p) => p.targetExists).sort((a, b) => a.name.localeCompare(b.name));
    const sel = $('#ex-source');
    sel.innerHTML = `<option value="game_files">Vanilla game files (all packs)</option>` +
      packs.map((p) => `<option value="${esc(p.path)}">${esc(p.name)} · ${p.origin === 'workshop' ? 'workshop' : 'local'} · ${fmtBytes(p.sizeBytes)}</option>`).join('');
    state.extractSourcesLoaded = true;
  }
  if (!$('#ex-dest').value && state.status && state.status.paths) $('#ex-dest').value = state.status.paths.exportsDir;
  renderExtractList();
}

function renderExtractList() {
  const list = state.extractList;
  const meta = $('#ex-list-meta'), pre = $('#ex-list'), btn = $('#btn-ex-run');
  if (!list) { meta.textContent = ''; pre.hidden = true; btn.disabled = true; return; }
  const sourceLabel = list.source === 'game_files' ? 'vanilla game files' : (list.sourceName || 'pack');
  meta.textContent = `${list.total} matching file(s) in ${sourceLabel}${list.prefix ? ` under “${list.prefix}”` : ''}${list.notes && list.notes.length ? ' · ' + list.notes.join(' · ') : ''}`;
  pre.hidden = false;
  pre.textContent = list.files.length ? list.files.join('\n') : '(no files match)';
  btn.disabled = !list.files.length;
  btn.textContent = list.files.length ? `Extract listed files (${list.files.length})` : 'Extract listed files';
  $('#ex-run-meta').textContent = '';
  $('#ex-result').hidden = true;
}

async function listExtractFiles(btn) {
  setBtnBusy(btn, true, 'Listing…');
  try {
    const source = $('#ex-source').value;
    const prefix = $('#ex-prefix').value.trim();
    const res = await api('/api/extract/list', { source, prefix, limit: 200 });
    const opt = $('#ex-source').selectedOptions[0];
    state.extractList = { source, sourceName: source === 'game_files' ? 'vanilla game files' : (opt ? opt.textContent.split(' · ')[0] : source), prefix, ...res };
    renderExtractList();
    if (!res.files.length) toast('No files match that prefix.', 'warn');
  } catch (e) {
    toast(e.message, 'error', 7000);
  } finally {
    setBtnBusy(btn, false);
    if (state.extractList) { $('#btn-ex-run').disabled = !state.extractList.files.length; }
  }
}

async function runExtract(btn) {
  const list = state.extractList;
  if (!list || !list.files.length) { toast('List files first.', 'warn'); return; }
  const dest = $('#ex-dest').value.trim();
  if (!dest) { toast('Destination folder is required.', 'warn'); return; }
  setBtnBusy(btn, true, 'Extracting…');
  try {
    const res = await api('/api/extract/run', { source: list.source, paths: list.files, destination: dest, asTsv: $('#ex-tsv').checked });
    $('#ex-run-meta').textContent = `Extracted ${res.count} file(s) to ${res.destination}`;
    const pre = $('#ex-result');
    pre.hidden = false;
    pre.textContent = (res.extracted || []).join('\n');
    toast(`Extracted ${res.count} file(s).`, 'ok');
  } catch (e) {
    toast(e.message, 'error', 7000);
    $('#ex-run-meta').textContent = e.message;
  } finally {
    setBtnBusy(btn, false);
    if (state.extractList) $('#btn-ex-run').disabled = !state.extractList.files.length;
  }
}

/* ------------------------------------------------------------------ map (TK Map) */

async function loadMap() {
  state.map = await api('/api/map/status');
  renderMap();
}

function renderMap() {
  const m = state.map;
  if (!m) return;
  const pill = $('#map-pill');
  pill.className = `pill ${m.reachable ? 'pill-ok' : 'pill-err'}`;
  pill.textContent = m.reachable ? 'TK Map online' : 'TK Map offline';
  const open = $('#map-open-link');
  if (open) open.href = m.url;
  const input = $('#map-url');
  if (input && document.activeElement !== input) input.value = m.url;
  const launch = $('#map-launch');
  if (launch) launch.textContent = m.launchCommand;

  const srv = $('#map-server');
  srv.innerHTML =
    kvRow('Viewer URL', `<span class="mono">${esc(m.url)}</span>`) +
    kvRow('Reachable', m.reachable
      ? `<span class="tag tag-jade">yes</span>${m.httpStatus ? ` <span class="muted">HTTP ${m.httpStatus}</span>` : ''}`
      : `<span class="tag tag-err">no</span>${m.error ? `<br><span class="muted">${esc(m.error)}</span>` : ''}`) +
    kvRow('tk-map repo', m.repoExists
      ? `<span class="tag tag-jade">found</span> <span class="muted">${esc(m.repoDir)}</span>`
      : `<span class="tag tag-warn">not found</span><br><span class="muted">expected at ${esc(m.repoDir)}</span>`);

  const bun = $('#map-bundle');
  if (m.bundleExists && m.bundle) {
    const b = m.bundle;
    bun.innerHTML =
      kvRow('Bundle folder', `<span class="muted">${esc(m.bundleDir)}</span>`) +
      kvRow('Title', esc(b.title || '—')) +
      kvRow('Built', esc(b.builtAt ? new Date(b.builtAt).toLocaleString() : '—')) +
      kvRow('Size', fmtBytes(b.sizeBytes)) +
      kvRow('3D terrain', b.hasTerrain
        ? `<span class="tag tag-jade">yes</span> <span class="muted">${esc(String(b.terrainMeshes || 0))} meshes · ${Number(b.terrainTriangles || 0).toLocaleString()} tris</span>`
        : '<span class="tag tag-muted">not included</span>') +
      kvRow('Terrain textures', b.hasTextures
        ? `<span class="tag tag-jade">yes</span> <span class="muted">${Number(b.textureLayers || 0)} base-colour layers</span>`
        : '<span class="tag tag-muted">not included</span>') +
      kvRow('Material maps', b.hasMaterial
        ? `<span class="tag tag-jade">yes</span> <span class="muted">${Number(b.materialLayers || 0)} layers · normal + roughness + occlusion</span>`
        : '<span class="tag tag-muted">not included</span>') +
      kvRow('Seasonal snow', b.hasSnow
        ? `<span class="tag tag-jade">yes</span> <span class="muted">${Number(b.snowSeasons || 0)} season masks + snow albedo</span>`
        : '<span class="tag tag-muted">not included</span>') +
      kvRow('Detail tile', b.hasDetail
        ? `<span class="tag tag-jade">yes</span> <span class="muted">${Number(b.detailSize || 0)}px macro overlay</span>`
        : '<span class="tag tag-muted">not included</span>') +
      kvRow('Starting factions', b.hasStartpos
        ? `<span class="tag tag-jade">yes</span> <span class="muted">${Number(b.factionCount || 0)} factions · ${Number(b.ownedRegions || 0)} regions owned</span>`
        : '<span class="tag tag-muted">not included</span>') +
      kvRow('Historical characters', b.hasStartpos
        ? `<span class="tag tag-jade">yes</span> <span class="muted">${Number(b.characterCount || 0)} on map</span>`
        : '<span class="tag tag-muted">not included</span>') +
      kvRow('Region details', b.hasStartpos
        ? `<span class="tag tag-jade">yes</span> <span class="muted">${Number(b.buildingCount || 0)} buildings · ${Number(b.traitCount || 0)} traits</span>`
        : '<span class="tag tag-muted">not included</span>') +
      kvRow('Vegetation', b.hasVegetation
        ? `<span class="tag tag-jade">yes</span> <span class="muted">${Number(b.vegetationInstances || 0).toLocaleString()} instances · ${Number(b.vegetationTypes || 0)} types · ${Number(b.vegetationTriangles || 0).toLocaleString()} tris${Number(b.seasonalTreeAtlases || 0) ? ` · ${Number(b.seasonalTreeAtlases)} seasonal atlases` : ''}</span>`
        : '<span class="tag tag-muted">not included</span>') +
      kvRow('3D settlements', b.hasSettlement3d
        ? `<span class="tag tag-jade">yes</span> <span class="muted">${Number(b.settlementSites || 0)} settlements · ${Number(b.settlementInstances || 0).toLocaleString()} instances · ${Number(b.settlementModels || 0)} models / ${Number(b.settlementParts || 0)} parts · ${Number(b.settlementTriangles || 0).toLocaleString()} tris</span>`
        : '<span class="tag tag-muted">not included</span>') +
      kvRow('District buildings', Number(b.settlementSlotBuildings || 0) > 0
        ? `<span class="tag tag-jade">yes</span> <span class="muted">${Number(b.settlementSlotBuildings || 0)} placed at slot anchors · ${Number(b.settlementSlotInstances || 0).toLocaleString()} instances · ${Number(b.settlementSlotTriangles || 0).toLocaleString()} tris${Number(b.settlementSlotBuildingsSkipped || 0) ? ` · ${Number(b.settlementSlotBuildingsSkipped)} skipped` : ''}</span>`
        : '<span class="tag tag-muted">not included</span>') +
      kvRow('Empty-slot filler props', Number(b.settlementFillerSlots || 0) > 0
        ? `<span class="tag tag-jade">yes</span> <span class="muted">${Number(b.settlementFillerSlots || 0)} filled anchors · ${Number(b.settlementFillerInstances || 0).toLocaleString()} instances · ${Number(b.settlementFillerTriangles || 0).toLocaleString()} tris${Number(b.settlementFillerSlotsSkipped || 0) ? ` · ${Number(b.settlementFillerSlotsSkipped)} skipped` : ''}</span>`
        : '<span class="tag tag-muted">not included</span>') +
      kvRow('Illustrated raster', b.hasRaster ? '<span class="tag tag-jade">yes</span>' : '<span class="tag tag-muted">no</span>');
  } else {
    bun.innerHTML = kvRow('Bundle folder', `<span class="muted">${esc(m.bundleDir)}</span>`) +
      `<div class="banner banner-warn" style="margin-top:10px"><strong>No map bundle built yet.</strong> Build one with <code>tk-map</code> (see its README): <code>npm run bundle:3k -- --hex … --out ${esc(m.bundleDir)}</code>.</div>`;
  }

  const frame = $('#map-frame');
  const empty = $('#map-frame-empty');
  if (m.reachable) {
    if (state.mapFrameUrl !== m.url) { frame.src = m.url; state.mapFrameUrl = m.url; }
    empty.classList.add('hidden');
  } else {
    frame.removeAttribute('src');
    state.mapFrameUrl = null;
    empty.classList.remove('hidden');
    empty.innerHTML = `<div><strong>TK Map is not running at ${esc(m.url)}</strong><br>Start the viewer from the <code>tk-map</code> repo:<br><span class="codeblock" style="display:inline-block;text-align:left;margin-top:10px">${esc(m.launchCommand)}</span><br>then press <strong>Refresh</strong>. (Build a bundle first if the folder shown above is missing.)</div>`;
  }
}

async function saveMapUrl(btn) {
  const url = ($('#map-url').value || '').trim();
  if (!url) { toast('Enter the TK Map viewer URL.', 'warn'); return; }
  setBtnBusy(btn, true, 'Checking…');
  try {
    state.map = await api('/api/map/url', { url });
    $('#map-url').blur();
    renderMap();
    toast(state.map.reachable ? 'Saved — TK Map is online.' : 'URL saved, but TK Map is not reachable yet.', state.map.reachable ? 'ok' : 'warn');
  } catch (e) {
    toast(e.message, 'error', 7000);
  } finally {
    setBtnBusy(btn, false);
  }
}

async function refreshMap(btn) {
  setBtnBusy(btn, true, 'Checking…');
  try {
    state.map = await api('/api/map/status');
    renderMap();
  } catch (e) {
    toast(e.message, 'error', 7000);
  } finally {
    setBtnBusy(btn, false);
  }
}

/* ------------------------------------------------------------------ help */

async function loadHelp() {
  if (!state.status) await pollStatus(false);
  renderHelpPaths();
}

function renderHelpPaths() {
  const s = state.status;
  const host = $('#help-paths');
  if (!s || !host) return;
  const p = s.paths, e = s.env;
  host.innerHTML =
    kvRow('Config file', esc(p.configFile)) +
    kvRow('App data', esc(p.appDataRoot)) +
    kvRow('Patches', esc(p.patchesDir)) +
    kvRow('Exports', esc(p.exportsDir)) +
    kvRow('Backups', esc(p.backupsDir)) +
    kvRow('Work dir', esc(p.workDir)) +
    kvRow('App log', esc(p.logFile)) +
    kvRow('RPFM server log', esc(p.rpfmServerLog)) +
    kvRow('user.script.txt', esc(e.userScriptPath)) +
    kvRow('RPFM settings', esc(p.rpfmSettingsFile));
}

/* ------------------------------------------------------------------ init */

function init() {
  $$('.nav-item').forEach((b) => b.addEventListener('click', () => showTab(b.dataset.tab)));
  $('#btn-reconnect').addEventListener('click', (e) => reconnectRpfm(e.currentTarget));
  $('#btn-reconnect-help').addEventListener('click', (e) => reconnectRpfm(e.currentTarget));
  $('#btn-cache-help').addEventListener('click', (e) => regenerateCache(e.currentTarget, $('#help-maint-meta')));

  // dashboard delegation
  $('#dash-content').addEventListener('click', (e) => {
    const go = e.target.closest('[data-goto]');
    if (go) { showTab(go.dataset.goto); return; }
    const act = e.target.closest('[data-dash-action]');
    if (!act) return;
    if (act.dataset.dashAction === 'reconnect') reconnectRpfm(act);
    if (act.dataset.dashAction === 'cache') regenerateCache(act, null);
  });

  // mods
  $('#order-list').addEventListener('click', (e) => {
    const btn = e.target.closest('[data-order-action]');
    if (!btn) return;
    const i = Number(btn.dataset.i), a = btn.dataset.orderAction, d = state.orderDraft;
    if (a === 'up' && i > 0) { [d[i - 1], d[i]] = [d[i], d[i - 1]]; }
    else if (a === 'down' && i < d.length - 1) { [d[i + 1], d[i]] = [d[i], d[i + 1]]; }
    else if (a === 'remove') { d.splice(i, 1); }
    updateOrderDirty(); renderMods();
  });
  $('#btn-add-top').addEventListener('click', () => {
    const sel = $('#mod-add-select');
    if (!sel.value) return;
    state.orderDraft.unshift(sel.value);
    updateOrderDirty(); renderMods();
  });
  $('#btn-reset-order').addEventListener('click', () => {
    if (!state.mods) return;
    state.orderDraft = [...state.mods.loadOrder];
    state.orderDirty = false; renderMods();
  });
  $('#btn-save-order').addEventListener('click', (e) => saveLoadOrder(e.currentTarget));
  $('#mods-filter').addEventListener('input', renderPackTables);

  // doctor
  $('#doctor-packs').addEventListener('change', (e) => {
    const cb = e.target.closest('input[data-doc-path]');
    if (!cb) return;
    if (cb.checked) state.doctorSelected.add(cb.dataset.docPath); else state.doctorSelected.delete(cb.dataset.docPath);
    updateDoctorCount();
  });
  $('#doctor-presets').addEventListener('click', (e) => {
    const btn = e.target.closest('[data-preset]');
    if (btn) applyDoctorPreset(btn.dataset.preset);
  });
  $('#btn-doctor-run').addEventListener('click', (e) => runDoctor(e.currentTarget));
  $('#doctor-summary').addEventListener('click', (e) => {
    const lv = e.target.closest('[data-chip-level]');
    if (lv) { state.doctorFilters.level = lv.dataset.chipLevel; renderDoctorResult(); return; }
    const tp = e.target.closest('[data-chip-type]');
    if (tp) { const t = tp.dataset.chipType; state.doctorFilters.type = state.doctorFilters.type === t ? '' : t; renderDoctorResult(); }
  });

  // loc fixer
  $('#loc-form').addEventListener('submit', (e) => { e.preventDefault(); runLocSearch($('#btn-loc-search')); });
  $('#loc-table').addEventListener('click', (e) => {
    const btn = e.target.closest('[data-loc-edit]');
    if (btn) openFixModal(Number(btn.dataset.locEdit));
  });
  $('#modal-root').addEventListener('click', (e) => { if (e.target.id === 'modal-root') closeModal(); });
  document.addEventListener('keydown', (e) => { if (e.key === 'Escape') closeModal(); });

  // extract
  $('#btn-ex-list').addEventListener('click', (e) => listExtractFiles(e.currentTarget));
  $('#btn-ex-run').addEventListener('click', (e) => runExtract(e.currentTarget));

  // map (TK Map)
  $('#btn-map-refresh').addEventListener('click', (e) => refreshMap(e.currentTarget));
  $('#btn-map-save').addEventListener('click', (e) => saveMapUrl(e.currentTarget));
  $('#btn-map-copy').addEventListener('click', async () => {
    const cmd = (state.map && state.map.launchCommand) || '';
    try { await navigator.clipboard.writeText(cmd); toast('Command copied.', 'ok'); }
    catch { toast('Could not copy — select the command manually.', 'warn'); }
  });
  $('#map-url').addEventListener('keydown', (e) => { if (e.key === 'Enter') saveMapUrl($('#btn-map-save')); });

  showTab('dashboard');
  pollStatus(false);

  // keep the topbar pill fresh without hammering the backend
  setInterval(() => { if (!document.hidden) pollStatus(true); }, 7000);
  document.addEventListener('visibilitychange', () => { if (!document.hidden) pollStatus(true); });
}

document.addEventListener('DOMContentLoaded', init);
