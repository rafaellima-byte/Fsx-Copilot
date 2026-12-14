const http = require('http');
const path = require('path');
const express = require('express');
const { WebSocketServer } = require('ws');
const RoomManager = require('./roomManager');

const PORT = process.env.PORT || 3100;
const app = express();
const server = http.createServer(app);
const wss = new WebSocketServer({ server, path: '/ws' });
const rooms = new RoomManager();

app.use(express.json({ limit: '5mb' }));
app.use(express.static(path.join(__dirname, 'public')));

app.get('/api/health', (_req, res) => {
  res.json({
    ok: true,
    version: '4.0.0',
    rooms: rooms.rooms.size,
    checklists: rooms.checklists.listSummaries().length
  });
});

app.get('/api/checklists', (_req, res) => {
  res.json({
    ok: true,
    templates: rooms.checklists.listSummaries()
  });
});

app.get('/api/checklists/:id', (req, res) => {
  const tpl = rooms.checklists.getById(req.params.id);
  if (!tpl) return res.status(404).json({ ok: false, error: 'Checklist nao encontrada.' });
  res.json({ ok: true, template: tpl });
});

wss.on('connection', (ws) => {
  ws.on('message', (raw) => {
    try {
      const msg = JSON.parse(raw.toString());
      rooms.handleMessage(ws, msg);
    } catch (_) {
      // Ignora payload malformado
    }
  });

  ws.on('close', () => {
    rooms.leave(ws);
  });
});

server.listen(PORT, '0.0.0.0', () => {
  console.log(`FSX CoPilot Server v4.0 (Fase 4) rodando em http://localhost:${PORT}`);
  console.log(`Endpoint WebSocket para o Bridge: ws://localhost:${PORT}/ws`);
});
