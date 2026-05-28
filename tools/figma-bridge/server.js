// ============================================================
//  server.js  —  Figma Unity Bridge
//
//  Unity starts this process automatically, then POSTs a command.
//  The Figma plugin polls /poll for the pending command and exports.
//  Unity polls /status until { status: "done" } then reads manifest.
//
//  Endpoints:
//    GET  /status         → current state (for Unity polling)
//    POST /command        → Unity sends export settings
//    GET  /poll           → plugin UI polls for a pending command
//    POST /image          → plugin uploads one PNG
//    POST /manifest       → plugin uploads the layout manifest
//    POST /reset          → Unity resets state for a new import run
//    POST /command-to-figma → Unity sends UI tree for reverse sync
// ============================================================

const http   = require('http');
const fs     = require('fs');
const path   = require('path');
const crypto = require('crypto');

const PORT        = 7788;
const PROJECT_DIR = process.argv[2]
  ? path.resolve(process.argv[2])
  : path.resolve(__dirname, '..', '..', '..', '..');  // package is 4 levels deep inside a project

// ── State machine ────────────────────────────────────────────
//   idle → commanded → exporting → done

const state = {
  status:          'idle',
  sessionId:       0,
  activeSessionId: 0,
  command:         null,
  commandToFigma:  null,
  imagesReceived:  0,
  imagesTotal:     0,
};

// ── CORS ─────────────────────────────────────────────────────

const CORS = {
  'Access-Control-Allow-Origin':  '*',
  'Access-Control-Allow-Methods': 'GET, POST, OPTIONS',
  'Access-Control-Allow-Headers': 'Content-Type',
};

// ── Helpers ───────────────────────────────────────────────────

function readBody(req) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    req.on('data', c => chunks.push(c));
    req.on('end',  () => resolve(Buffer.concat(chunks).toString('utf8')));
    req.on('error', reject);
  });
}

function ensureDir(dir) {
  if (!fs.existsSync(dir)) fs.mkdirSync(dir, { recursive: true });
}

function ok(res, body)    { reply(res, 200, body); }
function err(res, msg)    { reply(res, 400, { error: msg }); }
function reply(res, code, body) {
  res.writeHead(code, { 'Content-Type': 'application/json', ...CORS });
  res.end(JSON.stringify(body));
}

// ── Request handler ───────────────────────────────────────────

