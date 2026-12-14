// «Меч и щит» — strikes and weapons page. Reads and writes the mod's weapon file (Shared/Packs/swordshield.json)
// through serve.py; shows his animations on the game's own vampire (exports/vampire), solved the way the mod does it,
// with the timing the mod and the game will use, and the game's own animations of the vampire to look through.
import * as THREE from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import { loadVampire, loadGameClip, groupMoves, loadStill } from './vampire.js';
import { Solver, sampleOwn } from './solve.js';
import { TransformControls } from 'three/addons/controls/TransformControls.js';
import { BONES, loadShieldModel, placeOf, writePlace, correctionAt, localOf, eulerQ, qEuler, mirrorP, mirrorQ } from './shield.js';

// ---------------------------------------------------------------- what the mod does (Client/Anim/Performer.cs)
const BASE_RATE = 1.5;          // a move not fitted to its cast plays at x1.5
const FIT_MIN = 0.75, FIT_MAX = 3.0;
const SLOT = { 0: 'ЛКМ', 1: 'Q', 4: 'E' };

// the checked fields of a weapon file (Shared/Pack.cs, Fields): only these can be changed
const FIELDS = {
  'cast.time': ['Замах до удара', 'с', 'от нажатия до момента, когда игра наносит урон и пускает след и звук'],
  'cast.post': ['После удара', 'с', 'сколько ждать после удара до следующего'],
  'cooldown': ['Перезарядка', 'с', ''],
  'globalCooldown': ['Общая перезарядка', 'с', ''],
  'lifetime': ['Длительность эффекта', 'с', ''],
  'slow.multiplier': ['Скорость движения во время удара', '×', '1 — обычная, 0 — стоять'],
  'slow.in': ['Замедление наступает за', 'с', ''],
  'slow.duration': ['Замедление держится', 'с', ''],
  'slow.out': ['Замедление проходит за', 'с', ''],
  'dash.seconds': ['Рывок длится', 'с', ''],
  'dash.curve': ['Рывок: кривая игры', '№', 'номер кривой из игры; не трогать без нужды'],
  'absorb.maxHealthShare': ['Барьер: доля макс. здоровья', '×', '0.15 = 15%'],
};

const $ = id => document.getElementById(id);
const S = { header: '', pack: null, clips: {}, weapon: 0, cast: null, dirty: false, t: 0, playing: false, speed: 0.25, mode: 'strike', gameMove: null, gameMoves: [], gameIndex: [], shieldModels: [], shieldEdit: 'place', gizmo: null };

// ---------------------------------------------------------------- the file
async function load() {
  const [packText, clips, shieldList] = await Promise.all([fetch('/api/pack').then(r => r.text()), fetch('/api/clips').then(r => r.json()), fetch('/api/shields').then(r => r.json())]);
  S.shieldModels = shieldList;
  const lines = packText.split('\n');
  S.header = lines.filter(l => l.trimStart().startsWith('//')).join('\n');
  S.pack = JSON.parse(lines.filter(l => !l.trimStart().startsWith('//')).join('\n'));
  S.clips = Object.fromEntries(clips.map(c => [c.name, c]));
  for (const c of clips) own[c.name] = { length: c.length, fps: c.fps, joints: c.joints, data: Float32Array.from(c.data) };
  S.dirty = false;
  const sel = $('weapon');
  sel.innerHTML = '';
  S.pack.weapons.forEach((w, i) => sel.add(new Option(`${w.name} (T${String(w.tier).padStart(2, '0')})`, i)));
  sel.value = Math.min(S.weapon, S.pack.weapons.length - 1);
  S.weapon = +sel.value;
  const st = strikes();
  if (!st.find(s => s.cast === S.cast)) S.cast = st[0]?.cast ?? null;
  renderAll();
  if (!vamp) loadModel().catch(e => toast('Не загрузился вампир: ' + e.message, true));
}

function format(p) {
  const one = o => JSON.stringify(o, null, 1).replace(/\n\s*/g, ' ');
  const keys = Object.keys(p), out = ['{'];
  keys.forEach((k, i) => {
    const v = p[k], comma = i < keys.length - 1 ? ',' : '';
    if (Array.isArray(v) && v.length && typeof v[0] === 'object') {
      out.push(`  "${k}": [`);
      v.forEach((e, j) => out.push('    ' + one(e) + (j < v.length - 1 ? ',' : '')));
      out.push('  ]' + comma);
    } else out.push(`  "${k}": ${JSON.stringify(v)}${comma}`);
  });
  out.push('}');
  return (S.header ? S.header + '\n' : '') + out.join('\n') + '\n';
}

function problems() {
  const bad = [];
  for (const m of S.pack.moves) {
    const c = copy(m.cast), clip = S.clips[m.clip];
    const ct = c?.set?.['cast.time'], pt = c?.set?.['cast.post'];
    if (!(ct > 0)) bad.push(`${m.title}: замах должен быть больше 0`);
    if (!(pt >= 0)) bad.push(`${m.title}: «после удара» не может быть меньше 0`);
    if (!clip) bad.push(`${m.title}: нет анимации ${m.clip}`);
    const t = timing(m);
    if (clip && !(t.hs >= 0 && t.hs < t.he && t.he <= clip.length + 1e-6)) bad.push(`${m.title}: удар в анимации должен быть внутри неё и начинаться раньше, чем кончается`);
  }
  for (const c of S.pack.copies) for (const [k, v] of Object.entries(c.set ?? {})) if (!Number.isFinite(v)) bad.push(`${c.name}: ${k} не число`);
  for (const w of S.pack.weapons) if (!w.name?.trim()) bad.push(`оружие ${w.item}: нет названия`);
  const nums = (a, n) => Array.isArray(a) && a.length === n && a.every(Number.isFinite);
  for (const w of S.pack.weapons) {
    const sp = w.shieldPlace;
    if (!sp) continue;
    if (!BONES[sp.bone]) bad.push(`${w.name}: щит на неизвестной кости ${sp.bone}`);
    if (!nums(sp.position, 3) || !nums(sp.rotation, 3)) bad.push(`${w.name}: место щита — не числа`);
    if (!(sp.height >= 0.2 && sp.height <= 2)) bad.push(`${w.name}: высота щита должна быть от 0,2 до 2 м`);
  }
  for (const w of S.pack.weapons) {
    const st = w.stance;
    if (!st) continue;
    if (!S.clips[st.clip]) bad.push(`${w.name}: стойка из анимации ${st.clip}, которой нет`);
    else if (!(st.t >= 0 && st.t <= S.clips[st.clip].length + 1e-6)) bad.push(`${w.name}: момент стойки вне анимации`);
  }
  for (const m of S.pack.moves) for (const k of m.shieldKeys ?? []) {
    const len = S.clips[m.clip]?.length ?? 0;
    if (!(k.t >= 0 && k.t <= len + 1e-6)) bad.push(`${m.title}: поправка щита на ${k.t} с — вне анимации`);
    if (!nums(k.position, 3) || !nums(k.rotation, 3)) bad.push(`${m.title}: поправка щита — не числа`);
  }
  return bad;
}

async function save() {
  const bad = problems();
  if (bad.length) return toast('Не сохранено:\n' + bad.join('\n'), true);
  const r = await fetch('/api/pack', { method: 'PUT', body: format(S.pack) });
  const j = await r.json();
  if (!r.ok) return toast(j.error || 'не сохранено', true);
  S.dirty = false;
  renderState();
  toast('Сохранено в файл оружия мода (старый — в web/backups). В игру попадёт после сборки мода: скажи Claude.');
}

function toast(text, err) {
  const t = $('toast');
  t.textContent = text;
  t.className = err ? 'err' : '';
  t.style.display = 'block';
  t.style.whiteSpace = 'pre-line';
  clearTimeout(toast.h);
  toast.h = setTimeout(() => (t.style.display = 'none'), err ? 9000 : 6000);
}

