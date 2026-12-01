// Seeded procedural colony-layout generator (demo).
// Pure JS, no dependencies. Same seed + style => same layout.
// Pipeline: layout algorithm -> typing/palette -> furnishing -> validation (retry on failure) -> plan export.

const W = 60, H = 44;
const E = 0, WALL = 1, FLOOR = 2, DOOR = 3, YARD = 4, PATH = 5;

function RNG(seed) {
  let a = seed >>> 0;
  const next = () => {
    a = (a + 0x6D2B79F5) | 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
  return {
    next,
    int: (lo, hi) => lo + Math.floor(next() * (hi - lo + 1)),
    range: (lo, hi) => lo + next() * (hi - lo),
    chance: p => next() < p,
    pick: arr => arr[Math.floor(next() * arr.length)],
    shuffle: arr => { arr = arr.slice(); for (let i = arr.length - 1; i > 0; i--) { const j = Math.floor(next() * (i + 1)); [arr[i], arr[j]] = [arr[j], arr[i]]; } return arr; },
  };
}

function newLayout() {
  return {
    T: new Uint8Array(W * H), room: new Int16Array(W * H).fill(-1), occ: new Int16Array(W * H).fill(-1),
    res: new Uint8Array(W * H), rooms: [], items: [], pal: null, center: null, hasYard: false,
  };
}
const K = (x, y) => y * W + x;
const inb = (x, y) => x >= 0 && y >= 0 && x < W && y < H;

function carve(L, x, y, w, h, type) {
  const id = L.rooms.length;
  const r = { id, x, y, w, h, type, floor: null };
  L.rooms.push(r);
  for (let yy = y; yy < y + h; yy++) for (let xx = x; xx < x + w; xx++) {
    const k = K(xx, yy), border = xx === x || xx === x + w - 1 || yy === y || yy === y + h - 1;
    if (border) { if (L.T[k] !== FLOOR && L.T[k] !== DOOR) L.T[k] = WALL; }
    else { L.T[k] = FLOOR; L.room[k] = id; }
  }
  return r;
}
const door = (L, x, y) => { L.T[K(x, y)] = DOOR; };

// Split a run of cells into segments that share their end wall cell.
function splitRun(R, start, len, lo, hi) {
  const out = []; let p = start; const end = start + len - 1;
  while (p < end) {
    let s = R.int(lo, hi);
    if (end - (p + s - 1) < lo - 1) s = end - p + 1;
    out.push([p, s]); p += s - 1;
  }
  return out;
}

// ---------------------------------------------------------------- layouts
function genSpine(L, R) {
  const ch = R.pick([4, 5]), dt = R.int(7, 9), db = R.int(7, 9), Wd = R.int(38, 52);
  const Ht = dt + ch + db - 2;
  const x0 = Math.floor((W - Wd) / 2) + R.int(-2, 2), y0 = Math.floor((H - Ht) / 2);
  const ym = y0 + dt - 1, yb = ym + ch - 1;
  const pending = [];
  for (const [x, w] of splitRun(R, x0, Wd, 6, 9)) {
    carve(L, x, y0, w, dt, 'room'); pending.push([x + R.int(1, w - 2), ym]);
    carve(L, x, yb, w, db, 'room'); pending.push([x + R.int(1, w - 2), yb]);
  }
  carve(L, x0, ym, Wd, ch, 'hall');
  pending.forEach(([x, y]) => door(L, x, y));
  door(L, x0, ym + R.int(1, ch - 2));
  if (R.chance(0.6)) door(L, x0 + Wd - 1, ym + R.int(1, ch - 2));
}

function genFort(L, R) {
  const Wd = R.int(34, 46), Ht = R.int(24, 32);
  const x0 = Math.floor((W - Wd) / 2), y0 = Math.floor((H - Ht) / 2);
  const splits = [], leaves = [], minS = 7;
  (function rec(x, y, w, h, dep) {
    const canV = w >= 2 * minS - 1, canH = h >= 2 * minS - 1;
    if ((!canV && !canH) || (dep >= 2 && w <= 20 && h <= 16 && R.chance(0.3))) { leaves.push([x, y, w, h]); return; }
    const v = canV && canH ? (w / h > 1.2 ? true : h / w > 1.2 ? false : R.chance(0.5)) : canV;
    if (v) { const s = R.int(x + minS - 1, x + w - minS); splits.push({ v, line: s, x, y, w, h }); rec(x, y, s - x + 1, h, dep + 1); rec(s, y, x + w - s, h, dep + 1); }
    else { const s = R.int(y + minS - 1, y + h - minS); splits.push({ v, line: s, x, y, w, h }); rec(x, y, w, s - y + 1, dep + 1); rec(x, s, w, y + h - s, dep + 1); }
  })(x0, y0, Wd, Ht, 0);
  leaves.forEach(l => carve(L, l[0], l[1], l[2], l[3], 'room'));
  for (const s of splits) {
    const c = [];
    if (s.v) for (let y = s.y + 1; y < s.y + s.h - 1; y++) { if (L.T[K(s.line - 1, y)] === FLOOR && L.T[K(s.line + 1, y)] === FLOOR) c.push([s.line, y]); }
    else for (let x = s.x + 1; x < s.x + s.w - 1; x++) { if (L.T[K(x, s.line - 1)] === FLOOR && L.T[K(x, s.line + 1)] === FLOOR) c.push([x, s.line]); }
    if (c.length) { const p = R.pick(c); door(L, p[0], p[1]); if (c.length > 12 && R.chance(0.5)) { const q = R.pick(c); door(L, q[0], q[1]); } }
  }
  const ext = [];
  for (let x = x0 + 1; x < x0 + Wd - 1; x++) if (L.T[K(x, y0 + Ht - 2)] === FLOOR) ext.push([x, y0 + Ht - 1]);
  if (ext.length) { const p = R.pick(ext); door(L, p[0], p[1]); }
  if (R.chance(0.5)) { const n = []; for (let x = x0 + 1; x < x0 + Wd - 1; x++) if (L.T[K(x, y0 + 1)] === FLOOR) n.push([x, y0]); if (n.length) { const p = R.pick(n); door(L, p[0], p[1]); } }
}

function genCourt(L, R) {
  const d = R.int(6, 7), Wd = R.int(34, 46), Ht = R.int(26, 32);
  const x0 = Math.floor((W - Wd) / 2), y0 = Math.floor((H - Ht) / 2), x1 = x0 + Wd - 1, y1 = y0 + Ht - 1;
  const pending = [], bottom = [], top = [];
  for (const [x, w] of splitRun(R, x0, Wd, 6, 9)) {
    top.push(carve(L, x, y0, w, d, 'room'));
    bottom.push(carve(L, x, y1 - d + 1, w, d, 'room'));
  }
  // Doors face the yard; corner rooms can't reach it, so they open into their neighbour instead.
  const bandDoors = (rs, wy) => rs.forEach(r => {
    const lo = Math.max(r.x + 1, x0 + d), hi = Math.min(r.x + r.w - 2, x1 - d);
    if (lo <= hi) pending.push([R.int(lo, hi), wy]);
    else pending.push([r.x === x0 ? r.x + r.w - 1 : r.x, r.y + R.int(1, r.h - 2)]);
  });
  bandDoors(top, y0 + d - 1); bandDoors(bottom, y1 - d + 1);
  for (const [y, h] of splitRun(R, y0 + d - 1, Ht - 2 * d + 2, 6, 9)) {
    carve(L, x0, y, d, h, 'room'); pending.push([x0 + d - 1, y + R.int(1, h - 2)]);
    carve(L, x1 - d + 1, y, d, h, 'room'); pending.push([x1 - d + 1, y + R.int(1, h - 2)]);
  }
  for (let y = y0 + d; y <= y1 - d; y++) for (let x = x0 + d; x <= x1 - d; x++) if (L.T[K(x, y)] === E) L.T[K(x, y)] = YARD;
  pending.forEach(([x, y]) => door(L, x, y));
  const g = bottom[Math.floor(bottom.length / 2)];
  g.type = 'hall'; // gatehouse: stays empty so the entrance path is never blocked
  door(L, g.x + R.int(1, g.w - 2), y1);
  L.hasYard = true;
}

function genHuts(L, R) {
  const cx = Math.floor(W / 2) + R.int(-3, 3), cy = Math.floor(H / 2) + R.int(-2, 2);
  const n = R.int(6, 9), pr = R.int(4, 5), base = R.next() * Math.PI * 2, placed = [];
  for (let i = 0; i < n; i++) for (let t = 0; t < 60; t++) {
    const ang = base + i * 2 * Math.PI / n + R.range(-0.25, 0.25), rad = R.int(11, 16), w = R.int(5, 7), h = R.int(5, 7);
    const rx = Math.round(cx + Math.cos(ang) * rad * 1.3 - w / 2), ry = Math.round(cy + Math.sin(ang) * rad * 0.9 - h / 2);
    if (rx < 2 || ry < 2 || rx + w > W - 2 || ry + h > H - 2) continue;
    if (placed.some(p => rx < p.x + p.w + 2 && p.x < rx + w + 2 && ry < p.y + p.h + 2 && p.y < ry + h + 2)) continue;
    if (rx < cx + pr + 3 && rx + w > cx - pr - 3 && ry < cy + pr + 3 && ry + h > cy - pr - 3) continue;
    placed.push(carve(L, rx, ry, w, h, 'room')); break;
  }
  for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) if ((x - cx) ** 2 + (y - cy) ** 2 <= pr * pr && L.T[K(x, y)] === E) L.T[K(x, y)] = YARD;
  L.center = [cx, cy]; L.hasYard = true;
  for (const r of placed) {
    for (const [x, y] of [[r.x, r.y], [r.x + r.w - 1, r.y], [r.x, r.y + r.h - 1], [r.x + r.w - 1, r.y + r.h - 1]]) L.T[K(x, y)] = E; // round the corners
    const dx = cx - (r.x + r.w / 2), dy = cy - (r.y + r.h / 2);
    let x, y, ox = 0, oy = 0;
    if (Math.abs(dx) > Math.abs(dy)) { y = r.y + (r.h >> 1); x = dx > 0 ? r.x + r.w - 1 : r.x; ox = dx > 0 ? 1 : -1; }
    else { x = r.x + (r.w >> 1); y = dy > 0 ? r.y + r.h - 1 : r.y; oy = dy > 0 ? 1 : -1; }
    door(L, x, y);
    let px = x + ox, py = y + oy;
    for (let g = 0; g < 80 && L.T[K(px, py)] !== YARD; g++) {
      if (L.T[K(px, py)] === E) L.T[K(px, py)] = PATH;
      const sx = Math.sign(cx - px), sy = Math.sign(cy - py);
      const tryX = () => { const c = L.T[K(px + sx, py)]; if (sx && (c === E || c === PATH || c === YARD)) { px += sx; return true; } return false; };
      const tryY = () => { const c = L.T[K(px, py + sy)]; if (sy && (c === E || c === PATH || c === YARD)) { py += sy; return true; } return false; };
      if (Math.abs(cx - px) > Math.abs(cy - py) ? !(tryX() || tryY()) : !(tryY() || tryX())) break;
    }
  }
}

