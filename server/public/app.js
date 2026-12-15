(() => {
  let ws = null;
  let pingTimer = null;
  let lastState = null;
  let soundEnabled = true;
  let modMenuEnabled = true;
  let activeChaos = {};
  let checklistState = null;
  let audioCtx = null;

  // Mapa ao vivo
  let map = null;
  let planeMarker = null;
  let trailLine = null;
  let planLine = null;
  let planMarkers = [];
  let rwyMarker = null;
  let trailCoords = [];
  let flightPlanData = null;
  let hasCenteredOnce = false;

  const $ = id => document.getElementById(id);

  const roomInput = $('roomInput');
  const nameInput = $('nameInput');
  const connectBtn = $('connectBtn');
  const soundToggleBtn = $('soundToggleBtn');
  const toggleDrawerBtn = $('toggleDrawerBtn');
  const closeDrawerBtn = $('closeDrawerBtn');
  const modDrawer = $('modDrawer');
  const drawerBackdrop = $('drawerBackdrop');
  const btnModLock = $('btnModLock');
  const pingBadge = $('pingBadge');
  const hzBadge = $('hzBadge');
  const roomCodeBadge = $('roomCodeBadge');
  const mismatchAlert = $('mismatchAlert');
  const crewList = $('crewList');
  const swapControlBtn = $('swapControlBtn');
  const forceResyncBtn = $('forceResyncBtn');
  const logBox = $('logBox');
  const chatInput = $('chatInput');

  const interactiveControls = Array.from(document.querySelectorAll(
    '.deck-card button, .deck-card select, #forceResyncBtn, #btnModLock, .mod-drawer [data-mod]'
  )).filter(el => !el.classList.contains('tab') && el.id !== 'btnMapCenter' && el.id !== 'approachPresetSelect');

  const MAG_LABELS = ['OFF', 'R', 'L', 'BOTH'];

  function escapeHtml(str) {
    return String(str || '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;');
  }

  // Abas
  document.querySelectorAll('.tab').forEach(btn => {
    btn.addEventListener('click', () => {
      document.querySelectorAll('.tab').forEach(t => t.classList.remove('active'));
      document.querySelectorAll('.tab-panel').forEach(p => p.classList.remove('active'));
      btn.classList.add('active');
      $(`tab-${btn.dataset.tab}`).classList.add('active');
      if (btn.dataset.tab === 'map') {
        initMapIfNeeded();
        setTimeout(() => { if (map) map.invalidateSize(); }, 60);
      }
    });
  });

  // Gaveta Mod Menu
  function setDrawerOpen(open) {
    modDrawer.classList.toggle('open', open);
    modDrawer.setAttribute('aria-hidden', open ? 'false' : 'true');
    drawerBackdrop.classList.toggle('hidden', !open);
  }
  toggleDrawerBtn.addEventListener('click', () => setDrawerOpen(!modDrawer.classList.contains('open')));
  closeDrawerBtn.addEventListener('click', () => setDrawerOpen(false));
  drawerBackdrop.addEventListener('click', () => setDrawerOpen(false));

  function playCue(kind) {
    if (!soundEnabled) return;
    try {
      if (!audioCtx) audioCtx = new (window.AudioContext || window.webkitAudioContext)();
      if (audioCtx.state === 'suspended') audioCtx.resume();
      const now = audioCtx.currentTime;
      const notes = kind === 'MOD' ? [660, 880] : [440, 587, 784];
      notes.forEach((freq, i) => {
        const osc = audioCtx.createOscillator();
        const gain = audioCtx.createGain();
        osc.type = 'sine';
        osc.frequency.setValueAtTime(freq, now + i * 0.08);
        gain.gain.setValueAtTime(0.08, now + i * 0.08);
        gain.gain.exponentialRampToValueAtTime(0.001, now + i * 0.08 + 0.15);
        osc.connect(gain);
        gain.connect(audioCtx.destination);
        osc.start(now + i * 0.08);
        osc.stop(now + i * 0.08 + 0.16);
      });
    } catch (_) {}
  }

  function appendLog(text) {
    const time = new Date().toLocaleTimeString('pt-BR');
    const line = document.createElement('div');
    line.textContent = `[${time}] ${text}`;
    logBox.appendChild(line);
    logBox.scrollTop = logBox.scrollHeight;
  }

  function send(obj) {
    if (ws && ws.readyState === WebSocket.OPEN) ws.send(JSON.stringify(obj));
  }
  function sendPatch(key, value) { send({ type: 'SYS_PATCH', changes: [{ k: key, v: Math.round(value) }] }); }
  function sendCmd(command, value = 0) { send({ type: 'COMMAND', command, value }); }
  function setControlsEnabled(enabled) { interactiveControls.forEach(el => { el.disabled = !enabled; }); }

  function formatBcdFreq(bcd) {
    if (!bcd || bcd <= 0) return '---.--';
    const hex = Number(bcd).toString(16).padStart(4, '0');
    return `1${hex.slice(0, 2)}.${hex.slice(2, 4)}`;
  }
  function parseFreqToBcd(str) {
    const clean = String(str || '').trim().replace(',', '.');
    const match = clean.match(/^1(\d{2})\.(\d{2})/);
    return match ? parseInt(`${match[1]}${match[2]}`, 16) : null;
  }
  function formatBcoSquawk(bco) { return Number(bco || 0).toString(16).padStart(4, '0'); }
  function parseSquawkToBco(str) {
    const clean = String(str || '').trim();
    return /^[0-7]{4}$/.test(clean) ? parseInt(clean, 16) : null;
  }
  function formatZulu(sec) {
    if (!Number.isFinite(sec)) return '--:--Z';
    const total = Math.floor(sec);
    const h = Math.floor(total / 3600) % 24;
    const m = Math.floor((total % 3600) / 60);
    return `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')}Z`;
  }
  function setCenterBar(el, val) {
    const c = Math.max(-1, Math.min(1, val || 0));
    el.style.left = c >= 0 ? '50%' : `${(1 + c) * 50}%`;
    el.style.width = `${Math.abs(c) * 50}%`;
  }
  function setLinearBar(el, pct) {
    el.style.left = '0%';
    el.style.width = `${Math.max(0, Math.min(100, pct || 0))}%`;
  }

  // ===========================================================================
  // MAPA AO VIVO (Leaflet + Fallback Offline Canvas)
  // ===========================================================================
  function buildPlaneIcon(hdg) {
    const rot = Math.round(hdg || 0);
    return L.divIcon({
      className: 'plane-icon-wrap',
      html: `<div style="width:24px;height:24px;display:flex;align-items:center;justify-content:center;transform:rotate(${rot}deg);color:#34d399;font-size:18px;font-weight:900;text-shadow:0 0 6px #000;">▲</div>`,
      iconSize: [24, 24],
      iconAnchor: [12, 12]
    });
  }

  function initMapIfNeeded() {
    if (map) return;
    if (typeof L === 'undefined') {
      $('liveMap').classList.add('hidden');
      $('fallbackMapCanvas').classList.remove('hidden');
      drawFallbackCanvas();
      return;
    }

    map = L.map('liveMap', { zoomControl: true }).setView([-15.79, -47.88], 5);
    const osmDark = L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
      attribution: '&copy; OpenStreetMap',
      className: 'osm-dark-tiles',
      maxZoom: 19
    }).addTo(map);
    const esriSat = L.tileLayer('https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}', {
      attribution: '&copy; Esri',
      maxZoom: 18
    });
    L.control.layers({ 'Mapa Escuro': osmDark, 'Satelite': esriSat }).addTo(map);

    trailLine = L.polyline(trailCoords, { color: '#3b82f6', weight: 3, opacity: 0.85 }).addTo(map);
    planLine = L.polyline([], { color: '#f59e0b', weight: 2.5, dashArray: '6, 6' }).addTo(map);

    map.on('click', (e) => {
      const lat = Number(e.latlng.lat.toFixed(5));
      const lon = Number(e.latlng.lng.toFixed(5));
      $('apLat').value = lat;
      $('apLon').value = lon;
      if (rwyMarker) map.removeLayer(rwyMarker);
      rwyMarker = L.circleMarker([lat, lon], { radius: 6, color: '#f59e0b', fillColor: '#f59e0b', fillOpacity: 0.7 }).addTo(map);
      appendLog(`Cabeceira marcada no mapa: ${lat}, ${lon}`);
    });

    if (flightPlanData) drawFlightPlanOnMap(flightPlanData);
    if (lastState) updateMapPosition(lastState);
  }

  function drawFlightPlanOnMap(plan) {
    flightPlanData = plan;
    if (!map) return;
    planMarkers.forEach(m => map.removeLayer(m));
    planMarkers = [];
    if (!plan || !Array.isArray(plan.waypoints) || plan.waypoints.length === 0) {
      planLine.setLatLngs([]);
      return;
    }
    const coords = plan.waypoints.map(w => [w.lat, w.lon]);
    planLine.setLatLngs(coords);
    for (const w of plan.waypoints) {
      const mk = L.circleMarker([w.lat, w.lon], { radius: 4, color: '#fbbf24', fillOpacity: 0.9 })
        .bindTooltip(w.id || 'WPT')
        .addTo(map);
      planMarkers.push(mk);
    }
    map.fitBounds(L.latLngBounds(coords), { padding: [25, 25] });
  }

  function updateMapPosition(s) {
    if (!Number.isFinite(s.lat) || !Number.isFinite(s.lon)) return;
    $('mapCoordsBadge').textContent = `Lat: ${s.lat.toFixed(4)} | Lon: ${s.lon.toFixed(4)}`;

    const lastPt = trailCoords[trailCoords.length - 1];
    if (!lastPt || Math.abs(lastPt[0] - s.lat) > 0.0005 || Math.abs(lastPt[1] - s.lon) > 0.0005) {
      trailCoords.push([s.lat, s.lon]);
      if (trailCoords.length > 600) trailCoords.shift();
    }

    if (typeof L === 'undefined') {
      drawFallbackCanvas();
      return;
    }
    if (!map) return;

    if (!planeMarker) {
      planeMarker = L.marker([s.lat, s.lon], { icon: buildPlaneIcon(s.hdg) }).addTo(map);
    } else {
      planeMarker.setLatLng([s.lat, s.lon]);
      planeMarker.setIcon(buildPlaneIcon(s.hdg));
    }
    trailLine.setLatLngs(trailCoords);

    if (!hasCenteredOnce) {
      map.setView([s.lat, s.lon], 10);
      hasCenteredOnce = true;
    }
  }

  function drawFallbackCanvas() {
    const cv = $('fallbackMapCanvas');
    if (cv.classList.contains('hidden')) return;
    const ctx = cv.getContext('2d');
    cv.width = cv.clientWidth || 600;
    cv.height = cv.clientHeight || 310;
    ctx.fillStyle = '#090d14';
    ctx.fillRect(0, 0, cv.width, cv.height);
    ctx.strokeStyle = '#1f2937';
    for (let x = 0; x < cv.width; x += 40) { ctx.beginPath(); ctx.moveTo(x, 0); ctx.lineTo(x, cv.height); ctx.stroke(); }
    for (let y = 0; y < cv.height; y += 40) { ctx.beginPath(); ctx.moveTo(0, y); ctx.lineTo(cv.width, y); ctx.stroke(); }
    ctx.fillStyle = '#34d399';
    ctx.font = '12px monospace';
    ctx.fillText('Mapa Offline (sem internet para tiles Leaflet)', 12, 22);
    if (lastState) {
      ctx.fillText(`POS: ${lastState.lat.toFixed(4)}, ${lastState.lon.toFixed(4)} | HDG ${Math.round(lastState.hdg)}`, 12, 42);
    }
  }

  function parseFsxPlnXml(xmlText) {
    const doc = new DOMParser().parseFromString(xmlText, 'text/xml');
    const title = doc.querySelector('Title')?.textContent || 'Plano de Voo FSX';
    const wpts = [];
    doc.querySelectorAll('ATCWaypoint').forEach(node => {
      const id = node.getAttribute('id') || 'WPT';
      const posTxt = node.querySelector('WorldPosition')?.textContent || '';
      const parsed = parseWorldPosition(posTxt);
      if (parsed) wpts.push({ id, lat: parsed.lat, lon: parsed.lon });
    });
    return { title, waypoints: wpts };
  }

  function parseWorldPosition(str) {
    // Ex: S23° 26' 8.16",W46° 28' 23.16",+002461.00
    const m = String(str).match(/([NS])(\d+)°\s*(\d+)'\s*([\d.]+)"\s*,\s*([EW])(\d+)°\s*(\d+)'\s*([\d.]+)"/i);
    if (!m) return null;
    let lat = Number(m[2]) + Number(m[3]) / 60 + Number(m[4]) / 3600;
    if (m[1].toUpperCase() === 'S') lat = -lat;
    let lon = Number(m[6]) + Number(m[7]) / 60 + Number(m[8]) / 3600;
    if (m[5].toUpperCase() === 'W') lon = -lon;
    return { lat, lon };
  }

  // ===========================================================================
  // CHECKLIST ADAPTAVEL
  // ===========================================================================
  function renderChecklist(msg) {
    checklistState = msg;
    const select = $('checklistSelect');
    const templates = msg.templates || [];
    const active = msg.activeTemplate;
    const checked = msg.checked || {};

    select.innerHTML = templates.map(t =>
      `<option value="${escapeHtml(t.id)}" ${active && active.id === t.id ? 'selected' : ''}>${escapeHtml(t.name)} (${t.totalItems})</option>`
    ).join('');

    $('btnChecklistAuto').textContent = `Auto-Check: ${msg.autoCheckEnabled ? 'ON' : 'OFF'}`;
    $('btnChecklistAuto').classList.toggle('on', Boolean(msg.autoCheckEnabled));

    const done = msg.doneCount || 0;
    const total = msg.totalCount || 0;
    const pct = total > 0 ? Math.round((done / total) * 100) : 0;

    $('checklistTitle').textContent = active ? active.name : 'Sem checklist';
    $('checklistCounter').textContent = `${done} / ${total} (${pct}%)`;
    $('checklistBar').style.width = `${pct}%`;

    const body = $('checklistBody');
    if (!active || !Array.isArray(active.phases)) {
      body.innerHTML = '<div class="empty">Nenhuma checklist disponivel.</div>';
      return;
    }

    body.innerHTML = active.phases.map(phase => {
      const itemsHtml = (phase.items || []).map(it => {
        const state = checked[it.id];
        const isDone = Boolean(state);
        const tag = isDone
          ? `<span class="cl-meta">${escapeHtml(state.by || 'OK')}</span>`
          : (it.autoCheck ? '<span class="cl-meta auto">AUTO</span>' : '');
        return `
          <div class="cl-item ${isDone ? 'done' : ''}" data-cl-item="${escapeHtml(it.id)}">
            <div class="cl-box">${isDone ? '✓' : ''}</div>
            <div class="cl-text">${escapeHtml(it.text)}</div>
            ${tag}
          </div>
        `;
      }).join('');

      const pDone = (phase.items || []).filter(it => checked[it.id]).length;
      return `
        <div class="cl-phase">
          <div class="cl-phase-head">
            <span>${escapeHtml(phase.name)}</span>
            <span class="mono">${pDone}/${(phase.items || []).length}</span>
          </div>
          ${itemsHtml}
        </div>
      `;
    }).join('');
  }

  // ===========================================================================
  // CREW, MOD MENU v2 & TELEMETRIA
  // ===========================================================================
  function updateChaosButtons() {
    btnModLock.textContent = `Mod Menu: ${modMenuEnabled ? 'LIBERADO' : 'TRAVADO'}`;
    btnModLock.classList.toggle('on', modMenuEnabled);

    const mapToggles = [
      ['modAfterburner', 'TOGGLE_AFTERBURNER', 'Foguete Infinito'],
      ['modZeroG', 'TOGGLE_ZERO_G', 'Gravidade Zero'],
      ['modLunarG', 'TOGGLE_LUNAR_G', 'Gravidade Lunar'],
      ['modTurbulence', 'TOGGLE_TURBULENCE', 'Furacao / Caos'],
      ['modDisco', 'TOGGLE_DISCO', 'Festa das Luzes']
    ];
    for (const [elId, key, label] of mapToggles) {
      const on = Boolean(activeChaos[key]);
      $(elId).textContent = `${label}: ${on ? 'ON' : 'OFF'}`;
      $(elId).classList.toggle('active', on);
    }
  }

  function renderCrew(msg) {
    const bridges = msg.bridges || [];
    modMenuEnabled = msg.modMenuEnabled !== false;
    activeChaos = msg.activeChaos || {};

    roomCodeBadge.textContent = `Sala ${msg.room} · ${bridges.length} FSX`;
    mismatchAlert.classList.toggle('hidden', !msg.aircraftMismatch);

    swapControlBtn.disabled = bridges.length < 2;
    setControlsEnabled(bridges.length > 0);
    updateChaosButtons();

    if (bridges.length === 0) {
      crewList.innerHTML = '<div class="empty">Nenhum FSX conectado nesta sala ainda. Inicie o FsxCoPilotBridge.exe.</div>';
      return;
    }

    crewList.innerHTML = bridges.map(b => {
      const isPf = b.role === 'PF';
      return `
        <div class="crew-item ${isPf ? 'pf' : ''}">
          <div style="min-width:0;">
            <div><strong>${escapeHtml(b.callsign)}</strong></div>
            <div class="muted" style="font-size:11px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${escapeHtml(b.aircraft)}</div>
          </div>
          <div style="display:flex;flex-wrap:wrap;gap:5px;justify-content:flex-end;flex-shrink:0;">
            ${!b.simConnected ? '<span class="role-tag warn">SEM FSX</span>' : ''}
            <span class="role-tag ${isPf ? 'pf' : 'pm'}">${isPf ? 'PF · MANCHE + MANETES' : 'PM · SISTEMAS LIVRES'}</span>
          </div>
        </div>
      `;
    }).join('');
  }

  function renderLandingReport(td) {
    if (!td) return;
    const box = $('landingReportBox');
    box.textContent = `ULTIMO POUSO: ${td.vs} fpm | ${td.gForce} G | Bank ${td.bank}° | ${td.ias} kt — ${td.rating}`;
    box.classList.remove('hidden');
  }

  function renderTelemetry(s) {
    lastState = s;
    hzBadge.textContent = `TX: ${s.txHz || 0} Hz`;
    $('aircraftBadge').textContent = s.title || 'Aguardando aeronave...';
    $('groundBadge').textContent = s.onGround ? 'NO SOLO' : 'EM VOO';

    $('mIas').textContent = `${Math.round(s.ias || 0)} kt`;
    $('mGs').textContent = `${Math.round(s.gs || 0)} / .${String(Math.round((s.mach || 0) * 100)).padStart(2, '0')}`;
    $('mAlt').textContent = `${Math.round(s.alt || 0)} ft`;
    $('mAgl').textContent = `${Math.round(s.agl || 0)} ft`;
    $('mHdg').textContent = `${String(Math.round(((s.hdg || 0) % 360 + 360) % 360)).padStart(3, '0')} deg`;
    $('mVs').textContent = `${Math.round(s.vs || 0)} fpm`;
    $('mAtt').textContent = `${(s.pitch || 0).toFixed(1)} / ${(s.bank || 0).toFixed(1)}`;
    $('mGforce').textContent = `${(s.gForce || 1).toFixed(2)} G`;
    $('mQnhZulu').textContent = `${Math.round(s.qnhMb || 1013)} / ${formatZulu(s.zuluSec)}`;

    updateMapPosition(s);

    $('apStatusBadge').textContent = `AP: ${s.apMaster ? 'ENGAGED' : 'OFF'}`;
    $('btnApMaster').textContent = `AP Master: ${s.apMaster ? 'ON' : 'OFF'}`;
    $('btnApMaster').classList.toggle('on', Boolean(s.apMaster));
    $('btnFd').textContent = `Flight Dir: ${s.apFd ? 'ON' : 'OFF'}`;
    $('btnFd').classList.toggle('on', Boolean(s.apFd));
    $('btnAtArm').textContent = `A/T Arm: ${s.apAtArm ? 'ON' : 'OFF'}`;
    $('btnAtArm').classList.toggle('on', Boolean(s.apAtArm));
    $('btnApNav').classList.toggle('on', Boolean(s.apNav1));
    $('btnApApr').classList.toggle('on', Boolean(s.apApr));
    $('btnApYd').classList.toggle('on', Boolean(s.apYd));

    $('btnApHdg').classList.toggle('on', Boolean(s.apHdgLock));
    $('valApHdg').textContent = `${String(Math.round(s.apHdgBug || 0)).padStart(3, '0')} deg`;
    $('btnApAlt').classList.toggle('on', Boolean(s.apAltLock));
    $('valApAlt').textContent = `${Math.round(s.apAltBug || 0)} ft`;
    $('btnApVs').classList.toggle('on', Boolean(s.apVsLock));
    $('valApVs').textContent = `${Math.round(s.apVsBug || 0)} fpm`;
    $('btnApSpd').classList.toggle('on', Boolean(s.apSpdLock));
    $('valApSpd').textContent = `${Math.round(s.apSpdBug || 0)} kt`;
    $('btnApMach').classList.toggle('on', Boolean(s.apMachLock));
    $('valApMach').textContent = `.${String(Math.round((s.apMachBug || 0) * 100)).padStart(2, '0')}`;

    $('txtElv').textContent = `${Math.round((s.elv || 0) * 100)}%`; setCenterBar($('barElv'), s.elv);
    $('txtAil').textContent = `${Math.round((s.ail || 0) * 100)}%`; setCenterBar($('barAil'), s.ail);
    $('txtRud').textContent = `${Math.round((s.rud || 0) * 100)}%`; setCenterBar($('barRud'), s.rud);
    const trimDeg = (s.trim || 0) * (180 / Math.PI);
    $('txtTrim').textContent = `${trimDeg.toFixed(1)} deg`; setCenterBar($('barTrim'), trimDeg / 15);

    $('txtThr').textContent = `${Math.round(s.thr1 || 0)}% / ${Math.round(s.thr2 || 0)}%`; setLinearBar($('barThr1'), s.thr1);
    $('txtThr34').textContent = `${Math.round(s.thr3 || 0)}% / ${Math.round(s.thr4 || 0)}%`; setLinearBar($('barThr2'), s.thr2);
    $('txtProp').textContent = `${Math.round(s.prop1 || 0)}% / ${Math.round(s.prop2 || 0)}%`; setLinearBar($('barProp1'), s.prop1);
    $('txtMix').textContent = `${Math.round(s.mix1 || 0)}% / ${Math.round(s.mix2 || 0)}%`; setLinearBar($('barMix1'), s.mix1);

    $('btnFuelPump1').classList.toggle('on', Boolean(s.fuelPump1));
    $('btnFuelPump2').classList.toggle('on', Boolean(s.fuelPump2));
    $('btnFuelValve1').classList.toggle('on', Boolean(s.fuelValve1));
    $('btnFuelValve2').classList.toggle('on', Boolean(s.fuelValve2));
    $('btnStarter1').classList.toggle('on', Boolean(s.starter1));
    $('btnStarter2').classList.toggle('on', Boolean(s.starter2));
    $('btnMag1').textContent = `Mag 1: ${MAG_LABELS[s.mag1 || 0] || 'OFF'}`; $('btnMag1').classList.toggle('on', (s.mag1 || 0) > 0);
    $('btnMag2').textContent = `Mag 2: ${MAG_LABELS[s.mag2 || 0] || 'OFF'}`; $('btnMag2').classList.toggle('on', (s.mag2 || 0) > 0);
    $('btnCowlToggle').textContent = `Cowl Flaps: ${Math.round(s.cowl1 || 0)}%`; $('btnCowlToggle').classList.toggle('on', (s.cowl1 || 0) > 5);

    $('btnGear').textContent = `Trem: ${s.gear ? 'BAIXADO' : 'RECOLHIDO'}`; $('btnGear').classList.toggle('on', Boolean(s.gear));
    $('btnParkBrake').textContent = `Freio Estac.: ${s.parkBrake ? 'ON' : 'OFF'}`; $('btnParkBrake').classList.toggle('on', Boolean(s.parkBrake));
    $('btnSpoilersArm').textContent = `Spoilers Arm: ${s.spoilersArm ? 'ON' : 'OFF'}`; $('btnSpoilersArm').classList.toggle('on', Boolean(s.spoilersArm));
    $('btnSpoilersToggle').textContent = `Spoilers: ${Math.round(s.spoilers || 0)}%`; $('btnSpoilersToggle').classList.toggle('on', (s.spoilers || 0) > 5);
    $('flapsStatus').textContent = `Flaps Pos: ${s.flaps ?? 0}`;
    $('valAutoBrake').textContent = String(s.autoBrake ?? 0);

    $('valCom1Act').textContent = formatBcdFreq(s.com1Act); $('valCom1Stby').textContent = formatBcdFreq(s.com1Stby);
    $('valCom2Act').textContent = formatBcdFreq(s.com2Act); $('valCom2Stby').textContent = formatBcdFreq(s.com2Stby);
    $('valNav1Act').textContent = formatBcdFreq(s.nav1Act); $('valNav1Stby').textContent = formatBcdFreq(s.nav1Stby);
    $('valNav2Act').textContent = formatBcdFreq(s.nav2Act); $('valNav2Stby').textContent = formatBcdFreq(s.nav2Stby);
    $('valXpdr').textContent = formatBcoSquawk(s.xpdr);
    $('valObs1').textContent = `${String(Math.round(s.obs1 || 0)).padStart(3, '0')} deg`;
    $('valObs2').textContent = `${String(Math.round(s.obs2 || 0)).padStart(3, '0')} deg`;
    $('valQnh').textContent = `${(s.qnhMb || 1013.25).toFixed(1)} hPa`;

    $('btnLightNav').classList.toggle('on', Boolean(s.lNav));
    $('btnLightBeacon').classList.toggle('on', Boolean(s.lBeacon));
    $('btnLightLanding').classList.toggle('on', Boolean(s.lLand));
    $('btnLightTaxi').classList.toggle('on', Boolean(s.lTaxi));
    $('btnLightStrobe').classList.toggle('on', Boolean(s.lStrobe));
    $('btnLightPanel').classList.toggle('on', Boolean(s.lPanel));
    $('btnLightRecog').classList.toggle('on', Boolean(s.lRecog));
    $('btnLightWing').classList.toggle('on', Boolean(s.lWing));
    $('btnLightLogo').classList.toggle('on', Boolean(s.lLogo));
    $('btnLightCabin').classList.toggle('on', Boolean(s.lCabin));

    $('btnBattery').classList.toggle('on', Boolean(s.battery));
    $('btnAvionics').classList.toggle('on', Boolean(s.avionics));
    $('btnAlt1').classList.toggle('on', Boolean(s.alt1));
    $('btnAlt2').classList.toggle('on', Boolean(s.alt2));
    $('btnPitot').classList.toggle('on', Boolean(s.pitot));
    $('btnDeice').classList.toggle('on', Boolean(s.deice));
    $('btnPropDeice').classList.toggle('on', Boolean(s.propDeice));
  }

  function connect() {
    if (ws) { ws.close(); ws = null; }
    const proto = location.protocol === 'https:' ? 'wss' : 'ws';
    ws = new WebSocket(`${proto}://${location.host}/ws`);

    ws.addEventListener('open', () => {
      connectBtn.textContent = 'Reconectar';
      send({
        type: 'JOIN',
        room: roomInput.value.trim() || 'FSX01',
        callsign: nameInput.value.trim() || 'Painel',
        clientKind: 'panel'
      });
      clearInterval(pingTimer);
      pingTimer = setInterval(() => send({ type: 'PING', ts: Date.now() }), 2500);
    });

    ws.addEventListener('message', (ev) => {
      try {
        const msg = JSON.parse(ev.data);
        if (msg.type === 'PONG') pingBadge.textContent = `RTT: ${Date.now() - msg.ts} ms`;
        else if (msg.type === 'ROOM_STATE') {
          renderCrew(msg);
          if (msg.message) appendLog(msg.message);
          if (msg.soundCue) playCue(msg.soundCue);
        } else if (msg.type === 'TELEMETRY' && msg.state) renderTelemetry(msg.state);
        else if (msg.type === 'CHECKLIST_STATE') renderChecklist(msg);
        else if (msg.type === 'LANDING_REPORT') renderLandingReport(msg.touchdown);
        else if (msg.type === 'MAP_INIT') {
          trailCoords = Array.isArray(msg.trail) ? msg.trail : [];
          if (msg.flightPlan) drawFlightPlanOnMap(msg.flightPlan);
          if (msg.lastTouchdown) renderLandingReport(msg.lastTouchdown);
        } else if (msg.type === 'FLIGHT_PLAN_SET') drawFlightPlanOnMap(msg.flightPlan);
        else if (msg.type === 'CLEAR_TRAIL') {
          trailCoords = [];
          if (trailLine) trailLine.setLatLngs([]);
        } else if (msg.type === 'LOG' && msg.message) appendLog(msg.message);
      } catch (_) {}
    });

    ws.addEventListener('close', () => {
      clearInterval(pingTimer);
      roomCodeBadge.textContent = 'Desconectado';
      pingBadge.textContent = 'RTT: -- ms';
      hzBadge.textContent = 'TX: -- Hz';
      setControlsEnabled(false);
      swapControlBtn.disabled = true;
      appendLog('Conexao encerrada.');
    });
  }

  // Eventos Gerais
  connectBtn.addEventListener('click', connect);
  soundToggleBtn.addEventListener('click', () => {
    soundEnabled = !soundEnabled;
    soundToggleBtn.textContent = `Audio: ${soundEnabled ? 'ON' : 'OFF'}`;
    soundToggleBtn.classList.toggle('on', soundEnabled);
  });
  swapControlBtn.addEventListener('click', () => send({ type: 'HANDOVER' }));
  forceResyncBtn.addEventListener('click', () => send({ type: 'FORCE_RESYNC' }));

  // Eventos Checklist
  $('checklistSelect').addEventListener('change', () => {
    send({ type: 'CHECKLIST_SELECT', templateId: $('checklistSelect').value });
  });
  $('checklistBody').addEventListener('click', (ev) => {
    const row = ev.target.closest('[data-cl-item]');
    if (row) send({ type: 'CHECKLIST_TOGGLE', itemId: row.dataset.clItem });
  });
  $('btnChecklistReset').addEventListener('click', () => send({ type: 'CHECKLIST_RESET' }));
  $('btnChecklistAuto').addEventListener('click', () => {
    send({ type: 'CHECKLIST_AUTO_TOGGLE', enabled: !(checklistState && checklistState.autoCheckEnabled) });
  });
  $('btnChecklistImport').addEventListener('click', () => {
    $('checklistFileInput').value = '';
    $('checklistFileInput').click();
  });
  $('checklistFileInput').addEventListener('change', async (ev) => {
    const file = ev.target.files[0];
    if (!file) return;
    try {
      const parsed = JSON.parse(await file.text());
      send({ type: 'CHECKLIST_IMPORT', template: parsed });
    } catch (err) {
      appendLog(`Erro ao ler JSON da checklist: ${err.message}`);
    }
  });
  $('btnChecklistExport').addEventListener('click', () => {
    if (!checklistState || !checklistState.activeTemplate) return;
    const tpl = checklistState.activeTemplate;
    const blob = new Blob([JSON.stringify(tpl, null, 2)], { type: 'application/json' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `${tpl.id || 'checklist'}.json`;
    document.body.appendChild(a);
    a.click();
    a.remove();
    URL.revokeObjectURL(url);
  });

  // Eventos Mapa & Aproximacao Rapida
  $('btnMapCenter').addEventListener('click', () => {
    if (map && lastState) map.setView([lastState.lat, lastState.lon], Math.max(map.getZoom(), 11));
  });
  $('btnMapClearTrail').addEventListener('click', () => send({ type: 'CLEAR_TRAIL' }));
  $('btnImportPln').addEventListener('click', () => { $('plnFileInput').value = ''; $('plnFileInput').click(); });
  $('plnFileInput').addEventListener('change', async (ev) => {
    const file = ev.target.files[0];
    if (!file) return;
    try {
      const plan = parseFsxPlnXml(await file.text());
      if (!plan.waypoints.length) { appendLog('Nenhum waypoint valido encontrado no arquivo .pln.'); return; }
      send({ type: 'FLIGHT_PLAN_SET', flightPlan: plan });
    } catch (err) {
      appendLog(`Erro ao ler .pln: ${err.message}`);
    }
  });

  $('approachPresetSelect').addEventListener('change', () => {
    const val = $('approachPresetSelect').value;
    if (!val) return;
    const [lat, lon, elev, hdg] = val.split(',');
    $('apLat').value = lat;
    $('apLon').value = lon;
    $('apElev').value = elev;
    $('apHdg').value = hdg;
    if (map) {
      if (rwyMarker) map.removeLayer(rwyMarker);
      rwyMarker = L.circleMarker([Number(lat), Number(lon)], { radius: 6, color: '#f59e0b', fillColor: '#f59e0b', fillOpacity: 0.8 }).addTo(map);
      map.setView([Number(lat), Number(lon)], 11);
    }
  });

  $('btnLaunchApproach').addEventListener('click', () => {
    const lat = parseFloat($('apLat').value);
    const lon = parseFloat($('apLon').value);
    if (Number.isNaN(lat) || Number.isNaN(lon)) {
      appendLog('Escolha um aeroporto preset ou clique na cabeceira no mapa antes de teleportar.');
      return;
    }
    const presetOpt = $('approachPresetSelect').selectedOptions[0];
    const label = presetOpt && presetOpt.value ? presetOpt.value.split(',')[4] : `Final ${lat.toFixed(2)},${lon.toFixed(2)}`;
    send({
      type: 'FAST_APPROACH',
      lat,
      lon,
      elevFt: Number($('apElev').value) || 0,
      rwyHdg: Number($('apHdg').value) || 0,
      distNm: Number($('apDist').value) || 5,
      speedKt: Number($('apSpd').value) || 145,
      label
    });
  });

  // Mod Menu v2
  btnModLock.addEventListener('click', () => send({ type: 'SET_MOD_MENU_LOCK', enabled: !modMenuEnabled }));
  modDrawer.addEventListener('click', (e) => {
    const btn = e.target.closest('[data-mod]');
    if (!btn || btn.disabled) return;
    send({ type: 'MOD_ACTION', command: btn.dataset.mod, value: btn.dataset.val ? Number(btn.dataset.val) : 0 });
  });

  // MCP, Motores, Radios, Luzes
  $('btnApMaster').addEventListener('click', () => sendPatch('apMaster', lastState && lastState.apMaster ? 0 : 1));
  $('btnFd').addEventListener('click', () => sendPatch('apFd', lastState && lastState.apFd ? 0 : 1));
  $('btnAtArm').addEventListener('click', () => sendPatch('apAtArm', lastState && lastState.apAtArm ? 0 : 1));
  $('btnApNav').addEventListener('click', () => sendPatch('apNav1', lastState && lastState.apNav1 ? 0 : 1));
  $('btnApApr').addEventListener('click', () => sendPatch('apApr', lastState && lastState.apApr ? 0 : 1));
  $('btnApYd').addEventListener('click', () => sendPatch('apYd', lastState && lastState.apYd ? 0 : 1));
  $('btnApHdg').addEventListener('click', () => sendPatch('apHdgLock', lastState && lastState.apHdgLock ? 0 : 1));
  $('btnApAlt').addEventListener('click', () => sendPatch('apAltLock', lastState && lastState.apAltLock ? 0 : 1));
  $('btnApVs').addEventListener('click', () => sendPatch('apVsLock', lastState && lastState.apVsLock ? 0 : 1));
  $('btnApSpd').addEventListener('click', () => sendPatch('apSpdLock', lastState && lastState.apSpdLock ? 0 : 1));
  $('btnApMach').addEventListener('click', () => sendPatch('apMachLock', lastState && lastState.apMachLock ? 0 : 1));

  $('setApHdg').addEventListener('click', () => { const v = parseInt($('inApHdg').value, 10); if (!Number.isNaN(v)) sendPatch('apHdgBug', ((v % 360) + 360) % 360); });
  $('setApAlt').addEventListener('click', () => { const v = parseInt($('inApAlt').value, 10); if (!Number.isNaN(v) && v >= 0) sendPatch('apAltBug', v); });
  $('setApVs').addEventListener('click', () => { const v = parseInt($('inApVs').value, 10); if (!Number.isNaN(v)) sendPatch('apVsBug', v); });
  $('setApSpd').addEventListener('click', () => { const v = parseInt($('inApSpd').value, 10); if (!Number.isNaN(v) && v > 0) sendPatch('apSpdBug', v); });
  $('setApMach').addEventListener('click', () => { const v = parseFloat($('inApMach').value); if (!Number.isNaN(v) && v > 0) sendPatch('apMachBug', Math.round(v * 100)); });

  $('btnFuelPump1').addEventListener('click', () => sendPatch('fuelPump1', lastState && lastState.fuelPump1 ? 0 : 1));
  $('btnFuelPump2').addEventListener('click', () => sendPatch('fuelPump2', lastState && lastState.fuelPump2 ? 0 : 1));
  $('btnFuelValve1').addEventListener('click', () => sendPatch('fuelValve1', lastState && lastState.fuelValve1 ? 0 : 1));
  $('btnFuelValve2').addEventListener('click', () => sendPatch('fuelValve2', lastState && lastState.fuelValve2 ? 0 : 1));
  $('btnStarter1').addEventListener('click', () => sendPatch('starter1', lastState && lastState.starter1 ? 0 : 1));
  $('btnStarter2').addEventListener('click', () => sendPatch('starter2', lastState && lastState.starter2 ? 0 : 1));
  $('btnMag1').addEventListener('click', () => sendPatch('mag1', ((lastState ? (lastState.mag1 || 0) : 0) + 1) % 4));
  $('btnMag2').addEventListener('click', () => sendPatch('mag2', ((lastState ? (lastState.mag2 || 0) : 0) + 1) % 4));
  $('btnCowlToggle').addEventListener('click', () => {
    const next = lastState && (lastState.cowl1 || 0) > 50 ? 0 : 100;
    send({ type: 'SYS_PATCH', changes: [{ k: 'cowl1', v: next }, { k: 'cowl2', v: next }] });
  });

  $('btnGear').addEventListener('click', () => sendPatch('gear', lastState && lastState.gear ? 0 : 1));
  $('btnParkBrake').addEventListener('click', () => sendPatch('parkBrake', lastState && lastState.parkBrake ? 0 : 1));
  $('btnFlapsUp').addEventListener('click', () => sendCmd('FLAPS_DECR'));
  $('btnFlapsDown').addEventListener('click', () => sendCmd('FLAPS_INCR'));
  $('btnSpoilersArm').addEventListener('click', () => sendPatch('spoilersArm', lastState && lastState.spoilersArm ? 0 : 1));
  $('btnSpoilersToggle').addEventListener('click', () => sendPatch('spoilers', lastState && (lastState.spoilers || 0) > 10 ? 0 : 100));
  $('btnAutoBrakeDec').addEventListener('click', () => sendCmd('DECREASE_AUTOBRAKE_CONTROL'));
  $('btnAutoBrakeInc').addEventListener('click', () => sendCmd('INCREASE_AUTOBRAKE_CONTROL'));

  $('setCom1').addEventListener('click', () => { const b = parseFreqToBcd($('inCom1').value); if (b !== null) sendPatch('com1Stby', b); });
  $('swapCom1').addEventListener('click', () => sendCmd('COM_STBY_RADIO_SWAP'));
  $('setCom2').addEventListener('click', () => { const b = parseFreqToBcd($('inCom2').value); if (b !== null) sendPatch('com2Stby', b); });
  $('swapCom2').addEventListener('click', () => sendCmd('COM2_RADIO_SWAP'));
  $('setNav1').addEventListener('click', () => { const b = parseFreqToBcd($('inNav1').value); if (b !== null) sendPatch('nav1Stby', b); });
  $('swapNav1').addEventListener('click', () => sendCmd('NAV1_RADIO_SWAP'));
  $('setNav2').addEventListener('click', () => { const b = parseFreqToBcd($('inNav2').value); if (b !== null) sendPatch('nav2Stby', b); });
  $('swapNav2').addEventListener('click', () => sendCmd('NAV2_RADIO_SWAP'));
  $('setXpdr').addEventListener('click', () => { const b = parseSquawkToBco($('inXpdr').value); if (b !== null) sendPatch('xpdr', b); });
  $('setObs1').addEventListener('click', () => { const v = parseInt($('inObs1').value, 10); if (!Number.isNaN(v)) sendPatch('obs1', ((v % 360) + 360) % 360); });
  $('setObs2').addEventListener('click', () => { const v = parseInt($('inObs2').value, 10); if (!Number.isNaN(v)) sendPatch('obs2', ((v % 360) + 360) % 360); });
  $('btnQnhStd').addEventListener('click', () => sendPatch('qnh16', Math.round(1013.25 * 16)));
  $('setQnh').addEventListener('click', () => { const v = parseFloat($('inQnh').value); if (!Number.isNaN(v)) sendPatch('qnh16', Math.round(v * 16)); });

  $('btnLightNav').addEventListener('click', () => sendPatch('lNav', lastState && lastState.lNav ? 0 : 1));
  $('btnLightBeacon').addEventListener('click', () => sendPatch('lBeacon', lastState && lastState.lBeacon ? 0 : 1));
  $('btnLightLanding').addEventListener('click', () => sendPatch('lLand', lastState && lastState.lLand ? 0 : 1));
  $('btnLightTaxi').addEventListener('click', () => sendPatch('lTaxi', lastState && lastState.lTaxi ? 0 : 1));
  $('btnLightStrobe').addEventListener('click', () => sendPatch('lStrobe', lastState && lastState.lStrobe ? 0 : 1));
  $('btnLightPanel').addEventListener('click', () => sendPatch('lPanel', lastState && lastState.lPanel ? 0 : 1));
  $('btnLightRecog').addEventListener('click', () => sendPatch('lRecog', lastState && lastState.lRecog ? 0 : 1));
  $('btnLightWing').addEventListener('click', () => sendPatch('lWing', lastState && lastState.lWing ? 0 : 1));
  $('btnLightLogo').addEventListener('click', () => sendPatch('lLogo', lastState && lastState.lLogo ? 0 : 1));
  $('btnLightCabin').addEventListener('click', () => sendPatch('lCabin', lastState && lastState.lCabin ? 0 : 1));

  $('btnBattery').addEventListener('click', () => sendPatch('battery', lastState && lastState.battery ? 0 : 1));
  $('btnAvionics').addEventListener('click', () => sendPatch('avionics', lastState && lastState.avionics ? 0 : 1));
  $('btnAlt1').addEventListener('click', () => sendPatch('alt1', lastState && lastState.alt1 ? 0 : 1));
  $('btnAlt2').addEventListener('click', () => sendPatch('alt2', lastState && lastState.alt2 ? 0 : 1));
  $('btnPitot').addEventListener('click', () => sendPatch('pitot', lastState && lastState.pitot ? 0 : 1));
  $('btnDeice').addEventListener('click', () => sendPatch('deice', lastState && lastState.deice ? 0 : 1));
  $('btnPropDeice').addEventListener('click', () => sendPatch('propDeice', lastState && lastState.propDeice ? 0 : 1));

  $('btnSyncTime').addEventListener('click', () => send({ type: 'SYNC_TIME' }));
  $('btnBaroAuto').addEventListener('click', () => sendCmd('BAROMETRIC'));

  function sendChat() {
    const text = chatInput.value.trim();
    if (!text) return;
    send({ type: 'CHAT', text });
    chatInput.value = '';
  }
  $('chatSendBtn').addEventListener('click', sendChat);
  chatInput.addEventListener('keydown', (e) => { if (e.key === 'Enter') sendChat(); });
  $('clearLogBtn').addEventListener('click', () => { logBox.innerHTML = ''; });

  connect();
})();
