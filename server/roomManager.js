const ChecklistManager = require('./checklistManager');

class RoomManager {
  constructor() {
    this.rooms = new Map();
    this.checklists = new ChecklistManager();
  }

  getOrCreateRoom(roomCode) {
    const code = String(roomCode || 'FSX01').trim().toUpperCase().slice(0, 24) || 'FSX01';
    if (!this.rooms.has(code)) {
      const defaultChecklist = this.checklists.matchAircraft('');
      this.rooms.set(code, {
        code,
        clients: new Set(),
        masterId: null,
        modMenuEnabled: true,
        hasCheckpoint: false,
        activeChaos: {},
        cockpitState: {},
        lastTelemetry: null,
        flightTrail: [],
        lastTrailPushMs: 0,
        lastOnGround: null,
        lastTouchdown: null,
        flightPlan: null,
        checklist: {
          templateId: defaultChecklist ? defaultChecklist.id : null,
          autoSelectedFor: '',
          checked: {},
          autoCheckEnabled: true
        },
        createdAt: Date.now()
      });
    }
    return this.rooms.get(code);
  }

  join(ws, { room, callsign, clientKind }) {
    this.leave(ws);

    const targetRoom = this.getOrCreateRoom(room);
    const cleanName = String(callsign || 'Piloto').trim().slice(0, 24) || 'Piloto';
    const kind = clientKind === 'bridge' ? 'bridge' : 'panel';

    ws.meta = {
      id: `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 7)}`,
      roomCode: targetRoom.code,
      callsign: cleanName,
      clientKind: kind,
      aircraft: '',
      simConnected: false,
      txCount: 0,
      txWindowStart: Date.now(),
      hz: 0,
      connectedAt: Date.now()
    };

    targetRoom.clients.add(ws);

    const isNewSlaveBridge = kind === 'bridge' && Boolean(targetRoom.masterId);
    if (kind === 'bridge' && !targetRoom.masterId) {
      targetRoom.masterId = ws.meta.id;
    }

    this.broadcastRoomState(
      targetRoom,
      `${cleanName} (${kind === 'bridge' ? 'FSX' : 'Painel'}) entrou na sala.`
    );

    // Envia estado inicial de checklist, trilha de voo e plano de voo
    this.sendChecklistState(ws, targetRoom);
    if (targetRoom.flightTrail.length > 0 || targetRoom.flightPlan) {
      this.sendJson(ws, {
        type: 'MAP_INIT',
        trail: targetRoom.flightTrail,
        flightPlan: targetRoom.flightPlan,
        lastTouchdown: targetRoom.lastTouchdown
      });
    }
    if (targetRoom.lastTelemetry) {
      this.sendJson(ws, { type: 'TELEMETRY', state: targetRoom.lastTelemetry });
    }

    if (isNewSlaveBridge) {
      const masterBridge = this.getBridges(targetRoom).find(b => b.meta.id === targetRoom.masterId);
      if (masterBridge) {
        this.sendJson(masterBridge, { type: 'REQUEST_FULL_SYNC' });
      }
    }
  }

  leave(ws) {
    if (!ws.meta || !ws.meta.roomCode) return;
    const room = this.rooms.get(ws.meta.roomCode);
    if (!room) return;

    const { id, callsign, clientKind } = ws.meta;
    room.clients.delete(ws);

    let logMsg = `${callsign} (${clientKind === 'bridge' ? 'FSX' : 'Painel'}) saiu da sala.`;
    const nextBridge = this.getBridges(room)[0] || null;

    if (room.masterId === id) {
      room.masterId = nextBridge ? nextBridge.meta.id : null;
      room.activeChaos = {};
      room.hasCheckpoint = false;
      if (nextBridge) {
        logMsg += ` Manche e manetes transferidos para ${nextBridge.meta.callsign}.`;
      }
    }

    if (room.clients.size === 0) {
      this.rooms.delete(room.code);
    } else {
      this.broadcastRoomState(room, logMsg);
    }

    ws.meta = null;
  }

  getBridges(room) {
    return Array.from(room.clients).filter(c => c.meta && c.meta.clientKind === 'bridge');
  }