function changed() { S.dirty = true; renderState(); }
function renderState() {
  $('state').textContent = S.dirty ? 'есть несохранённые изменения' : 'как в файле';
  $('save').classList.toggle('clean', !S.dirty);
}

// ---------------------------------------------------------------- the pack's shape
const copy = name => S.pack.copies.find(c => c.name === name);
const moveOf = cast => S.pack.moves.find(m => m.cast === cast);
const weapon = () => S.pack.weapons[S.weapon];

function strikes() {
  const w = weapon(), buff = w && copy(w.equipBuff), out = [];
  for (const s of buff?.slots?.set ?? []) {
    const g = copy(s.group), casts = [];
    for (const r of g?.refs ?? []) if (moveOf(r.ours)) casts.push(r.ours);
    for (const c of g?.starts ?? []) if (moveOf(c)) casts.push(c);
    casts.forEach((c, i) => out.push({ slot: s.slot, group: s.group, cast: c, key: (SLOT[s.slot] ?? `слот ${s.slot}`) + (casts.length > 1 ? ` ${i + 1}/${casts.length}` : '') }));
  }
  return out;
}

/** The timing the client and the game will use for a move (Performer.Start). Times in clip seconds unless "game". */
function timing(m) {
  const c = copy(m.cast), clip = S.clips[m.clip] ?? { length: 1, hitStart: 0, hitEnd: 0.1, fps: 48 };
  const ct = c?.set?.['cast.time'] ?? 0, pt = c?.set?.['cast.post'] ?? 0;
  const hs = m.hitStart ?? clip.hitStart, he = m.hitEnd ?? clip.hitEnd, mid = (hs + he) / 2;
  let rate = m.rate || BASE_RATE;
  if (m.fitToCast && ct > 0.02 && mid > 0.01) rate = Math.min(FIT_MAX, Math.max(FIT_MIN, mid / ct));
  return { ct, pt, hs, he, mid, rate, clip, damage: ct * rate, next: (ct + pt) * rate, hitGame: mid / rate };
}

/** Everything this move's ability changes besides its cast timing: the cast, what it points at, what it spawns. */
function related(m) {
  const seen = new Set(), list = [], c0 = copy(m.cast);
  const walk = c => {
    if (!c || seen.has(c.name)) return;
    seen.add(c.name);
    list.push(c);
    for (const r of c.refs ?? []) walk(copy(r.ours));
    for (const s of c.spawnOnCast ?? []) walk(copy(s.prefab));
  };
  walk(c0);
  return list;
}

// ---------------------------------------------------------------- panels
const n4 = v => Math.round(v * 10000) / 10000;
const f2 = v => (Math.round(v * 100) / 100).toFixed(2).replace('.', ',');
const f3 = v => (Math.round(v * 1000) / 1000).toFixed(3).replace('.', ',');

function numberRow(label, value, unit, hint, onSet, step = 0.01) {
  const row = document.createElement('div');
  row.className = 'row';
  row.innerHTML = `<label>${label}${unit ? ` <span class="muted">${unit}</span>` : ''}</label>`;
  const inp = document.createElement('input');
  inp.type = 'number'; inp.step = step; inp.value = value ?? '';
  inp.onchange = () => { const v = parseFloat(inp.value.replace(',', '.')); if (Number.isFinite(v)) { onSet(n4(v)); changed(); renderAll(true); } };
  row.appendChild(inp);
  if (hint) { const h = document.createElement('div'); h.className = 'hint'; h.textContent = hint; row.appendChild(h); }
  return row;
}

function textField(label, value, onSet, area) {
  const d = document.createElement('div');
  d.className = 'field';
  d.innerHTML = `<div>${label}</div>`;
  const inp = document.createElement(area ? 'textarea' : 'input');
  if (!area) inp.type = 'text';
  inp.value = value ?? '';
  inp.oninput = () => { onSet(inp.value); changed(); };
  d.appendChild(inp);
  return d;
}

function renderAll(keepTrail) {
  renderState();
  const list = $('strikes');
  list.innerHTML = '';
  for (const s of strikes()) {
    const m = moveOf(s.cast), t = timing(m);
    const d = document.createElement('div');
    d.className = 'strike' + (S.mode === 'strike' && s.cast === S.cast ? ' sel' : '');
    d.innerHTML = `<span class="key">${s.key}</span><span>${m.title}<br><span class="muted">${m.clip}, урон через ${f2(t.ct)} с</span></span>`;
    d.onclick = () => { S.mode = 'strike'; S.cast = s.cast; S.t = 0; renderAll(); };
    list.appendChild(d);
  }
  {
    // (0.7.0) the stance: the left arm while no strike plays
    const st = weapon()?.stance, d = document.createElement('div');
    d.className = 'strike' + (S.mode === 'stance' ? ' sel' : '');
    d.innerHTML = `<span class="key">—</span><span>стойка (вне ударов)<br><span class="muted">${st ? `левая рука из ${st.clip}, ${f2(st.t ?? 0)} с` : 'рука как у игры с мечом'}</span></span>`;
    d.onclick = () => { S.mode = 'stance'; S.t = 0; renderAll(); };
    list.appendChild(d);
  }
  renderWeapon();
  if (vamp) renderGameList();
  if (S.mode === 'strike') renderStrike();
  if (S.mode === 'stance') renderStance();
  if (!keepTrail) showAnim().then(() => { if (S.mode === 'game') renderGameMove(); renderShield(); });
  else { applyPose(); buildTrail(); drawTimeline(); renderShield(); }
}

function renderWeapon() {
  const w = weapon(), f = $('weaponForm'), g = $('groupForm');
  f.innerHTML = ''; g.innerHTML = '';
  if (!w) return;
  f.appendChild(textField('Название', w.name, v => { w.name = v; }));
  f.appendChild(textField('Описание', w.description, v => { w.description = v; }, true));
  f.appendChild(numberRow('Тир', w.tier, '', 'T03 — медь, T08 — кровавый', v => { w.tier = Math.round(v); }, 1));
  f.appendChild(textField('Иконка', w.icon, v => { w.icon = v; }));
  const groups = new Set(strikes().map(s => s.group));
  for (const ge of S.pack.groups ?? []) {
    if (!groups.has(ge.group)) continue;
    g.appendChild(textField(`${ge.group}: название`, ge.name, v => { ge.name = v; }));
    const prev = document.createElement('div');
    prev.className = 'preview';
    const upd = () => (prev.textContent = 'В игре: ' + fill(ge.description));
    g.appendChild(textField('описание (числа в {…} берутся из файла)', ge.description, v => { ge.description = v; upd(); }, true));
    upd();
    g.appendChild(prev);
  }
}

function fill(text) {
  return (text ?? '').replace(/\{([A-Za-z0-9_]+)\.([A-Za-z.]+?)(\*([0-9.]+))?(:([^}]+))?\}/g, (all, c, f, _k, k, _f, fmt) => {
    let v = copy(c)?.set?.[f];
    if (v === undefined) return `‹нет числа ${c}.${f}›`;
    if (k) v *= parseFloat(k);
    const dec = fmt && fmt.includes('.') ? fmt.split('.')[1].length : 0;
    return v.toFixed(dec).replace('.', ',');
  });
}

