const fs = require('fs');
const path = require('path');

const CHECKLIST_DIR = path.join(__dirname, 'checklists');

class ChecklistManager {
  constructor() {
    this.templates = new Map();
    this.reload();
  }

  reload() {
    this.templates.clear();
    if (!fs.existsSync(CHECKLIST_DIR)) {
      fs.mkdirSync(CHECKLIST_DIR, { recursive: true });
    }
    const files = fs.readdirSync(CHECKLIST_DIR).filter(f => f.toLowerCase().endsWith('.json'));
    for (const file of files) {
      try {
        const raw = fs.readFileSync(path.join(CHECKLIST_DIR, file), 'utf8');
        const data = JSON.parse(raw);
        if (data && data.id && Array.isArray(data.phases)) {
          this.templates.set(String(data.id), data);
        }
      } catch (err) {
        console.warn(`[Checklist] Erro ao ler ${file}: ${err.message}`);
      }
    }
  }

  listSummaries() {
    return Array.from(this.templates.values()).map(t => ({
      id: t.id,
      name: t.name || t.id,
      aircraftMatch: t.aircraftMatch || [],
      totalItems: t.phases.reduce((acc, p) => acc + (p.items ? p.items.length : 0), 0)
    }));
  }

  getById(id) {
    return this.templates.get(String(id)) || null;
  }

  matchAircraft(title) {
    const lower = String(title || '').toLowerCase();
    if (lower) {
      for (const tpl of this.templates.values()) {
        const patterns = Array.isArray(tpl.aircraftMatch) ? tpl.aircraftMatch : [];
        for (const pat of patterns) {
          if (pat === '*') continue;
          if (lower.includes(String(pat).toLowerCase())) {
            return tpl;
          }
        }
      }
    }
    return this.templates.get('generico') || Array.from(this.templates.values())[0] || null;
  }

  saveTemplate(templateObj) {
    if (!templateObj || typeof templateObj !== 'object') {
      throw new Error('JSON de checklist invalido.');
    }
    const rawId = String(templateObj.id || templateObj.name || `custom-${Date.now()}`)
      .toLowerCase()
      .replace(/[^a-z0-9_-]+/g, '-')
      .replace(/^-+|-+$/g, '') || `custom-${Date.now()}`;

    if (!Array.isArray(templateObj.phases) || templateObj.phases.length === 0) {
      throw new Error('A checklist precisa conter um array "phases" com pelo menos uma fase.');
    }

    const sanitized = {
      id: rawId,
      name: String(templateObj.name || rawId).trim(),
      aircraftMatch: Array.isArray(templateObj.aircraftMatch) ? templateObj.aircraftMatch.map(String) : [],
      phases: templateObj.phases.map((p, pIdx) => ({
        name: String(p.name || `Fase ${pIdx + 1}`),
        items: (Array.isArray(p.items) ? p.items : []).map((it, iIdx) => ({
          id: String(it.id || `p${pIdx}_i${iIdx}`),
          text: String(it.text || 'Item'),
          ...(it.autoCheck && it.autoCheck.var ? { autoCheck: it.autoCheck } : {})
        }))
      }))
    };

    fs.writeFileSync(
      path.join(CHECKLIST_DIR, `${rawId}.json`),
      JSON.stringify(sanitized, null, 2),
      'utf8'
    );
    this.templates.set(rawId, sanitized);
    return sanitized;
  }

  evaluateAutoChecks(template, telemetry, currentCheckedMap) {
    if (!template || !telemetry) return [];
    const newlyChecked = [];

    for (const phase of template.phases) {
      for (const item of phase.items) {
        if (currentCheckedMap[item.id]) continue;
        const rule = item.autoCheck;
        if (!rule || !rule.var) continue;

        const actual = telemetry[rule.var];
        if (actual === undefined || actual === null) continue;

        const val = Number(actual);
        const target = Number(rule.value);
        let matched = false;
        switch (rule.op || '==') {
          case '==': matched = val === target; break;
          case '!=': matched = val !== target; break;
          case '>=': matched = val >= target; break;
          case '<=': matched = val <= target; break;
          case '>':  matched = val > target; break;
          case '<':  matched = val < target; break;
        }

        if (matched) {
          newlyChecked.push({ item, phaseName: phase.name });
        }
      }
    }
    return newlyChecked;
  }
}

module.exports = ChecklistManager;