// ---------------------------------------------------------------- styles
const STYLES = {
  barracks: { name: 'Spine hall', gen: genSpine, walls: ['BlocksGranite', 'Steel', 'BlocksSlate'], floors: ['Concrete', 'TileGranite', 'WoodPlankFloor'] },
  fortress: { name: 'BSP fortress', gen: genFort, walls: ['BlocksGranite', 'BlocksSlate', 'Steel'], floors: ['Concrete', 'TileGranite'] },
  villa: { name: 'Courtyard villa', gen: genCourt, walls: ['BlocksSandstone', 'BlocksMarble', 'WoodLog'], floors: ['WoodPlankFloor', 'TileSandstone', 'CarpetRed'] },
  tribal: { name: 'Round huts', gen: genHuts, walls: ['WoodLog'], floors: ['WoodPlankFloor', 'Hay'] },
};

// ---------------------------------------------------------------- dressing
const SPECIALS = ['rec', 'hospital', 'workshop'];
const FURN = {
  bedroom: [{ def: 'Bed', w: 1, h: 2, mode: 'wall', n: 1 }, { def: 'Dresser', w: 1, h: 1, mode: 'wall', n: 1, p: 0.7 }, { def: 'Lamp', w: 1, h: 1, mode: 'wall', n: 1 }],
  kitchen: [{ def: 'Stove', w: 3, h: 1, mode: 'wall', n: 1 }, { def: 'Table', w: 2, h: 2, mode: 'center', n: 1 }, { def: 'Lamp', w: 1, h: 1, mode: 'wall', n: 1 }],
  storage: [{ def: 'Shelf', w: 1, h: 2, mode: 'wall', n: 'area/6' }, { def: 'Lamp', w: 1, h: 1, mode: 'wall', n: 1 }],
  rec: [{ def: 'Table', w: 2, h: 2, mode: 'center', n: 1 }, { def: 'Couch', w: 2, h: 1, mode: 'wall', n: 2 }, { def: 'Lamp', w: 1, h: 1, mode: 'wall', n: 2 }],
  hospital: [{ def: 'HospitalBed', w: 1, h: 2, mode: 'wall', n: 'area/8' }, { def: 'Lamp', w: 1, h: 1, mode: 'wall', n: 1 }],
  workshop: [{ def: 'Bench', w: 3, h: 1, mode: 'wall', n: 2 }, { def: 'Lamp', w: 1, h: 1, mode: 'wall', n: 1 }],
  hall: [],
};