function renderStrike() {
  const f = $('strikeForm'), o = $('otherForm'), v = $('verdict');
  f.innerHTML = ''; o.innerHTML = ''; v.innerHTML = '';
  const m = moveOf(S.cast);
  if (!m) { $('strikeTitle').textContent = 'Удар'; return; }
  const s = strikes().find(x => x.cast === m.cast), c = copy(m.cast), t = timing(m);
  $('strikeTitle').textContent = `${s?.key ?? ''} — ${m.title}`;

  const clipRow = document.createElement('div');
  clipRow.className = 'row';
  clipRow.innerHTML = '<label>Анимация</label>';
  const sel = document.createElement('select');
  for (const name of Object.keys(S.clips)) sel.add(new Option(`${name} (${S.clips[name].title})`, name));
  sel.value = m.clip;
  sel.onchange = () => { m.clip = sel.value; delete m.hitStart; delete m.hitEnd; S.t = 0; changed(); renderAll(); };
  clipRow.appendChild(sel);
  f.appendChild(clipRow);
  f.appendChild(textField('Подпись удара', m.title, val => { m.title = val; }));

  const fit = document.createElement('div');
  fit.className = 'row';
  fit.innerHTML = '<label>Подгонять анимацию под замах <span class="muted">(середина удара = урон)</span></label>';
  const cb = document.createElement('input');
  cb.type = 'checkbox'; cb.checked = !!m.fitToCast;
  cb.onchange = () => { m.fitToCast = cb.checked; changed(); renderAll(true); };
  fit.appendChild(cb);
  f.appendChild(fit);

  c.set ??= {};
  f.appendChild(numberRow(FIELDS['cast.time'][0], t.ct, 'с', FIELDS['cast.time'][2], val => { c.set['cast.time'] = val; }));
  f.appendChild(numberRow(FIELDS['cast.post'][0], t.pt, 'с', FIELDS['cast.post'][2], val => { c.set['cast.post'] = val; }));
  if (m.fitToCast) {
    f.appendChild(numberRow('Скорость анимации', n4(t.rate), '×', 'при подгонке считается сама из замаха; меняешь её — меняется замах', val => { c.set['cast.time'] = n4(t.mid / Math.min(FIT_MAX, Math.max(FIT_MIN, val))); }, 0.05));
  } else {
    f.appendChild(numberRow('Скорость анимации', n4(t.rate), '×', 'без подгонки: своя скорость (обычно 1,5)', val => { m.rate = val; }, 0.05));
  }
  f.appendChild(numberRow('Удар в анимации: начало', n4(t.hs), 'с анимации', 'или тяни оранжевую полосу внизу', val => { m.hitStart = val; }, 1 / 48));
  f.appendChild(numberRow('Удар в анимации: конец', n4(t.he), 'с анимации', '', val => { m.hitEnd = val; }, 1 / 48));
  const auto = document.createElement('button');
  auto.textContent = isShieldMove(m) ? 'Найти удар по скорости щита' : 'Найти удар по скорости клинка';
  auto.title = 'начало и конец — где клинок (или щит) движется быстрее 60% своей наибольшей скорости';
  auto.onclick = () => {
    const sp = S.tipSpeed ?? [];
    if (!sp.length) return;
    let iTop = 0;
    sp.forEach((v, i) => { if (v[1] > sp[iTop][1]) iTop = i; });
    let a = iTop, b = iTop;
    const lim = sp[iTop][1] * 0.6;
    while (a > 0 && sp[a - 1][1] >= lim) a--;
    while (b < sp.length - 1 && sp[b + 1][1] >= lim) b++;
    const fr = frame();
    m.hitStart = n4(Math.round(sp[a][0] / fr) * fr);
    m.hitEnd = n4(Math.max(m.hitStart + fr, Math.round(sp[b][0] / fr) * fr));
    changed();
    renderAll(true);
  };
  f.appendChild(auto);
  f.appendChild(numberRow('Плавный вход', m.fadeIn ?? 0, 'с', '0 — обычные 0,1 с', val => { m.fadeIn = val; }));

  // the verdict: where the hit is in the animation against where the game deals damage
  const diff = t.hitGame - t.ct;
  const lines = [];
  lines.push(`Анимация идёт со скоростью ×${f2(t.rate)}, целиком ${f2(t.clip.length / t.rate)} с.`);
  lines.push(`Удар в анимации (середина) — через <b>${f2(t.hitGame)} с</b> после нажатия.`);
  lines.push(`Игра наносит урон, пускает след и звук через <b>${f2(t.ct)} с</b>.`);
  lines.push(Math.abs(diff) < 0.02 ? '<span class="good">Удар и урон совпадают.</span>'
    : `<span class="bad">Удар в анимации ${diff > 0 ? 'позже' : 'раньше'} урона на ${f2(Math.abs(diff))} с.</span>`);
  lines.push(`Следующий удар можно через ${f2(t.ct + t.pt)} с.`);
  const group = strikes().filter(x => x.group === s?.group);
  if (group.length > 1) {
    const total = group.reduce((a, x) => { const tt = timing(moveOf(x.cast)); return a + tt.ct + tt.pt; }, 0);
    lines.push(`Вся серия ${s.key.split(' ')[0]} (${group.length} удара): ${f2(total)} с.`);
  }
  v.innerHTML = lines.join('<br>');
  if (!m.fitToCast && Math.abs(diff) >= 0.02) {
    const b = document.createElement('button');
    b.textContent = 'Совместить: скорость под замах';
    b.onclick = () => { m.rate = n4(t.mid / t.ct); changed(); renderAll(true); };
    v.appendChild(document.createElement('br'));
    v.appendChild(b);
  }

  for (const rc of related(m)) {
    for (const [k, val] of Object.entries(rc.set ?? {})) {
      if (rc === c && (k === 'cast.time' || k === 'cast.post')) continue;
      const fd = FIELDS[k] ?? [k, '', ''];
      o.appendChild(numberRow(`${fd[0]}${rc === c ? '' : ` <span class="muted">(${rc.name})</span>`}`, val, fd[1], fd[2], nv => { rc.set[k] = k === 'dash.curve' ? Math.round(nv) : nv; }, k === 'dash.curve' ? 1 : 0.01));
    }
  }
  if (!o.childElementCount) o.innerHTML = '<span class="muted">нет</span>';
}

// ---------------------------------------------------------------- 3D: the game's vampire
const view = $('view');
const renderer = new THREE.WebGLRenderer({ antialias: true });
renderer.setPixelRatio(window.devicePixelRatio);
renderer.outputColorSpace = THREE.SRGBColorSpace;
view.appendChild(renderer.domElement);
const scene = new THREE.Scene();
scene.background = new THREE.Color(0x1b1d21);
const camera = new THREE.PerspectiveCamera(40, 1, 0.05, 100);
camera.position.set(-2.2, 1.6, 2.8);
const orbit = new OrbitControls(camera, renderer.domElement);
orbit.target.set(0, 1.0, 0);
orbit.update();
scene.add(new THREE.HemisphereLight(0xffffff, 0x444450, 1.7));
const sun = new THREE.DirectionalLight(0xffffff, 1.9);
sun.position.set(-3, 5, 3);
scene.add(sun);
const grid = new THREE.GridHelper(6, 12, 0x555a62, 0x33363c);
scene.add(grid);

const VAMP = '/files/vampire/';
let vamp = null, solver = null, ready = null;
const own = {};        // his clips: OwnAnimData (name -> {length, fps, data, joints})
let anim = null;       // what plays: { kind: 'strike' | 'game', length, fps, pose(t), phases? }

// the sword in the right hand: the game's own Sanguine sword (exports/vampire/sword), hung like the game hangs it:
// on Weapon01_JNT with no offset (its prefab's HybridEquipmentAttachment: TargetBone 6, offsets 0)
const blade = new THREE.Group();
// the shield: the model the weapon names, hung the way the game hangs the mod's attachment (shield.js): under a bone,
// a shift and turn in its axes, a size; on top of that the move's corrections at this moment
const shield = new THREE.Group();
let shieldModel = null;          // { name, mesh, height, width, back, front }
let BLADE_TIP = new THREE.Vector3(0, 0.91, 0);
let trailLine = null, dmgDot = null;