  broadcastSimBanner(room, text, color = 'white', durationSec = 4) {
    const cleanText = String(text || '').slice(0, 118);
    if (!cleanText) return;
    const payload = JSON.stringify({
      type: 'SIM_BANNER',
      message: cleanText,
      color,
      duration: durationSec
    });
    for (const b of this.getBridges(room)) {
      if (b.readyState === 1) b.send(payload);
    }
  }

  getChecklistPayload(room) {
    const tpl = this.checklists.getById(room.checklist.templateId) || this.checklists.matchAircraft('');
    const checked = room.checklist.checked || {};
    let total = 0;
    let done = 0;
    if (tpl) {
      for (const p of tpl.phases) {
        for (const it of p.items) {
          total++;
          if (checked[it.id]) done++;
        }
      }
    }
    return {
      type: 'CHECKLIST_STATE',
      templates: this.checklists.listSummaries(),
      activeTemplate: tpl,
      checked,
      checkedIds: Object.keys(checked),
      autoCheckEnabled: room.checklist.autoCheckEnabled,
      doneCount: done,
      totalCount: total
    };
  }

  sendChecklistState(ws, room) {
    this.sendJson(ws, this.getChecklistPayload(room));
  }

  broadcastChecklistState(room) {
    const payload = JSON.stringify(this.getChecklistPayload(room));
    for (const client of room.clients) {
      if (client.readyState === 1) client.send(payload);
    }
  }

  maybeAutoSelectChecklist(room, aircraftTitle) {
    if (!aircraftTitle || room.checklist.autoSelectedFor === aircraftTitle) return;
    const matched = this.checklists.matchAircraft(aircraftTitle);
    room.checklist.autoSelectedFor = aircraftTitle;
    if (matched && matched.id !== room.checklist.templateId) {
      room.checklist.templateId = matched.id;
      room.checklist.checked = {};
      this.broadcastChecklistState(room);
      this.broadcastLog(room, `Checklist carregada automaticamente: ${matched.name}`);
      this.broadcastSimBanner(room, `[CHECKLIST] Carregada: ${matched.name}`, 'cyan', 4);
    }
  }

  evaluateLanding(room, state) {
    if (room.lastOnGround === 0 && state.onGround === 1 && (state.gs || state.ias || 0) > 25) {
      const vs = Math.round(state.vs || 0);
      const absVs = Math.abs(vs);
      const gForce = Number((state.gForce || 1).toFixed(2));
      const bank = Number(Math.abs(state.bank || 0).toFixed(1));
      const ias = Math.round(state.ias || 0);

      let rating = 'POUSO FIRME';
      let color = 'yellow';
      if (absVs <= 120) { rating = 'MANTEIGA!'; color = 'green'; }
      else if (absVs <= 240) { rating = 'OTIMO POUSO'; color = 'green'; }
      else if (absVs <= 400) { rating = 'POUSO ACEITAVEL'; color = 'yellow'; }
      else if (absVs <= 600) { rating = 'POUSO DURO'; color = 'red'; }
      else { rating = 'POUSO DE PORTA-AVIOES!'; color = 'red'; }

      const touchdown = {
        ts: Date.now(),
        vs,
        gForce,
        bank,
        ias,
        rating
      };
      room.lastTouchdown = touchdown;

      const msg = `[POUSO] ${vs} fpm | ${gForce} G | Bank ${bank} deg | ${ias} kt -> ${rating}`;
      this.broadcastLog(room, msg);
      this.broadcastSimBanner(room, msg, color, 6);

      const payload = JSON.stringify({ type: 'LANDING_REPORT', touchdown });
      for (const client of room.clients) {
        if (client.readyState === 1) client.send(payload);
      }
    }
    room.lastOnGround = state.onGround;
  }

