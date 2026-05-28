// ============================================================
//  code.js  —  Figma Unity Importer  (plugin main thread)
//
//  Runs inside Figma's sandbox. Has full access to figma.root
//  but cannot make network calls — those are delegated to ui.html
//  via postMessage.
//
//  Keyword convention (matches Unity importer):
//    trailing "render"  →  Image
//    trailing "9S"      →  NineSlice  (case-insensitive)
//    trailing "button"  →  Button
//    FRAME/GROUP/etc    →  Layout (auto, no keyword needed)
// ============================================================

figma.showUI(__html__, { width: 340, height: 480, title: 'Figma Unity Importer' });

figma.ui.postMessage({ type: 'status', text: 'Plugin loaded OK.' });

// ── Constants ────────────────────────────────────────────────

const LAYOUT_TYPES = new Set(['FRAME', 'GROUP', 'COMPONENT', 'COMPONENT_SET', 'INSTANCE']);
var KEYWORDS = [
  { kw: 'button', kind: 'Button'    },
  { kw: '9s',     kind: 'NineSlice' },
  { kw: 'render', kind: 'Image'     },
];

// ── Helpers ──────────────────────────────────────────────────

function hasTrailingKeyword(name, kwLower) {
  const n = name.toLowerCase();
  return n === kwLower || n.endsWith(' ' + kwLower);
}

function detectKind(name) {
  for (const { kw, kind } of KEYWORDS)
    if (hasTrailingKeyword(name, kw)) return kind;
  return null;
}