async function loadModel() {
  vamp = await loadVampire(VAMP);
  scene.add(vamp.root);
  for (const m of vamp.meshes) scene.add(m);
  S.gameIndex = await fetch(VAMP + 'clips/index.json').then(r => r.json());
  S.gameMoves = groupMoves(S.gameIndex);
  ready = await loadGameClip(VAMP, S.gameIndex.find(c => c.name === 'VampireMale_1H_Ready'), vamp);
  // the reference pose of the mod's solver: the game's ready stance with a sword (the mod takes it from a calm frame)
  restPose();
  const anyOwn = Object.values(S.clips)[0];
  solver = new Solver(vamp, anyOwn.joints);
  solver.captureReference();
  vamp.bones[vamp.index('Weapon01_JNT')].add(blade);
  const sword = await loadStill(VAMP + 'sword/');
  blade.add(sword);
  // the blade's tip: the sword's point farthest from the joint (the grip sits on the joint)
  let far = 0;
  sword.traverse(o => {
    if (!o.isMesh) return;
    const a = o.geometry.attributes.position, p = new THREE.Vector3();
    for (let i = 0; i < a.count; i++) { p.fromBufferAttribute(a, i); if (p.length() > far) { far = p.length(); BLADE_TIP = p.clone(); } }
  });
  await ensureShieldModel();
  renderGameList();
  await showAnim();
  renderShield();
}

function restPose() { vamp.reset(); ready.apply(vamp, 0); }

/** His move as the mod plays it: the game's ready pose, then the solver after his clip's joints. */
function strikeAnim(m) {
  const clip = own[m.clip];
  if (!clip) return null;
  const first = sampleOwn(clip, clip.data, clip.joints.length, 0);
  const pelvis = clip.joints.indexOf('pelvis'), rm = m.clip.endsWith('_RM'), root0 = first[pelvis].clone();
  return {
    kind: 'strike', length: clip.length, fps: clip.fps,
    pose(t) {
      restPose();
      solver.start(first);
      const s = sampleOwn(clip, clip.data, clip.joints.length, t);
      if (rm) {
        // the strike's own step is not the mod's to make: the body stays where the game has it (Performer)
        const shift = new THREE.Vector3(s[pelvis].x - root0.x, 0, s[pelvis].z - root0.z);
        for (const p of s) p.sub(shift);
      }
      solver.solve(s, 1, 1);
      vamp.sync();
    },
  };
}

/** A move of the game: its phases one after another (Init, Antip, Exec, Post ...), each at its own length. */
function gameAnim(move, clips) {
  const phases = [];
  let at = 0;
  move.phases.forEach((p, i) => { phases.push({ phase: p.phase || 'клип', start: at, length: clips[i].length, clip: clips[i] }); at += clips[i].length; });
  return {
    kind: 'game', length: Math.max(at, 1 / 30), fps: 30, phases,
    pose(t) {
      vamp.reset();
      let ph = phases[phases.length - 1];
      for (const p of phases) if (t < p.start + p.length) { ph = p; break; }
      ph.clip.apply(vamp, Math.min(ph.length, Math.max(0, t - ph.start)));
      vamp.sync();
    },
  };
}

/** (0.7.0) Outside the strikes: the game's ready stance with the sword, and on it the left arm from the weapon's stance
 *  (PoseSolve.SolveLeftArm: the moment of his animation the file names), the way the mod holds it in the game. */
function stanceAnim() {
  return {
    kind: 'stance', length: Math.max(ready?.length ?? 1, 1 / 30), fps: 30,
    pose(t) {
      vamp.reset();
      ready.apply(vamp, t);
      const st = weapon()?.stance, clip = st && own[st.clip];
      if (clip) solver.solveLeftArm(sampleOwn(clip, clip.data, clip.joints.length, st.t ?? 0), 1);
      vamp.sync();
    },
  };
}

function renderStance() {
  const w = weapon(), f = $('strikeForm'), o = $('otherForm'), v = $('verdict');
  $('strikeTitle').textContent = 'Стойка — левая рука вне ударов';
  f.innerHTML = ''; o.innerHTML = '<span class="muted">стойка — не способность: чисел у неё нет</span>';
  if (!w) return;
  const on = document.createElement('label');
  on.className = 'row';
  on.innerHTML = `<input type="checkbox" ${w.stance ? 'checked' : ''}> своя стойка левой руки со щитом`;
  on.querySelector('input').onchange = e => {
    if (e.target.checked) w.stance = { clip: 'Sword_Attack', t: 0 }; else delete w.stance;
    changed(); renderAll();
  };
  f.appendChild(on);
  if (w.stance) {
    const row = document.createElement('div');
    row.className = 'row';
    row.innerHTML = '<label>Поза из анимации</label>';
    const sel = document.createElement('select');
    for (const name of Object.keys(S.clips)) sel.add(new Option(`${name} (${S.clips[name].title})`, name));
    sel.value = w.stance.clip;
    sel.onchange = () => { w.stance.clip = sel.value; w.stance.t = Math.min(w.stance.t ?? 0, S.clips[sel.value].length); changed(); renderAll(); };
    row.appendChild(sel);
    f.appendChild(row);
    f.appendChild(numberRow('Момент анимации', w.stance.t ?? 0, 'с', `0 – ${f2(S.clips[w.stance.clip]?.length ?? 0)} с: левая рука берётся из этого кадра`,
      x => { w.stance.t = n4(Math.max(0, Math.min(S.clips[w.stance.clip]?.length ?? 0, x))); }));
  }
  v.innerHTML = w.stance
    ? 'Пока не идёт удар (стоя и на ходу), мод держит <b>левую руку</b> — плечо, локоть, кисть — как в выбранном кадре твоей анимации, относительно груди. Всё остальное тело — анимации игры. Удары начинаются из этой позы и возвращаются в неё. На время заклинаний и рывков игры рука отдаётся игре.<br><span class="muted">Здесь тело стоит в стойке игры с мечом (1H_Ready). Место щита правится ниже, как обычно.</span>'
    : 'Своя стойка выключена: левая рука как у игры с мечом, щит ложится по её кисти.';
}

async function showAnim() {
  if (!vamp) return;
  await ensureShieldModel();
  if (S.mode === 'stance') anim = stanceAnim();
  else if (S.mode === 'game' && S.gameMove) {
    const clips = await Promise.all(S.gameMove.phases.map(p => loadGameClip(VAMP, p.entry, vamp)));
    anim = gameAnim(S.gameMove, clips);
  } else {
    const m = moveOf(S.cast);
    anim = m ? strikeAnim(m) : null;
  }
  S.t = Math.min(S.t, anim?.length ?? 0);
  $('legend').hidden = anim?.kind !== 'strike';
  $('legendGame').hidden = anim?.kind !== 'game';
  frameCamera();
  applyPose();
  buildTrail();
  drawTimeline();
}

const W = n => vamp && vamp.index(n) >= 0 ? vamp.bones[vamp.index(n)].getWorldPosition(new THREE.Vector3()) : new THREE.Vector3();

/** Keeps his view direction and zoom, but moves the camera onto where the body is over this animation. */
function frameCamera() {
  if (!anim) return;
  const c = new THREE.Vector3();
  let n = 0;
  for (let s = 0; s <= anim.length + 1e-6; s += anim.length / 12) { anim.pose(s); c.add(W('Pelvis_JNT')); n++; }
  c.divideScalar(n).setY(0.95);
  camera.position.add(c.clone().sub(orbit.target));
  orbit.target.copy(c);
  orbit.update();
}

/** His move's length as the mod plays it; a game move's phases together. */
function modLen() { return anim ? anim.length : 1; }

/** What a move swings: the shield for the shield's moves, else the blade's tip. */
const isShieldMove = m => (m?.clip ?? '').startsWith('Shield_');
function swingPoint(m) {
  if (isShieldMove(m) && shieldModel) return shieldModel.mesh.localToWorld(new THREE.Vector3(0, 0, shieldModel.front));
  return blade.localToWorld(BLADE_TIP.clone());
}

function poseAt(time) {
  if (!anim) return;
  const t = Math.max(0, Math.min(time, anim.length));
  anim.pose(t);
  placeShield(t);
}

function applyPose() { poseAt(S.t); }

/** The path of the blade's tip (or the shield) over the whole animation: grey, orange in the hit, a red ball at the
 *  game's damage; for a game move, red in its Exec phase (where the game hits). */