  handleMessage(ws, msg) {
    if (!msg || typeof msg.type !== 'string') return;

    if (msg.type === 'JOIN') {
      this.join(ws, msg);
      return;
    }

    if (msg.type === 'PING') {
      this.sendJson(ws, { type: 'PONG', ts: msg.ts || Date.now() });
      return;
    }

    if (!ws.meta) return;
    const room = this.rooms.get(ws.meta.roomCode);
    if (!room) return;

    if (msg.type === 'SIM_STATUS' && ws.meta.clientKind === 'bridge') {
      const connected = Boolean(msg.simConnected);
      const title = msg.aircraft || ws.meta.aircraft;
      if (ws.meta.simConnected !== connected || ws.meta.aircraft !== title) {
        ws.meta.simConnected = connected;
        ws.meta.aircraft = connected ? title : '';
        this.broadcastRoomState(
          room,
          `${ws.meta.callsign}: FSX ${connected ? 'conectado' : 'desconectado'}.`
        );
        if (connected && title) this.maybeAutoSelectChecklist(room, title);
      }
      return;
    }

    if (msg.type === 'TELEMETRY' && ws.meta.clientKind === 'bridge') {
      const now = Date.now();
      let stateChanged = false;

      if (!ws.meta.simConnected) {
        ws.meta.simConnected = true;
        stateChanged = true;
      }

      if (msg.state && msg.state.title && ws.meta.aircraft !== msg.state.title) {
        ws.meta.aircraft = msg.state.title;
        stateChanged = true;
        if (room.masterId === ws.meta.id) {
          this.maybeAutoSelectChecklist(room, msg.state.title);
        }
      }

      if (room.masterId === ws.meta.id) {
        ws.meta.txCount++;
        const elapsed = now - ws.meta.txWindowStart;
        if (elapsed >= 2000) {
          ws.meta.hz = Math.round((ws.meta.txCount * 1000) / elapsed);
          ws.meta.txCount = 0;
          ws.meta.txWindowStart = now;
        }
      }

      if (stateChanged) this.broadcastRoomState(room);
      if (room.masterId !== ws.meta.id || !msg.state) return;

      msg.state.txHz = ws.meta.hz || 30;
      room.lastTelemetry = msg.state;

      // Atualiza trilha do mapa a cada 1.5s
      if (now - room.lastTrailPushMs >= 1500 && Number.isFinite(msg.state.lat) && Number.isFinite(msg.state.lon)) {
        const lastPt = room.flightTrail[room.flightTrail.length - 1];
        const moved = !lastPt ||
          Math.abs(lastPt[0] - msg.state.lat) > 0.0005 ||
          Math.abs(lastPt[1] - msg.state.lon) > 0.0005;
        if (moved) {
          room.flightTrail.push([Number(msg.state.lat.toFixed(5)), Number(msg.state.lon.toFixed(5))]);
          if (room.flightTrail.length > 600) room.flightTrail.shift();
          room.lastTrailPushMs = now;
        }
      }

      // Analise de pouso (Caixa-Preta)
      this.evaluateLanding(room, msg.state);

      // Auto-check da checklist ativa
      if (room.checklist.autoCheckEnabled) {
        const tpl = this.checklists.getById(room.checklist.templateId);
        const autoHits = this.checklists.evaluateAutoChecks(tpl, msg.state, room.checklist.checked);
        if (autoHits.length > 0) {
          for (const hit of autoHits) {
            room.checklist.checked[hit.item.id] = {
              by: 'AUTO',
              ts: now
            };
          }
          const summary = this.getChecklistPayload(room);
          this.broadcastChecklistState(room);
          const lastHit = autoHits[autoHits.length - 1];
          const notice = `[CHECKLIST ${summary.doneCount}/${summary.totalCount}] OK: ${lastHit.item.text}`;
          this.broadcastLog(room, notice);
          this.broadcastSimBanner(room, notice, 'green', 3);
        }
      }

      const payload = JSON.stringify({
        type: 'TELEMETRY',
        state: msg.state,
        snap: Boolean(msg.snap)
      });

      for (const client of room.clients) {
        if (client !== ws && client.readyState === 1) {
          client.send(payload);
        }
      }
      return;
    }

    // Last-Writer-Wins para botoes/seletores de cabine
    if (msg.type === 'SYS_PATCH' && Array.isArray(msg.changes) && msg.changes.length > 0) {
      const cleanChanges = [];
      for (const item of msg.changes) {
        if (!item || typeof item.k !== 'string') continue;
        const val = Number.isFinite(Number(item.v)) ? Math.round(Number(item.v)) : 0;
        room.cockpitState[item.k] = val;
        cleanChanges.push({ k: item.k, v: val });
      }
      if (cleanChanges.length === 0) return;

      const isFullSync = Boolean(msg.isFullSync);
      const outbound = JSON.stringify({
        type: 'SYS_PATCH',
        changes: cleanChanges,
        isFullSync,
        callsign: ws.meta.callsign
      });

      for (const client of room.clients) {
        if (client !== ws && client.readyState === 1) {
          client.send(outbound);
        }
      }

      if (!isFullSync && cleanChanges.length <= 4) {
        const desc = cleanChanges.map(c => `${c.k}=${c.v}`).join(', ');
        this.broadcastLog(room, `${ws.meta.callsign} ajustou: ${desc}`);
      } else if (isFullSync) {
        this.broadcastLog(room, `Cabine sincronizada a partir de ${ws.meta.callsign} (${cleanChanges.length} sistemas).`);
      }
      return;
    }

    if (msg.type === 'COMMAND') {
      const command = String(msg.command || '').trim();
      if (!command) return;
      const value = Number.isFinite(Number(msg.value)) ? Math.round(Number(msg.value)) : 0;
      const masterBridge = this.getBridges(room).find(b => b.meta.id === room.masterId);
      if (masterBridge && masterBridge.readyState === 1) {
        this.sendJson(masterBridge, {
          type: 'COMMAND',
          command,
          value,
          callsign: ws.meta.callsign
        });
      }
      this.broadcastLog(room, `${ws.meta.callsign} -> ${command}${value !== 0 ? ` (${value})` : ''}`);
      return;
    }

    if (msg.type === 'HANDOVER') {
      const bridges = this.getBridges(room);
      if (bridges.length === 0) return;

      let target = null;
      if (msg.targetId) {
        target = bridges.find(b => b.meta.id === msg.targetId);
      } else {
        target = bridges.find(b => b.meta.id !== room.masterId) || bridges[0];
      }
      if (!target || target.meta.id === room.masterId) return;

      const oldMaster = bridges.find(b => b.meta.id === room.masterId);
      if (oldMaster) {
        this.sendJson(oldMaster, { type: 'MOD_ACTION', command: 'STOP_LOOPS', value: 0, callsign: 'Sistema' });
      }
      room.activeChaos = {};
      room.masterId = target.meta.id;

      const text = `Your Controls: ${target.meta.callsign} assumiu MANCHE e MANETES (PF).`;
      this.broadcastRoomState(room, text, 'HANDOVER');
      this.broadcastSimBanner(room, `[FSX CoPilot] ${target.meta.callsign} esta no comando (PF)!`, 'cyan', 4);
      return;
    }

    if (msg.type === 'FORCE_RESYNC') {
      const masterBridge = this.getBridges(room).find(b => b.meta.id === room.masterId);
      if (masterBridge) {
        this.sendJson(masterBridge, { type: 'REQUEST_FULL_SYNC' });
        this.broadcastSimBanner(room, '[FSX CoPilot] Ressincronizando botoes da cabine...', 'white', 3);
      }
      return;
    }

    if (msg.type === 'SYNC_TIME') {
      if (!room.lastTelemetry || !Number.isFinite(room.lastTelemetry.zuluSec)) return;
      const sec = Math.floor(room.lastTelemetry.zuluSec);
      const hours = Math.floor(sec / 3600) % 24;
      const minutes = Math.floor((sec % 3600) / 60);

      for (const b of this.getBridges(room)) {
        if (b.meta.id !== room.masterId) {
          this.sendJson(b, { type: 'COMMAND', command: 'ZULU_HOURS_SET', value: hours, callsign: ws.meta.callsign });
          this.sendJson(b, { type: 'COMMAND', command: 'ZULU_MINUTES_SET', value: minutes, callsign: ws.meta.callsign });
        }
      }
      this.broadcastLog(
        room,
        `${ws.meta.callsign} sincronizou horario Zulu (${String(hours).padStart(2, '0')}:${String(minutes).padStart(2, '0')}Z).`
      );
      return;
    }

    // =========================================================================
    // CHECKLISTS INTERATIVAS & ADAPTABLE JSON
    // =========================================================================
    if (msg.type === 'CHECKLIST_SELECT') {
      const tpl = this.checklists.getById(msg.templateId);
      if (!tpl) return;
      room.checklist.templateId = tpl.id;
      room.checklist.checked = {};
      this.broadcastChecklistState(room);
      this.broadcastLog(room, `${ws.meta.callsign} selecionou checklist: ${tpl.name}`);
      this.broadcastSimBanner(room, `[CHECKLIST] ${tpl.name}`, 'cyan', 3);
      return;
    }

    if (msg.type === 'CHECKLIST_TOGGLE') {
      const itemId = String(msg.itemId || '').trim();
      if (!itemId) return;
      const tpl = this.checklists.getById(room.checklist.templateId);
      let itemText = itemId;
      if (tpl) {
        for (const p of tpl.phases) {
          const found = p.items.find(it => it.id === itemId);
          if (found) { itemText = found.text; break; }
        }
      }

      if (room.checklist.checked[itemId]) {
        delete room.checklist.checked[itemId];
        this.broadcastChecklistState(room);
        this.broadcastLog(room, `${ws.meta.callsign} desmarcou: ${itemText}`);
      } else {
        room.checklist.checked[itemId] = { by: ws.meta.callsign, ts: Date.now() };
        const summary = this.getChecklistPayload(room);
        this.broadcastChecklistState(room);
        const notice = `[CHECKLIST ${summary.doneCount}/${summary.totalCount}] OK: ${itemText}`;
        this.broadcastLog(room, `${ws.meta.callsign} marcou: ${itemText}`);
        this.broadcastSimBanner(room, notice, 'green', 3);
      }
      return;
    }

    if (msg.type === 'CHECKLIST_RESET') {
      room.checklist.checked = {};
      this.broadcastChecklistState(room);
      this.broadcastLog(room, `${ws.meta.callsign} zerou a checklist.`);
      return;
    }

    if (msg.type === 'CHECKLIST_AUTO_TOGGLE') {
      room.checklist.autoCheckEnabled = Boolean(msg.enabled);
      this.broadcastChecklistState(room);
      this.broadcastLog(room, `Auto-Check da checklist: ${room.checklist.autoCheckEnabled ? 'ATIVADO' : 'DESATIVADO'}.`);
      return;
    }

    if (msg.type === 'CHECKLIST_IMPORT') {
      try {
        const saved = this.checklists.saveTemplate(msg.template);
        room.checklist.templateId = saved.id;
        room.checklist.checked = {};
        this.broadcastChecklistState(room);
        this.broadcastLog(room, `${ws.meta.callsign} importou checklist "${saved.name}" (${saved.id}.json).`);
        this.broadcastSimBanner(room, `[CHECKLIST] Importada: ${saved.name}`, 'cyan', 4);
      } catch (err) {
        this.sendJson(ws, { type: 'LOG', message: `Erro ao importar checklist: ${err.message}`, ts: Date.now() });
      }
      return;
    }

    // =========================================================================
    // MAPA AO VIVO & APROXIMACAO RAPIDA PARA FINAL
    // =========================================================================
    if (msg.type === 'FLIGHT_PLAN_SET') {
      room.flightPlan = msg.flightPlan || null;
      const payload = JSON.stringify({ type: 'FLIGHT_PLAN_SET', flightPlan: room.flightPlan });
      for (const client of room.clients) {
        if (client.readyState === 1) client.send(payload);
      }
      if (room.flightPlan) {
        this.broadcastLog(room, `${ws.meta.callsign} carregou plano de voo: ${room.flightPlan.title || 'Rota'} (${(room.flightPlan.waypoints || []).length} pontos).`);
      }
      return;
    }

    if (msg.type === 'CLEAR_TRAIL') {
      room.flightTrail = [];
      const payload = JSON.stringify({ type: 'CLEAR_TRAIL' });
      for (const client of room.clients) {
        if (client.readyState === 1) client.send(payload);
      }
      return;
    }

    if (msg.type === 'FAST_APPROACH') {
      const masterBridge = this.getBridges(room).find(b => b.meta.id === room.masterId);
      if (!masterBridge) return;

      const lat = Number(msg.lat);
      const lon = Number(msg.lon);
      const elevFt = Number(msg.elevFt) || 0;
      const rwyHdg = ((Number(msg.rwyHdg) || 0) % 360 + 360) % 360;
      const distNm = Math.max(1, Math.min(25, Number(msg.distNm) || 5));
      const speedKt = Math.max(90, Math.min(240, Number(msg.speedKt) || 145));
      const label = String(msg.label || 'Final').slice(0, 40);

      if (!Number.isFinite(lat) || !Number.isFinite(lon)) return;

      // Calcula ponto atras da cabeceira (rumo reciproco) na rampa padrao de 3 graus (~318 ft/NM)
      const backRad = ((rwyHdg + 180) % 360) * (Math.PI / 180);
      const latRad = lat * (Math.PI / 180);
      const dLat = (distNm * Math.cos(backRad)) / 60.0;
      const dLon = (distNm * Math.sin(backRad)) / (60.0 * Math.max(0.2, Math.cos(latRad)));

      const spawnLat = lat + dLat;
      const spawnLon = lon + dLon;
      const spawnAltFt = Math.round(elevFt + distNm * 318 + 60);

      room.flightTrail = [];
      room.activeChaos = {};
      room.hasCheckpoint = true;

      this.sendJson(masterBridge, {
        type: 'TELEPORT_APPROACH',
        state: {
          lat: spawnLat,
          lon: spawnLon,
          alt: spawnAltFt,
          hdg: rwyHdg,
          ias: speedKt,
          pitch: 0,
          bank: 0
        },
        callsign: ws.meta.callsign,
        message: label
      });

      const banner = `[APROXIMACAO] ${label} (${distNm} NM | ${spawnAltFt} ft | HDG ${String(Math.round(rwyHdg)).padStart(3, '0')} | ${speedKt} kt)`;
      this.broadcastLog(room, `${ws.meta.callsign} ativou ${banner}`);
      this.broadcastSimBanner(room, banner, 'cyan', 5);
      this.broadcastRoomState(room);
      return;
    }

    // =========================================================================
    // MOD MENU v2 (Sincronizado com SNAP + Checkpoint + Break Rapido)
    // =========================================================================
    if (msg.type === 'SET_MOD_MENU_LOCK') {
      room.modMenuEnabled = Boolean(msg.enabled);
      this.broadcastRoomState(
        room,
        `Mod Menu ${room.modMenuEnabled ? 'LIBERADO' : 'TRAVADO'} por ${ws.meta.callsign}.`
      );
      return;
    }

    if (msg.type === 'MOD_ACTION') {
      const action = String(msg.command || '').trim().toUpperCase();
      if (!action) return;

      const safeActions = new Set(['RESCUE_LEVEL', 'STOP_LOOPS', 'BREAK_REVERT', 'SAVE_CHECKPOINT']);
      if (!room.modMenuEnabled && !safeActions.has(action)) {
        this.sendJson(ws, { type: 'LOG', message: 'Mod Menu esta travado nesta sala.', ts: Date.now() });
        return;
      }

      const masterBridge = this.getBridges(room).find(b => b.meta.id === room.masterId);
      if (!masterBridge) return;

      const value = Number.isFinite(Number(msg.value)) ? Math.round(Number(msg.value)) : 0;
      const toggleActions = new Set([
        'TOGGLE_AFTERBURNER',
        'TOGGLE_ZERO_G',
        'TOGGLE_TURBULENCE',
        'TOGGLE_DISCO',
        'TOGGLE_LUNAR_G'
      ]);

      if (action === 'SAVE_CHECKPOINT') {
        room.hasCheckpoint = true;
        this.sendJson(masterBridge, { type: 'MOD_ACTION', command: action, value: 0, callsign: ws.meta.callsign });
        this.broadcastRoomState(room, `[CHECKPOINT] ${ws.meta.callsign} salvou o ponto atual do voo.`);
        this.broadcastSimBanner(room, '[CHECKPOINT] Posicao e estado do voo salvos!', 'green', 3);
        return;
      }

      if (action === 'BREAK_REVERT') {
        room.activeChaos = {};
        this.sendJson(masterBridge, { type: 'MOD_ACTION', command: 'BREAK_REVERT', value: 0, callsign: ws.meta.callsign });
        this.broadcastRoomState(room, `[BREAK RAPIDO] ${ws.meta.callsign} cancelou efeitos e reverteu ao checkpoint!`, 'MOD');
        this.broadcastSimBanner(room, '[BREAK RAPIDO] Efeitos cancelados e voo revertido!', 'green', 4);
        return;
      }

      if (action === 'RESCUE_LEVEL' || action === 'STOP_LOOPS') {
        room.activeChaos = {};
        this.sendJson(masterBridge, { type: 'MOD_ACTION', command: action, value, callsign: ws.meta.callsign });
        const label = action === 'RESCUE_LEVEL' ? 'SALVAR VOO (Nivelado + 163 kt)' : 'PARAR TODOS OS EFEITOS';
        this.broadcastRoomState(room, `[MOD MENU] ${ws.meta.callsign} acionou ${label}.`, 'MOD');
        this.broadcastSimBanner(room, `[MOD MENU] ${label}`, 'green', 4);
        return;
      }

      room.hasCheckpoint = true;

      if (toggleActions.has(action)) {
        const nextVal = value !== 0 ? true : !Boolean(room.activeChaos[action]);
        room.activeChaos[action] = nextVal;
        this.sendJson(masterBridge, {
          type: 'MOD_ACTION',
          command: action,
          value: nextVal ? 1 : 0,
          callsign: ws.meta.callsign
        });
        const pretty = action.replace('TOGGLE_', '').replace(/_/g, ' ');
        const banner = `[MOD MENU] ${pretty}: ${nextVal ? 'ATIVADO' : 'DESATIVADO'}`;
        this.broadcastRoomState(room, `${ws.meta.callsign} -> ${banner}`, 'MOD');
        this.broadcastSimBanner(room, banner, nextVal ? 'yellow' : 'green', 3);
        return;
      }

      this.sendJson(masterBridge, {
        type: 'MOD_ACTION',
        command: action,
        value,
        callsign: ws.meta.callsign
      });
      const prettyAction = action.replace(/_/g, ' ');
      this.broadcastLog(room, `[MOD MENU] ${ws.meta.callsign} disparou ${prettyAction}${value ? ` (${value})` : ''}!`);
      this.broadcastSimBanner(room, `[MOD MENU] ${ws.meta.callsign}: ${prettyAction}!`, 'yellow', 3);
      this.broadcastRoomState(room);
      return;
    }

    if (msg.type === 'CHAT') {
      const text = String(msg.text || '').trim().slice(0, 200);
      if (!text) return;
      this.broadcastLog(room, `[RADIO] ${ws.meta.callsign}: ${text}`);
      this.broadcastSimBanner(room, `[RADIO ${ws.meta.callsign}] ${text}`, 'white', 4);
    }
  }