function placeItem(L, R, room, def, w, h, mode) {
  const c = [];
  for (const rot of [0, 1]) {
    const ww = rot ? h : w, hh = rot ? w : h;
    for (let y = room.y + 1; y <= room.y + room.h - 1 - hh; y++) for (let x = room.x + 1; x <= room.x + room.w - 1 - ww; x++) {
      let ok = true, touch = false;
      for (let j = 0; j < hh && ok; j++) for (let i = 0; i < ww; i++) {
        const k = K(x + i, y + j);
        if (L.T[k] !== FLOOR || L.room[k] !== room.id || L.occ[k] >= 0 || L.res[k]) { ok = false; break; }
        if (L.T[K(x + i - 1, y + j)] === WALL || L.T[K(x + i + 1, y + j)] === WALL || L.T[K(x + i, y + j - 1)] === WALL || L.T[K(x + i, y + j + 1)] === WALL) touch = true;
      }
      if (ok) c.push({ x, y, ww, hh, rot, touch });
    }
  }
  let pool = c.filter(o => (mode === 'wall' ? o.touch : !o.touch));
  if (!pool.length) pool = c;
  if (!pool.length) return false;
  const o = R.pick(pool), idx = L.items.length;
  L.items.push({ def, x: o.x, y: o.y, w: o.ww, h: o.hh, rot: o.rot });
  for (let j = 0; j < o.hh; j++) for (let i = 0; i < o.ww; i++) L.occ[K(o.x + i, o.y + j)] = idx;
  return true;
}