function buildTrail() {
  if (trailLine) { scene.remove(trailLine); trailLine.geometry.dispose(); trailLine = null; }
  if (dmgDot) { scene.remove(dmgDot); dmgDot = null; }
  S.tipSpeed = [];
  if (!anim) return;
  const m = anim.kind === 'strike' ? moveOf(S.cast) : null, t = m ? timing(m) : null;
  const len = anim.length, pts = [], cols = [];
  const grey = new THREE.Color(0x6d7078), orange = new THREE.Color(0xd98a2b);
  const exec = anim.phases?.find(p => p.phase === 'Exec');
  let last = null;
  const step = 1 / 120;
  for (let s = 0; s <= len + 1e-6; s += step) {
    poseAt(s);
    const p = swingPoint(m);
    // the speed against the pelvis: a step or a dash moves the whole body, the swing is what matters
    const rel = p.clone().sub(W('Pelvis_JNT'));
    if (last) S.tipSpeed.push([s, rel.distanceTo(last) / step]);
    last = rel;
    pts.push(p);
    const hit = t ? s >= t.hs && s <= t.he : exec && s >= exec.start && s <= exec.start + exec.length;
    const c = hit ? orange : grey;
    cols.push(c.r, c.g, c.b);
  }
  S.tipSpeed = S.tipSpeed.map(([sec], i, a) => {
    let sum = 0, n = 0;
    for (let j = Math.max(0, i - 3); j <= Math.min(a.length - 1, i + 3); j++) { sum += a[j][1]; n++; }
    return [sec, sum / n];
  });
  if ($('showTrail').checked) {
    const g = new THREE.BufferGeometry().setFromPoints(pts);
    g.setAttribute('color', new THREE.Float32BufferAttribute(cols, 3));
    trailLine = new THREE.Line(g, new THREE.LineBasicMaterial({ vertexColors: true }));
    scene.add(trailLine);
    const at = t ? t.damage : exec?.start;
    if (at !== undefined && at <= len) {
      poseAt(at);
      dmgDot = new THREE.Mesh(new THREE.SphereGeometry(0.03), new THREE.MeshBasicMaterial({ color: 0xd9534f }));
      dmgDot.position.copy(swingPoint(m));
      scene.add(dmgDot);
    }
  }
  applyPose();
}

function resize() {
  const w = view.clientWidth, h = view.clientHeight;
  renderer.setSize(w, h, false);
  renderer.domElement.style.width = w + 'px';
  renderer.domElement.style.height = h + 'px';
  camera.aspect = w / Math.max(1, h);
  camera.updateProjectionMatrix();
  drawTimeline();
}
new ResizeObserver(resize).observe(view);

// ---------------------------------------------------------------- the shield: its place on the weapon, corrections in moves
const shieldCache = {};
const ZERO = { position: new THREE.Vector3(), rotation: new THREE.Quaternion() };

/** Loads the model the weapon names (once per model) and hangs it in the holder. */
async function ensureShieldModel() {
  const name = weapon()?.shield || 't03';
  if (shieldModel?.name === name) return;
  try {
    shieldCache[name] ??= loadShieldModel(name);
    const d = await shieldCache[name];
    if ((weapon()?.shield || 't03') !== name) return;
    if (shieldModel) shield.remove(shieldModel.mesh);
    shieldModel = d;
    shield.add(d.mesh);
  } catch (e) {
    delete shieldCache[name];
    toast(`Модель щита «${name}» не загрузилась: ${e.message}`, true);
  }
}

/** The weapon's shield place now (from the file, else the mod's own from the hand). */
function curPlace() { return placeOf(weapon(), vamp, shieldModel); }
const boneIndex = place => vamp.index(BONES[place.bone].joint);
const strikeMove = () => (anim?.kind === 'strike' ? moveOf(S.cast) : null);

/** The shield where the game would hang it at clip time t (the pose of that moment must be on the vampire). */
function placeShield(t) {
  if (!vamp || !shieldModel || !weapon()) return;
  const place = curPlace(), m = strikeMove();
  const corr = m ? correctionAt(m.shieldKeys, t, anim.length) : ZERO;
  const local = localOf(place, corr), bi = boneIndex(place), bone = vamp.bones[bi];
  if (shield.parent !== bone) bone.add(shield);
  shield.position.copy(local.position);
  shield.quaternion.copy(local.rotation);
  // the game keeps the part's world size: height / model height, over the bone's own world scale
  const bs = Math.abs(new THREE.Vector3().setFromMatrixScale(vamp.world(bi)).x) || 1;
  shieldModel.mesh.scale.setScalar(place.height / Math.max(0.05, shieldModel.height) / bs);
  shield.updateMatrixWorld(true);
  if (!gizmo.dragging) syncProxy(place, local);
}

// the handles: on a stand-in at the page's root (the vampire hangs under a mirror the handles cannot work through)
const proxy = new THREE.Object3D();
scene.add(proxy);
const gizmo = new TransformControls(camera, renderer.domElement);
gizmo.setSpace('local');
gizmo.setSize(0.75);
scene.add(gizmo.getHelper());
gizmo.addEventListener('dragging-changed', e => {
  orbit.enabled = !e.value;
  if (!e.value) { S.playing = false; $('play').textContent = '▶'; changed(); renderAll(true); }
});
gizmo.addEventListener('objectChange', onGizmo);

function syncProxy(place, local) {
  const m = vamp.world(boneIndex(place)).clone().multiply(new THREE.Matrix4().compose(local.position, local.rotation, new THREE.Vector3(1, 1, 1)));
  const p = new THREE.Vector3(), q = new THREE.Quaternion(), sc = new THREE.Vector3();
  m.decompose(p, q, sc);
  proxy.position.copy(mirrorP(p));
  proxy.quaternion.copy(mirrorQ(q));
  proxy.updateMatrixWorld(true);
}

/** The shield's place under a bone, from where it stands in the rig (Unity numbers). */
function localIn(bi, posU, rotU) {
  const l = vamp.world(bi).clone().invert().multiply(new THREE.Matrix4().compose(posU, rotU, new THREE.Vector3(1, 1, 1)));
  const p = new THREE.Vector3(), q = new THREE.Quaternion(), sc = new THREE.Vector3();
  l.decompose(p, q, sc);
  return { position: p, rotation: q.normalize() };
}

const fpsNow = () => anim?.fps ?? 30;
const keyAt = (m, t) => (m.shieldKeys ?? []).find(k => Math.abs(k.t - t) <= 0.5 / fpsNow() + 1e-6);

function onGizmo() {
  if (!vamp || !shieldModel) return;
  const place = curPlace();
  const local = localIn(boneIndex(place), mirrorP(proxy.position), mirrorQ(proxy.quaternion));
  const m = strikeMove();
  if (S.shieldEdit === 'key' && m) {
    // a correction at this moment: what is on top of the weapon's place, in the shield's own axes
    const inv = place.rotation.clone().invert();
    const cp = local.position.clone().sub(place.position).applyQuaternion(inv), cq = inv.multiply(local.rotation);
    let k = keyAt(m, S.t);
    if (!k) {
      S.t = Math.round(S.t * fpsNow()) / fpsNow();
      k = { t: n4(S.t), position: [0, 0, 0], rotation: [0, 0, 0] };
      m.shieldKeys = [...(m.shieldKeys ?? []), k].sort((a, b) => a.t - b.t);
    }
    k.position = [cp.x, cp.y, cp.z].map(v => Math.round(v * 1000) / 10);
    k.rotation = qEuler(cq);
  } else {
    writePlace(weapon(), { bone: place.bone, position: local.position, rotation: local.rotation, height: place.height });
  }
  S.dirty = true;
  renderState();
  placeShield(S.t);
}

function setGizmo(mode) {
  S.gizmo = S.gizmo === mode ? null : mode;
  if (S.gizmo && shieldModel) { gizmo.setMode(S.gizmo); gizmo.attach(proxy); } else gizmo.detach();
  renderShield();
}

/** Changes the weapon's place keeping the shield where it is now (a new bone, a new number). */
function editPlace(change) {
  const place = curPlace();
  change(place);
  writePlace(weapon(), place);
  changed();
  renderAll(true);
}