  broadcastLog(room, message) {
    const payload = JSON.stringify({ type: 'LOG', message, ts: Date.now() });
    for (const client of room.clients) {
      if (client.readyState === 1) client.send(payload);
    }
  }

  broadcastRoomState(room, logMessage = null, soundCue = null) {
    const bridges = this.getBridges(room).map(b => ({
      id: b.meta.id,
      callsign: b.meta.callsign,
      aircraft: b.meta.aircraft || 'Aguardando cabine no FSX...',
      simConnected: b.meta.simConnected,
      role: b.meta.id === room.masterId ? 'PF' : 'PM'
    }));

    const distinctAircraft = new Set(
      bridges.map(b => b.aircraft).filter(a => a && a !== 'Aguardando cabine no FSX...')
    );

    const activeChaosKeys = Object.keys(room.activeChaos).filter(k => room.activeChaos[k]);

    for (const client of room.clients) {
      if (client.readyState !== 1) continue;
      const myRole = client.meta.clientKind === 'bridge'
        ? (client.meta.id === room.masterId ? 'PF' : 'PM')
        : 'PANEL';

      this.sendJson(client, {
        type: 'ROOM_STATE',
        room: room.code,
        myId: client.meta.id,
        role: myRole,
        masterId: room.masterId,
        modMenuEnabled: room.modMenuEnabled,
        hasCheckpoint: room.hasCheckpoint,
        activeChaos: room.activeChaos,
        activeChaosKeys,
        bridges,
        aircraftMismatch: distinctAircraft.size > 1,
        message: logMessage,
        soundCue
      });
    }
  }

  sendJson(ws, obj) {
    if (ws.readyState === 1) ws.send(JSON.stringify(obj));
  }
}

module.exports = RoomManager;