function dress(L, R, S) {
  const base = R.pick(S.floors), accent = R.pick(S.floors);
  L.pal = { wall: R.pick(S.walls), floor: base, accent };
  // room types: biggest rooms get the special functions, the rest are bedrooms
  const rooms = L.rooms.filter(r => r.type !== 'hall').map(r => ({ r, a: (r.w - 2) * (r.h - 2) + R.range(0, 6) })).sort((a, b) => b.a - a.a).map(o => o.r);
  const specials = ['kitchen', 'storage'].concat(R.shuffle(SPECIALS));
  const k = Math.min(specials.length, Math.max(2, Math.floor(rooms.length / 2.5)));
  rooms.forEach((r, i) => { r.type = i < k ? specials[i] : 'bedroom'; });
  for (const r of L.rooms) r.floor = r.type === 'hospital' ? 'SterileTile' : (R.chance(0.55) ? base : accent);
  // keep 2 cells in front of every door free (indoors and out)
  for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) if (L.T[K(x, y)] === DOOR) {
    for (const [dx, dy] of [[1, 0], [-1, 0], [0, 1], [0, -1]]) for (let s = 1; s <= 2; s++) {
      const nx = x + dx * s, ny = y + dy * s; if (inb(nx, ny) && L.T[K(nx, ny)] !== WALL) L.res[K(nx, ny)] = 1;
    }
  }
  for (const r of L.rooms) {
    const area = (r.w - 2) * (r.h - 2);
    for (const f of FURN[r.type] || []) {
      if (f.p && !R.chance(f.p)) continue;
      const n = typeof f.n === 'number' ? f.n : Math.max(1, Math.floor(area / +f.n.split('/')[1]));
      for (let i = 0; i < n; i++) placeItem(L, R, r, f.def, f.w, f.h, f.mode);
    }
  }
  const yard = []; for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) if (L.T[K(x, y)] === YARD) yard.push([x, y]);
  if (L.center) { const [cx, cy] = L.center; L.items.push({ def: 'Campfire', x: cx, y: cy, w: 1, h: 1, rot: 0 }); L.occ[K(cx, cy)] = L.items.length - 1; }
  else if (yard.length) {
    const mode = R.pick(['garden', 'fountain', 'plain']);
    if (mode === 'fountain') {
      const xs = yard.map(p => p[0]), ys = yard.map(p => p[1]);
      const fx = (Math.min(...xs) + Math.max(...xs)) >> 1, fy = (Math.min(...ys) + Math.max(...ys)) >> 1;
      L.items.push({ def: 'Fountain', x: fx, y: fy, w: 2, h: 2, rot: 0 });
      for (let j = 0; j < 2; j++) for (let i = 0; i < 2; i++) L.occ[K(fx + i, fy + j)] = L.items.length - 1;
    } else if (mode === 'garden') {
      for (const [x, y] of yard) if (!L.res[K(x, y)] && L.occ[K(x, y)] < 0 && R.chance(0.07)) { L.items.push({ def: R.chance(0.3) ? 'Tree' : 'Shrub', x, y, w: 1, h: 1, rot: 0 }); L.occ[K(x, y)] = L.items.length - 1; }
    }
  }
}