function vecRow(label, unit, values, onSet, step) {
  const row = document.createElement('div');
  row.className = 'row vec';
  row.innerHTML = `<label>${label} <span class="muted">${unit}</span></label>`;
  const box = document.createElement('span');
  box.className = 'trio';
  values.forEach((v, i) => {
    const inp = document.createElement('input');
    inp.type = 'number'; inp.step = step; inp.value = Math.round(v * 100) / 100;
    inp.title = 'xyz'[i];
    inp.onchange = () => { const nv = parseFloat(inp.value.replace(',', '.')); if (Number.isFinite(nv)) { const all = [...values]; all[i] = nv; onSet(all); } };
    box.appendChild(inp);
  });
  row.appendChild(box);
  return row;
}

function renderShield() {
  const f = $('shieldForm'), kf = $('shieldKeys');
  f.innerHTML = ''; kf.innerHTML = '';
  const w = weapon();
  if (!w || !vamp || !shieldModel) { f.innerHTML = '<span class="muted">загружается…</span>'; return; }
  const place = curPlace();
  $('shieldWeapon').textContent = `«${w.name}»`;

  const modelRow = document.createElement('div');
  modelRow.className = 'row';
  modelRow.innerHTML = '<label>Модель</label>';
  const ms = document.createElement('select');
  for (const sm of S.shieldModels ?? []) ms.add(new Option(sm.title, sm.name));
  ms.value = w.shield || 't03';
  ms.onchange = async () => { w.shield = ms.value; changed(); await ensureShieldModel(); renderAll(true); };
  modelRow.appendChild(ms);
  f.appendChild(modelRow);
  if (!(S.shieldModels ?? []).find(x => x.name === (w.shield || 't03'))?.inMod)
    f.insertAdjacentHTML('beforeend', '<div class="hint warn">Этой модели нет внутри мода: при сборке её надо будет положить в мод (сделаю на шаге с модом).</div>');

  const boneRow = document.createElement('div');
  boneRow.className = 'row';
  boneRow.innerHTML = '<label>Крепится к</label>';
  const bs = document.createElement('select');
  bs.add(new Option('как сейчас в игре (мод сам, на кисти)', 'auto'));
  for (const [k, b] of Object.entries(BONES)) bs.add(new Option(`${b.title} (${k})`, k));
  bs.value = w.shieldPlace ? place.bone : 'auto';
  bs.onchange = () => {
    if (bs.value === 'auto') { delete w.shieldPlace; changed(); renderAll(true); return; }
    // the shield stays where it is in this frame; only the bone that carries it changes
    editPlace(p => {
      const from = vamp.world(boneIndex(p)).clone().multiply(new THREE.Matrix4().compose(p.position, p.rotation, new THREE.Vector3(1, 1, 1)));
      const pp = new THREE.Vector3(), q = new THREE.Quaternion(), sc = new THREE.Vector3();
      from.decompose(pp, q, sc);
      const l = localIn(vamp.index(BONES[bs.value].joint), pp, q);
      p.bone = bs.value; p.position = l.position; p.rotation = l.rotation;
    });
  };
  boneRow.appendChild(bs);
  f.appendChild(boneRow);

  const hRow = document.createElement('div');
  hRow.className = 'row h3';
  hRow.innerHTML = '<label>Высота щита <span class="muted">м</span></label>';
  const hr = document.createElement('input');
  hr.type = 'range'; hr.min = 0.3; hr.max = 1.2; hr.step = 0.01; hr.value = place.height;
  const hn = document.createElement('input');
  hn.type = 'number'; hn.step = 0.01; hn.value = Math.round(place.height * 1000) / 1000;
  hr.oninput = () => { hn.value = hr.value; const p = curPlace(); p.height = +hr.value; writePlace(w, p); S.dirty = true; renderState(); applyPose(); };
  hr.onchange = () => { changed(); renderAll(true); };
  hn.onchange = () => { const v = parseFloat(hn.value.replace(',', '.')); if (v > 0.1 && v < 3) editPlace(p => { p.height = v; }); };
  hRow.append(hr, hn);
  f.appendChild(hRow);

  const pc = place.position.clone().multiplyScalar(100);
  f.appendChild(vecRow('Сдвиг от кости', 'см, по осям кости', [pc.x, pc.y, pc.z], v => editPlace(p => { p.position = new THREE.Vector3(...v).multiplyScalar(0.01); }), 0.5));
  f.appendChild(vecRow('Поворот', '° (как у игры)', qEuler(place.rotation), v => editPlace(p => { p.rotation = eulerQ(v); }), 5));
  if (place.auto) f.insertAdjacentHTML('beforeend', '<div class="hint">Сейчас место считает сам мод, как в игре. Любая правка запишет его числами в файл.</div>');

  const tools = document.createElement('div');
  tools.className = 'tools';
  for (const [mode, label] of [['translate', '✥ Двигать'], ['rotate', '⟳ Вращать']]) {
    const b = document.createElement('button');
    b.textContent = label;
    b.classList.toggle('on', S.gizmo === mode);
    b.onclick = () => setGizmo(mode);
    tools.appendChild(b);
  }
  const back = document.createElement('button');
  back.textContent = 'Как в игре сейчас';
  back.title = 'убрать числа места из файла: мод снова считает место сам';
  back.onclick = () => { delete w.shieldPlace; changed(); renderAll(true); };
  tools.appendChild(back);
  f.appendChild(tools);

  const m = strikeMove();
  const what = document.createElement('div');
  what.className = 'edit-what';
  what.innerHTML = `<span class="muted">Ручки двигают:</span>
    <label><input type="radio" name="sedit" value="place"> место щита (всё оружие, все удары)</label>
    <label><input type="radio" name="sedit" value="key" ${m ? '' : 'disabled'}> поправку в этом ударе, в этот момент</label>`;
  for (const r of what.querySelectorAll('input')) {
    r.checked = r.value === (m ? S.shieldEdit : 'place');
    r.onchange = () => { S.shieldEdit = r.value; renderShield(); };
  }
  f.appendChild(what);

  $('shieldKeysTitle').hidden = !m;
  if (!m) return;
  const keys = m.shieldKeys ?? [];
  if (!keys.length) kf.innerHTML = '<div class="muted">Поправок нет: щит весь удар на своём месте.</div>';
  for (const k of keys) {
    const d = document.createElement('div');
    d.className = 'key' + (keyAt(m, S.t) === k ? ' sel' : '');
    d.innerHTML = `<b>${f3(k.t)} с</b> <span class="muted">сдвиг ${k.position.map(v => f2(v)).join(' ')} см · поворот ${k.rotation.map(v => Math.round(v)).join(' ')}°</span>`;
    const go = document.createElement('button');
    go.textContent = '→'; go.title = 'перейти к этому моменту';
    go.onclick = () => { S.playing = false; $('play').textContent = '▶'; setT(k.t); renderShield(); };
    const del = document.createElement('button');
    del.textContent = '×'; del.title = 'убрать эту поправку';
    del.onclick = () => { m.shieldKeys = keys.filter(x => x !== k); if (!m.shieldKeys.length) delete m.shieldKeys; changed(); renderAll(true); };
    d.append(go, del);
    kf.appendChild(d);
  }
  const add = document.createElement('button');
  add.textContent = `+ Поправка в этот момент (${f3(S.t)} с)`;
  add.title = 'ставит поправку здесь с тем, как щит стоит сейчас; потом двигай его ручками';
  add.disabled = !!keyAt(m, S.t);
  add.onclick = () => {
    const t = Math.round(S.t * fpsNow()) / fpsNow(), c = correctionAt(m.shieldKeys, t, anim.length);
    m.shieldKeys = [...keys, { t: n4(t), position: [c.position.x, c.position.y, c.position.z].map(v => Math.round(v * 1000) / 10), rotation: qEuler(c.rotation) }].sort((a, b) => a.t - b.t);
    S.shieldEdit = 'key';
    S.t = t;
    if (!S.gizmo) setGizmo('rotate');
    changed(); renderAll(true);
  };
  kf.appendChild(add);
  kf.insertAdjacentHTML('beforeend', '<div class="hint">Поправка — сдвиг и поворот щита только в этом ударе. Между поправками щит идёт плавно, до первой и после последней — от своего места и обратно. На полосе внизу это голубые ромбы: щелчок — перейти, тянуть — сдвинуть по времени.</div>');
}