const server = http.createServer(async (req, res) => {

  if (req.method === 'OPTIONS') { res.writeHead(204, CORS); res.end(); return; }

  // ── GET /status  (Unity polls this) ──────────────────────────
  if (req.method === 'GET' && req.url === '/status') {
    ok(res, {
      ready:          true,
      status:         state.status,
      imagesReceived: state.imagesReceived,
      imagesTotal:    state.imagesTotal,
      projectDir:     PROJECT_DIR,
    });
    return;
  }

  // ── POST /command  (Unity sends export settings) ──────────────
  if (req.method === 'POST' && req.url === '/command') {
    let body;
    try { body = JSON.parse(await readBody(req)); } catch { err(res, 'Invalid JSON'); return; }

    state.sessionId++;
    state.activeSessionId = state.sessionId;
    state.status          = 'commanded';
    state.command         = body;
    state.imagesReceived  = 0;
    state.imagesTotal     = 0;

    console.log(`\n  → Command [session ${state.sessionId}] from Unity: scale=${body.scale}, folder=${body.outputFolder}`);
    console.log('  Waiting for Figma plugin to pick up…\n');
    ok(res, { ok: true, sessionId: state.sessionId });
    return;
  }

  // ── POST /command-to-figma (Unity sends UI tree for reverse sync) ──
  if (req.method === 'POST' && req.url === '/command-to-figma') {
    let body;
    try { body = JSON.parse(await readBody(req)); } catch { err(res, 'Invalid JSON'); return; }

    state.commandToFigma = body.commandToFigma;
    console.log(`\n  → Reverse sync command received from Unity.`);
    ok(res, { ok: true });
    return;
  }

  // ── GET /poll  (plugin UI polls this every 1.5 s) ─────────────
  if (req.method === 'GET' && req.url === '/poll') {
    if (state.commandToFigma) {
      const cmdFigma = state.commandToFigma;
      state.commandToFigma = null;
      console.log(`  Plugin picked up Unity→Figma export command.`);
      ok(res, { commandToFigma: cmdFigma });
      return;
    }

    if (state.status === 'commanded' && state.command) {
      const cmd = state.command;
      state.command = null;
      state.status  = 'exporting';
      console.log(`  Plugin picked up command [session ${state.activeSessionId}] — export started.`);
      ok(res, { command: Object.assign({}, cmd, { sessionId: state.activeSessionId }) });
    } else {
      ok(res, { command: null });
    }
    return;
  }

  // ── POST /count  (plugin announces total before first image) ──────
  if (req.method === 'POST' && req.url === '/count') {
    let body;
    try { body = JSON.parse(await readBody(req)); } catch { err(res, 'Invalid JSON'); return; }

    if (body.sessionId === state.activeSessionId) {
      state.imagesTotal = body.count || 0;
      console.log(`  ℹ  Total images to export: ${state.imagesTotal}`);
    }
    ok(res, { ok: true });
    return;
  }

  // ── POST /image  (plugin uploads one PNG) ─────────────────────
  if (req.method === 'POST' && req.url === '/image') {
    let body;
    try { body = JSON.parse(await readBody(req)); } catch { err(res, 'Invalid JSON'); return; }

    const { entry, png, total, sessionId } = body;
    if (!entry || !png) { err(res, 'Missing entry or png'); return; }

    if (sessionId !== undefined && sessionId !== state.activeSessionId) {
      console.log(`  ✗ Rejected stale image '${entry.unityName}' (session ${sessionId} !== active ${state.activeSessionId})`);
      ok(res, { ok: false, cancelled: true });
      return;
    }

    if (total) state.imagesTotal = total;

    const buffer = Buffer.from(png, 'base64');
    const hash = crypto.createHash('sha1').update(buffer).digest('hex').substring(0, 12);

    const ext = path.extname(entry.assetPath);
    const dir = path.dirname(entry.assetPath);
    const filename = entry.unityName + '_' + hash + ext;
    const newAssetPath = dir + '/' + filename;

    const outDir  = path.join(PROJECT_DIR, dir);
    const outFile = path.join(outDir, filename);

    ensureDir(outDir);
    if (!fs.existsSync(outFile)) {
      fs.writeFileSync(outFile, buffer);
    }

    state.imagesReceived++;
    process.stdout.write(`  ✓ [${state.imagesReceived}/${state.imagesTotal || '?'}] ${entry.unityName} → ${filename}\n`);
    ok(res, { ok: true, filename: filename });
    return;
  }

  // ── POST /manifest  (plugin sends layout manifest) ────────────
  if (req.method === 'POST' && req.url === '/manifest') {
    let manifest;
    try { manifest = JSON.parse(await readBody(req)); } catch { err(res, 'Invalid JSON'); return; }

    const outDir  = path.join(PROJECT_DIR, manifest.outputFolder);
    const outFile = path.join(outDir, 'manifest.json');
    ensureDir(outDir);
    fs.writeFileSync(outFile, JSON.stringify(manifest, null, 2));

    state.status = 'done';
    console.log(`\n  ✓ manifest.json written — Unity will now continue.\n`);
    ok(res, { ok: true });
    return;
  }

  // ── POST /reset  (Unity resets for a new run) ─────────────────
  if (req.method === 'POST' && req.url === '/reset') {
    state.status         = 'idle';
    state.command        = null;
    state.imagesReceived = 0;
    state.imagesTotal    = 0;
    console.log('  State reset — ready for next import.\n');
    ok(res, { ok: true });
    return;
  }

  reply(res, 404, { error: 'Not found' });
});

server.listen(PORT, '127.0.0.1', () => {
  console.log(`\n  🎨 Figma Unity Bridge — listening on http://localhost:${PORT}`);
  console.log(`  Project root : ${PROJECT_DIR}`);
  console.log(`  Status       : idle — waiting for Unity command\n`);
});

server.on('error', e => {
  if (e.code === 'EADDRINUSE') {
    console.error(`  ℹ  Port ${PORT} already in use — existing bridge will be used.`);
    process.exit(0);
  }
  console.error(`  ✗ ${e.message}`);
  process.exit(1);
});