// Everything must be reachable from the map edge through doors; furniture blocks.
function validate(L) {
  const pass = k => { const t = L.T[k]; return (t === E || t === FLOOR || t === DOOR || t === YARD || t === PATH) && L.occ[k] < 0; };
  const seen = new Uint8Array(W * H), q = [0]; seen[0] = 1;
  while (q.length) {
    const k = q.pop(), x = k % W, y = (k / W) | 0;
    for (const [dx, dy] of [[1, 0], [-1, 0], [0, 1], [0, -1]]) {
      const nx = x + dx, ny = y + dy; if (!inb(nx, ny)) continue;
      const n = K(nx, ny); if (!seen[n] && pass(n)) { seen[n] = 1; q.push(n); }
    }
  }
  // Fail if a door is cut off or a room is mostly unreachable. Tiny furniture-made pockets are tolerated.
  let bad = 0, pockets = 0;
  const free = new Int32Array(L.rooms.length), reach = new Int32Array(L.rooms.length);
  for (let k = 0; k < W * H; k++) {
    if (L.T[k] === DOOR && !seen[k]) bad += 10;
    if (L.T[k] === FLOOR && L.occ[k] < 0) { free[L.room[k]]++; if (seen[k]) reach[L.room[k]]++; else pockets++; }
  }
  L.rooms.forEach((r, i) => { if (free[i] && reach[i] / free[i] < 0.85) bad += free[i] - reach[i]; });
  const nRooms = L.rooms.filter(r => r.type !== 'hall').length;
  return { ok: bad === 0 && nRooms >= 4, unreachable: bad, pockets, rooms: nRooms };
}