// ---------------------------------------------------------------- the game's animations: a list to look through
const KINDS = {
  '1H': 'меч', '2H': 'двуручный меч', Axes: 'топоры', Mace: 'булава', Spear: 'копьё', Rapier: 'рапира', TwinBlade: 'двойной клинок',
  Scythe: 'коса', Slashers: 'слешеры', '2WClaws': 'когти', '1HWhip': 'кнут', Crossbow: 'арбалет', '2WPistol': 'пистолеты',
  '2HLongbow': 'лук', Unarmed: 'без оружия', ModSpell: 'заклинания', Modspell: 'заклинания', Emote: 'эмоции', '2W': 'два оружия',
};
function kindOf(name) { return name.replace(/^VampireMale_/, '').split('_')[0]; }

function renderGameList() {
  const sel = $('gameKind'), list = $('gameList');
  if (!sel.options.length) {
    const counts = {};
    for (const mv of S.gameMoves) counts[kindOf(mv.name)] = (counts[kindOf(mv.name)] ?? 0) + 1;
    const kinds = Object.keys(counts).filter(k => !k.startsWith('Mounted')).sort((a, b) => (KINDS[a] ? 0 : 1) - (KINDS[b] ? 0 : 1) || counts[b] - counts[a]);
    sel.add(new Option('все', ''));
    for (const k of kinds) sel.add(new Option(`${KINDS[k] ?? k} (${counts[k]})`, k));
    sel.value = '1H';
    sel.onchange = renderGameList;
    $('gameSearch').oninput = renderGameList;
    $('gameAttacks').onchange = renderGameList;
  }
  const kind = sel.value, words = $('gameSearch').value.trim().toLowerCase().split(/\s+/).filter(Boolean);
  const attacks = $('gameAttacks').checked;
  list.innerHTML = '';
  const shown = S.gameMoves.filter(mv => (!kind || kindOf(mv.name) === kind)
    && (!attacks || mv.phases.some(p => p.phase === 'Exec'))
    && words.every(w => mv.name.toLowerCase().includes(w)));
  for (const mv of shown.slice(0, 300)) {
    const d = document.createElement('div');
    d.className = 'strike' + (S.mode === 'game' && S.gameMove === mv ? ' sel' : '');
    const len = mv.phases.reduce((a, p) => a + p.entry.length, 0);
    d.innerHTML = `<span>${mv.name.replace(/^VampireMale_/, '')}<br><span class="muted">${mv.phases.map(p => p.phase || 'клип').join(' · ')}, ${f2(len)} с</span></span>`;
    d.onclick = () => { S.mode = 'game'; S.gameMove = mv; S.t = 0; renderAll(); };
    list.appendChild(d);
  }
  $('gameCount').textContent = shown.length > 300 ? `показаны 300 из ${shown.length}` : `${shown.length}`;
}

function renderGameMove() {
  const mv = S.gameMove, f = $('strikeForm'), o = $('otherForm'), v = $('verdict');
  $('strikeTitle').textContent = mv.name.replace(/^VampireMale_/, '');
  f.innerHTML = ''; o.innerHTML = '<span class="muted">анимация игры: чисел оружия у неё нет</span>';
  const rows = (anim?.phases ?? []).map(p => `<tr><td>${p.phase}</td><td>${f2(p.start)} – ${f2(p.start + p.length)} с</td><td>${Math.round(p.length * 30)} кадров</td></tr>`).join('');
  f.innerHTML = `<table class="phases"><tr><th>часть</th><th>время</th><th></th></tr>${rows}</table>`;
  const exec = anim?.phases?.find(p => p.phase === 'Exec');
  v.innerHTML = exec
    ? `Игра делит удар на части: <b>Antip</b> — замах, <b>Exec</b> — сам удар, <b>Post</b> — возврат. Каждая часть идёт в свою фазу способности, поэтому у игры удар, след и звук совпадают.<br>Здесь удар (Exec) — с ${f2(exec.start)} по ${f2(exec.start + exec.length)} с.`
    : 'У этой анимации нет части удара (Exec).';
  v.innerHTML += '<br><span class="muted">Назначить её удару оружия — следующий шаг: мод пока играет только твои анимации.</span>';
}

// ---------------------------------------------------------------- playback and timeline
const speeds = [0.1, 0.25, 0.5, 1];
for (const v of speeds) {
  const b = document.createElement('button');
  b.textContent = v === 1 ? 'как в игре' : `×${String(v).replace('.', ',')}`;
  b.dataset.v = v;
  b.onclick = () => { S.speed = v; markSpeed(); };
  $('speeds').appendChild(b);
}
function markSpeed() { for (const b of $('speeds').children) b.classList.toggle('on', +b.dataset.v === S.speed); }
markSpeed();

const clipLen = () => (anim ? modLen() : 1);
const frame = () => 1 / (anim?.fps ?? 48);
const rateNow = () => (anim?.kind === 'strike' ? timing(moveOf(S.cast)).rate : 1);
function setT(t) { S.t = Math.max(0, Math.min(clipLen(), t)); applyPose(); drawTimeline(); if (!drag) renderShield(); }
$('play').onclick = () => { S.playing = !S.playing; if (S.playing && S.t >= clipLen() - 1e-3) S.t = 0; $('play').textContent = S.playing ? '⏸' : '▶'; if (!S.playing) renderShield(); };
$('toStart').onclick = () => setT(0);
$('back').onclick = () => { S.playing = false; $('play').textContent = '▶'; setT(S.t - frame()); };
$('fwd').onclick = () => { S.playing = false; $('play').textContent = '▶'; setT(S.t + frame()); };
$('showTrail').onchange = () => buildTrail();
window.addEventListener('keydown', e => {
  if (e.target.tagName === 'INPUT' || e.target.tagName === 'TEXTAREA' || e.target.tagName === 'SELECT') return;
  if (e.code === 'Space') { e.preventDefault(); $('play').click(); }
  else if (e.code === 'ArrowLeft') $('back').click();
  else if (e.code === 'ArrowRight') $('fwd').click();
  else if (e.code === 'Home') $('toStart').click();
});

const tl = $('timeline');
const PAD = 14;
const xOf = t => PAD + (t / clipLen()) * (tl.width - 2 * PAD);
const tOf = x => ((x - PAD) / (tl.width - 2 * PAD)) * clipLen();