function sanitiseName(name) {
  for (const { kw } of KEYWORDS) {
    if (hasTrailingKeyword(name, kw)) {
      name = name.slice(0, name.length - kw.length).trimEnd();
      break;
    }
  }
  return name.replace(/[/\\:*?"<>|]/g, '_').trim() || 'FigmaNode';
}

function extractSolidColor(fills) {
  if (!fills || !Array.isArray(fills)) return '#FFFFFFFF';
  for (const fill of fills) {
    if (fill.type === 'SOLID' && fill.visible !== false) {
      const r = Math.round(fill.color.r * 255).toString(16).padStart(2, '0');
      const g = Math.round(fill.color.g * 255).toString(16).padStart(2, '0');
      const b = Math.round(fill.color.b * 255).toString(16).padStart(2, '0');
      const a = Math.round((fill.opacity !== undefined ? fill.opacity : 1) * 255).toString(16).padStart(2, '0');
      return `#${r}${g}${b}${a}`;
    }
  }
  return '#FFFFFFFF';
}

// ── Tree collection ───────────────────────────────────────────

const collected = [];

function collectNode(node, parentId) {
  if (node.visible === false) return;

  if (node.type === 'DOCUMENT' || node.type === 'PAGE') {
    if ('children' in node)
      for (const c of node.children) collectNode(c, parentId);
    return;
  }

  const keywordKind = detectKind(node.name);
  const autoLayout  = !keywordKind && LAYOUT_TYPES.has(node.type);
  const isText      = node.type === 'TEXT';
  const kind        = keywordKind || (autoLayout ? 'Layout' : (isText ? 'Text' : null));

  if (!kind) {
    if ('children' in node)
      for (const c of node.children) collectNode(c, parentId);
    return;
  }

  const boundsInfo = node.absoluteRenderBounds || node.absoluteBoundingBox;

  collected.push({
    id:        node.id,
    figmaName: node.name,
    unityName: sanitiseName(node.name),
    kind,
    parentId:  (parentId !== null && parentId !== undefined) ? parentId : null,
    bounds:    boundsInfo
      ? { x: boundsInfo.x, y: boundsInfo.y,
          width: boundsInfo.width, height: boundsInfo.height }
      : null,
    assetPath: null,
    needsExport: kind !== 'Layout' && kind !== 'Text',
    textData: kind === 'Text' ? {
      characters: node.characters,
      fontSize: node.fontSize,
      alignH: node.textAlignHorizontal,
      alignV: node.textAlignVertical,
      colorHex: extractSolidColor(node.fills),
    } : null,
  });

  if (kind === 'Layout' && 'children' in node)
    for (const c of node.children) collectNode(c, node.id);
}

// ── Ack-based backpressure ────────────────────────────────────

var _ackResolve = null;

function waitForAck() {
  return new Promise(function(resolve) { _ackResolve = resolve; });
}

// ── Message handler ───────────────────────────────────────────

figma.ui.onmessage = async function(msg) {

  if (msg.type === 'ack') {
    if (_ackResolve) { _ackResolve(msg.filename || false); _ackResolve = null; }
    return;
  }

  if (msg.type === 'cancel') {
    if (_ackResolve) { _ackResolve(true); _ackResolve = null; }
    return;
  }

  if (msg.type === 'start') {
    try {
    var scale = msg.scale;
    var outputFolder = msg.outputFolder;

    if (_ackResolve) {
      _ackResolve(true);
      _ackResolve = null;
    }

    if (msg.keywords && msg.keywords.length > 0) {
      KEYWORDS = msg.keywords;
    }

    collected.length = 0;

    // ── Pass 1: classify the document tree ────────────────────
    await figma.loadAllPagesAsync();
    collectNode(figma.root, null);

    var exportNodes = collected.filter(function(n) { return n.needsExport; });

    figma.ui.postMessage({
      type:  'export_count',
      count: exportNodes.length,
    });

    figma.ui.postMessage({
      type: 'status',
      text: collected.length + ' nodes found, ' + exportNodes.length + ' images to export.',
    });

    // ── Pass 2: export each visual node as PNG ─────────────────
    for (let i = 0; i < exportNodes.length; i++) {
      const entry   = exportNodes[i];
      const figNode = await figma.getNodeByIdAsync(entry.id);

      if (!figNode || !('exportAsync' in figNode)) {
        figma.ui.postMessage({ type: 'skip', name: entry.figmaName, done: i + 1, total: exportNodes.length });
        continue;
      }

      let bytes;
      try {
        bytes = await figNode.exportAsync({
          format: 'PNG',
          constraint: { type: 'SCALE', value: scale },
        });
      } catch (e) {
        figma.ui.postMessage({ type: 'error', name: entry.figmaName, msg: String(e) });
        continue;
      }

      entry.assetPath = `${outputFolder}/${entry.unityName}.png`;

      var entryMsg = Object.assign({}, entry);
      delete entryMsg.needsExport;

      figma.ui.postMessage(
        { type: 'upload_image', entry: entryMsg, done: i + 1, total: exportNodes.length, png: bytes.buffer }
      );

      var result = await waitForAck();
      if (result === true) {
        figma.ui.postMessage({ type: 'status', text: 'Export cancelled by Unity.' });
        return;
      } else if (typeof result === 'string') {
        entry.assetPath = `${outputFolder}/${result}`;
      }
    }

    // ── Pass 3: send the layout manifest ─────────────────────────

    let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
    for (const n of collected) {
      if (!n.bounds) continue;
      minX = Math.min(minX, n.bounds.x);
      minY = Math.min(minY, n.bounds.y);
      maxX = Math.max(maxX, n.bounds.x + n.bounds.width);
      maxY = Math.max(maxY, n.bounds.y + n.bounds.height);
    }

    const rootBounds = isFinite(minX)
      ? { x: minX, y: minY, width: maxX - minX, height: maxY - minY }
      : { x: 0, y: 0, width: 1920, height: 1080 };

    figma.ui.postMessage({
      type: 'upload_manifest',
      manifest: {
        exportedAt:   new Date().toISOString(),
        scale,
        outputFolder,
        rootBounds,
        nodes: collected.map(function(n) {
          var copy = Object.assign({}, n);
          delete copy.needsExport;
          return copy;
        }),
      },
    });
    } catch (e) {
      figma.ui.postMessage({ type: 'error', name: 'start-handler', msg: 'CRASH: ' + String(e) });
    }
  }

  // ── Reverse sync: import from Unity ───────────────────────────

  if (msg.type === 'import-from-unity') {
    figma.ui.postMessage({ type: 'status', text: 'Importing UI from Unity...' });
    const data = msg.data;

    figma.loadFontAsync({ family: "Inter", style: "Regular" }).then(() => {
      try {
        const rootNode = buildUnityNode(data);
        figma.currentPage.appendChild(rootNode);
        figma.viewport.scrollAndZoomIntoView([rootNode]);
        figma.ui.postMessage({ type: 'status', text: 'Unity UI imported successfully!' });
      } catch (e) {
        figma.ui.postMessage({ type: 'error', name: 'import', msg: 'Build Error: ' + String(e) });
      }
    }).catch(e => {
      figma.ui.postMessage({ type: 'error', name: 'import', msg: 'Font Load Error: ' + String(e) });
    });
  }
};

function buildUnityNode(data) {
  let node;
  if (data.Type === 'Text') {
    node = figma.createText();
    node.characters = data.Characters || ' ';
    node.fontSize = data.FontSize || 14;

    if (data.AlignH === 'CENTER') node.textAlignHorizontal = 'CENTER';
    else if (data.AlignH === 'RIGHT') node.textAlignHorizontal = 'RIGHT';
    else node.textAlignHorizontal = 'LEFT';

    if (data.AlignV === 'CENTER') node.textAlignVertical = 'CENTER';
    else if (data.AlignV === 'BOTTOM') node.textAlignVertical = 'BOTTOM';
    else node.textAlignVertical = 'TOP';

  } else if (data.Type === 'Rectangle') {
    node = figma.createRectangle();
  } else {
    node = figma.createFrame();
    node.fills = [];
    node.clipsContent = false;
  }

  node.name = data.Name || 'UnityNode';
  node.x = data.X || 0;
  node.y = data.Y || 0;
  if (data.Width > 0 && data.Height > 0)
    node.resize(data.Width, data.Height);

  if (data.ColorHex) {
    const hex = data.ColorHex.replace('#', '');
    if (hex.length >= 6) {
      const r = parseInt(hex.substring(0, 2), 16) / 255;
      const g = parseInt(hex.substring(2, 4), 16) / 255;
      const b = parseInt(hex.substring(4, 6), 16) / 255;
      const a = hex.length === 8 ? parseInt(hex.substring(6, 8), 16) / 255 : 1;
      node.fills = [{ type: 'SOLID', color: { r, g, b }, opacity: a }];
    }
  }

  if (data.Children && data.Children.length > 0 && node.type === 'FRAME') {
    for (const childData of data.Children) {
      const childNode = buildUnityNode(childData);
      node.appendChild(childNode);
    }
  }

  return node;
}