function generate(styleKey, seed) {
  const S = STYLES[styleKey]; let last = null;
  for (let a = 0; a < 40; a++) {
    const R = RNG((Math.imul(seed | 0, 2654435761) + Math.imul(a, 40503)) >>> 0);
    const L = newLayout(); S.gen(L, R); dress(L, R, S);
    const v = validate(L); last = { L, style: styleKey, seed, attempts: a + 1, v };
    if (v.ok) return last;
  }
  return last;
}

// ---------------------------------------------------------------- plan export (what the bridge would receive)
function bounds(L) {
  let x0 = W, y0 = H, x1 = 0, y1 = 0;
  for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) if (L.T[K(x, y)] !== E) { x0 = Math.min(x0, x); y0 = Math.min(y0, y); x1 = Math.max(x1, x); y1 = Math.max(y1, y); }
  return { x0, y0, x1, y1, w: x1 - x0 + 1, h: y1 - y0 + 1 };
}

function exportPlan(res) {
  const { L } = res, b = bounds(L), used = new Uint8Array(W * H), runs = [];
  const isW = (x, y) => inb(x, y) && L.T[K(x, y)] === WALL && !used[K(x, y)];
  for (let y = b.y0; y <= b.y1; y++) for (let x = b.x0; x <= b.x1; x++) if (isW(x, y)) {
    let n = 0; while (isW(x + n, y)) n++;
    if (n >= 2) { for (let i = 0; i < n; i++) used[K(x + i, y)] = 1; runs.push([x - b.x0, y - b.y0, n, 'h']); x += n - 1; }
  }
  for (let x = b.x0; x <= b.x1; x++) for (let y = b.y0; y <= b.y1; y++) if (isW(x, y)) {
    let n = 0; while (isW(x, y + n)) n++;
    for (let i = 0; i < n; i++) used[K(x, y + i)] = 1; runs.push([x - b.x0, y - b.y0, n, 'v']); y += n - 1;
  }
  const doors = [];
  for (let y = b.y0; y <= b.y1; y++) for (let x = b.x0; x <= b.x1; x++) if (L.T[K(x, y)] === DOOR) doors.push([x - b.x0, y - b.y0]);
  return {
    generator: 'proc-demo/1', style: res.style, seed: res.seed, attempts: res.attempts,
    size: [b.w, b.h], anchor: 'bottom-left of footprint at map target cell',
    walls: { stuff: L.pal.wall, runs }, doors: { stuff: L.pal.wall === 'WoodLog' ? 'WoodLog' : 'Steel', cells: doors },
    floors: L.rooms.filter(r => r.type !== 'hall' || true).map(r => ({ room: r.type, stuff: r.floor, rect: [r.x + 1 - b.x0, r.y + 1 - b.y0, r.w - 2, r.h - 2] })),
    furniture: L.items.map(i => ({ def: i.def, at: [i.x - b.x0, i.y - b.y0], size: [i.w, i.h], rot: i.rot })),
  };
}

if (typeof module !== 'undefined') module.exports = { generate, exportPlan, STYLES, W, H, E, WALL, FLOOR, DOOR, YARD, PATH, bounds };