function drawTimeline() {
  const dpr = window.devicePixelRatio || 1;
  const w = tl.clientWidth;
  if (tl.width !== Math.round(w * dpr)) { tl.width = Math.round(w * dpr); tl.height = Math.round(86 * dpr); }
  const g = tl.getContext('2d');
  g.setTransform(1, 0, 0, 1, 0, 0);
  g.clearRect(0, 0, tl.width, tl.height);
  if (!anim || !S.pack) return;
  const m = anim.kind === 'strike' ? moveOf(S.cast) : null;
  const t = m ? timing(m) : { rate: 1, hs: 0, he: 0 }, H = tl.height, len = clipLen();
  g.font = `${11 * dpr}px Segoe UI`;
  // seconds of the clip, and the game's seconds under them
  g.fillStyle = '#9a978f';
  for (let s = 0; s <= len + 1e-6; s += 0.1) {
    const x = xOf(s);
    g.fillRect(x, H - 22 * dpr, 1, Math.abs(s * 10 - Math.round(s * 10)) < 1e-6 && Math.round(s * 10) % 5 === 0 ? 8 * dpr : 4 * dpr);
  }
  for (let s = 0; s <= len + 1e-6; s += 0.5) g.fillText(`${s.toFixed(1).replace('.', ',')} с${m ? ' аним.' : ''}`, xOf(s) + 2, H - 4 * dpr);
  // a game move: its parts (замах, удар, возврат)
  const PH = { Antip: 'rgba(120,150,200,0.35)', Exec: 'rgba(217,83,79,0.55)', Post: 'rgba(92,184,92,0.30)', Init: 'rgba(150,150,150,0.3)' };
  for (const p of anim.phases ?? []) {
    g.fillStyle = PH[p.phase] ?? 'rgba(200,200,120,0.25)';
    g.fillRect(xOf(p.start), 8 * dpr, xOf(p.start + p.length) - xOf(p.start), H - 38 * dpr);
    g.fillStyle = '#d8d5cf';
    g.fillText({ Antip: 'замах', Exec: 'удар', Post: 'возврат', Init: 'начало' }[p.phase] ?? p.phase, xOf(p.start) + 3 * dpr, 20 * dpr);
  }
  // how fast the blade's tip moves (against the body): the hit is where it is fastest
  if (S.tipSpeed?.length) {
    const top = Math.max(...S.tipSpeed.map(v => v[1])) || 1;
    g.strokeStyle = 'rgba(160,190,255,0.85)';
    g.lineWidth = 1.5 * dpr;
    g.beginPath();
    S.tipSpeed.forEach(([s, v], i) => { const x = xOf(s), y = H - 26 * dpr - (v / top) * (H - 40 * dpr); i ? g.lineTo(x, y) : g.moveTo(x, y); });
    g.stroke();
  }
  if (!m) {
    g.fillStyle = '#ffffff';
    g.fillRect(xOf(S.t) - 1, 0, 2 * dpr, H - 22 * dpr);
    $('clock').textContent = `кадр ${Math.round(S.t * 30)} · ${f3(S.t)} с из ${f2(len)} с (${anim.kind === 'stance' ? 'стойка игры с мечом + своя левая рука' : 'анимация игры, как в игре'})`;
    return;
  }
  // the hit
  g.fillStyle = 'rgba(217,138,43,0.55)';
  g.fillRect(xOf(t.hs), 8 * dpr, xOf(t.he) - xOf(t.hs), H - 38 * dpr);
  g.fillStyle = '#d98a2b';
  g.fillRect(xOf(t.hs) - 2 * dpr, 8 * dpr, 4 * dpr, H - 38 * dpr);
  g.fillRect(xOf(t.he) - 2 * dpr, 8 * dpr, 4 * dpr, H - 38 * dpr);
  // the game's damage (trail, sound) and the next strike
  const line = (x, col, label, row) => {
    g.fillStyle = col;
    g.fillRect(x - 1 * dpr, 2 * dpr, 2 * dpr, H - 26 * dpr);
    const w = g.measureText(label).width, lx = x + 4 * dpr + w > tl.width ? x - 4 * dpr - w : x + 4 * dpr;
    g.fillText(label, lx, (14 + 14 * row) * dpr);
  };
  if (t.damage <= len) line(xOf(t.damage), '#e8706b', `урон ${f2(t.ct)} с`, 0);
  if (t.next <= len) line(xOf(t.next), '#6fcf6f', `дальше ${f2(t.ct + t.pt)} с`, 1);
  // the shield's corrections in this move
  for (const k of m.shieldKeys ?? []) {
    const x = xOf(k.t), y = H - 34 * dpr, r = 6 * dpr;
    g.fillStyle = keyAt(m, S.t) === k ? '#bfe9ff' : '#5bc0de';
    g.beginPath(); g.moveTo(x, y - r); g.lineTo(x + r, y); g.lineTo(x, y + r); g.lineTo(x - r, y); g.closePath(); g.fill();
  }
  // now
  g.fillStyle = '#ffffff';
  g.fillRect(xOf(S.t) - 1, 0, 2 * dpr, H - 22 * dpr);
  $('clock').textContent = `кадр ${Math.round(S.t / frame())} · анимация ${f3(S.t)} с · в игре ${f3(S.t / t.rate)} с после нажатия (вся ${f2(len / t.rate)} с)`;
}

let drag = null;
tl.addEventListener('pointerdown', e => {
  if (!anim) return;
  const m = anim.kind === 'strike' ? moveOf(S.cast) : null;
  const dpr = window.devicePixelRatio || 1, x = e.offsetX * dpr, t = m ? timing(m) : null;
  const key = m && (m.shieldKeys ?? []).find(k => Math.abs(x - xOf(k.t)) < 7 * dpr && e.offsetY * dpr > tl.height / 2);
  if (key) { drag = { key, moved: false }; S.playing = false; $('play').textContent = '▶'; setT(key.t); }
  else if (t && Math.abs(x - xOf(t.hs)) < 7 * dpr) drag = 'hs';
  else if (t && Math.abs(x - xOf(t.he)) < 7 * dpr) drag = 'he';
  else { drag = 'now'; S.playing = false; $('play').textContent = '▶'; setT(tOf(x)); }
  tl.setPointerCapture(e.pointerId);
});
tl.addEventListener('pointermove', e => {
  if (!drag) return;
  const m = moveOf(S.cast), dpr = window.devicePixelRatio || 1;
  const fr = frame(), raw = Math.max(0, Math.min(clipLen(), tOf(e.offsetX * dpr)));
  const snapped = Math.round(raw / fr) * fr;
  if (drag === 'now') return setT(raw);
  if (drag.key) {
    if (Math.abs(snapped - drag.key.t) < 1e-6) return;
    drag.key.t = n4(snapped); drag.moved = true; S.dirty = true;
    return setT(drag.key.t);
  }
  const t = timing(m);
  if (drag === 'hs') m.hitStart = n4(Math.min(snapped, t.he - fr));
  else m.hitEnd = n4(Math.max(snapped, t.hs + fr));
  if (m.hitStart === undefined) m.hitStart = n4(t.hs);
  if (m.hitEnd === undefined) m.hitEnd = n4(t.he);
  S.dirty = true;
  drawTimeline();
});
tl.addEventListener('pointerup', () => {
  if (drag?.key) {
    const m = moveOf(S.cast);
    if (drag.moved) { m.shieldKeys.sort((a, b) => a.t - b.t); changed(); renderAll(true); }
  } else if (drag && drag !== 'now') { changed(); renderAll(true); }
  drag = null;
  renderShield();
});

const clock = new THREE.Timer();
function frameLoop() {
  requestAnimationFrame(frameLoop);
  clock.update();
  const dt = Math.min(0.1, clock.getDelta());
  if (S.playing && anim) {
    S.t += dt * S.speed * rateNow();
    if (S.t >= clipLen()) { if ($('loop').checked) S.t = 0; else { S.t = clipLen(); S.playing = false; $('play').textContent = '▶'; } }
    applyPose();
    drawTimeline();
  }
  renderer.render(scene, camera);
}
frameLoop();
window.__ss = { S, scene, camera, orbit, get vamp() { return vamp; }, get anim() { return anim; }, get solver() { return solver; }, blade, shield, timing, moveOf, setT, gizmo, proxy, get shieldModel() { return shieldModel; }, weapon, format, problems };  // for looking in from the console

$('weapon').onchange = () => { S.weapon = +$('weapon').value; S.mode = 'strike'; S.cast = strikes()[0]?.cast ?? null; S.t = 0; renderAll(); };
window.addEventListener('keydown', e => {
  if (e.target.tagName === 'INPUT' || e.target.tagName === 'TEXTAREA' || e.target.tagName === 'SELECT') return;
  if (e.code === 'KeyW') setGizmo('translate');
  else if (e.code === 'KeyE') setGizmo('rotate');
  else if (e.code === 'Escape' && S.gizmo) setGizmo(S.gizmo);
});
$('save').onclick = save;
$('reload').onclick = () => { if (!S.dirty || confirm('Отменить все несохранённые изменения?')) load(); };
window.addEventListener('beforeunload', e => { if (S.dirty) { e.preventDefault(); e.returnValue = ''; } });

load().catch(e => toast('Не загрузился файл оружия: ' + e.message, true));
