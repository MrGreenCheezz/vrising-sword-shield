// The game's vampire on the page: skeleton and body as AssetPeek `rig` exported them, and the game's own animation clips
// (AssetPeek `clips`), all from exports/vampire. Poses are kept in Unity's own axes (the numbers the game and the mod
// use); `root` mirrors X once, so three.js draws the model the right way round.
import * as THREE from 'three';

const SIZE = { 0: 4, 1: 2, 2: 1, 3: 1, 4: 2, 5: 2, 6: 1, 7: 1, 8: 2, 9: 2, 10: 4, 11: 4 };

function half(h) {
  const s = h & 0x8000 ? -1 : 1, e = (h >> 10) & 0x1f, f = h & 0x3ff;
  if (e === 0) return s * Math.pow(2, -14) * (f / 1024);
  if (e === 31) return f ? NaN : s * Infinity;
  return s * Math.pow(2, e - 15) * (1 + f / 1024);
}

/** One vertex channel of a Unity mesh (0 position, 1 normal, 4 uv0, 12 weights, 13 bone indices). */
function channel(buf, count, channels, index) {
  const strides = {};
  for (const [st, off, fmt, dim] of channels) {
    const n = dim & 0xf;
    if (n) strides[st] = Math.max(strides[st] ?? 0, off + n * SIZE[fmt]);
  }
  const starts = {};
  let at = 0;
  for (const st of Object.keys(strides).map(Number).sort((a, b) => a - b)) {
    starts[st] = at;
    at += strides[st] * count;
    at = Math.ceil(at / 16) * 16;
  }
  const [st, off, fmt, dim] = channels[index] ?? [0, 0, 0, 0];
  const n = dim & 0xf;
  if (!n) return null;
  const dv = new DataView(buf), out = new Float32Array(count * n);
  for (let v = 0; v < count; v++) {
    for (let k = 0; k < n; k++) {
      const p = starts[st] + v * strides[st] + off + k * SIZE[fmt];
      let x;
      switch (fmt) {
        case 0: x = dv.getFloat32(p, true); break;
        case 1: x = half(dv.getUint16(p, true)); break;
        case 2: x = dv.getUint8(p) / 255; break;
        case 3: x = dv.getInt8(p) / 127; break;
        case 4: x = dv.getUint16(p, true) / 65535; break;
        case 5: x = dv.getInt16(p, true) / 32767; break;
        case 6: x = dv.getUint8(p); break;
        case 7: x = dv.getInt8(p); break;
        case 8: x = dv.getUint16(p, true); break;
        case 9: x = dv.getInt16(p, true); break;
        case 10: x = dv.getUint32(p, true); break;
        default: x = dv.getInt32(p, true);
      }
      out[v * n + k] = x;
    }
  }
  return { n, values: out };
}

export class Vampire {
  constructor(bonesJson) {
    const list = bonesJson.bones;
    this.count = list.length;
    this.names = list.map(b => b.name);
    this.parent = list.map(b => b.parent);
    this.byName = new Map(list.map((b, i) => [b.name, i]));
    this.byCrc = new Map(list.filter(b => b.path).map(b => [b.crc, list.indexOf(b)]));
    this.restT = list.map(b => new THREE.Vector3(...b.t));
    this.restQ = list.map(b => new THREE.Quaternion(...b.r));
    this.restS = list.map(b => new THREE.Vector3(...b.s));
    this.t = this.restT.map(v => v.clone());
    this.q = this.restQ.map(v => v.clone());
    this.s = this.restS.map(v => v.clone());
    this.ver = 0;
    this._mv = new Int32Array(this.count).fill(-1);
    this._m = list.map(() => new THREE.Matrix4());
    this._qv = new Int32Array(this.count).fill(-1);
    this._q = list.map(() => new THREE.Quaternion());
    // three.js side: one Bone per Transform, under a group that mirrors Unity's X
    this.root = new THREE.Group();
    this.root.scale.x = -1;
    this.bones = list.map(b => { const o = new THREE.Bone(); o.name = b.name; return o; });
    list.forEach((b, i) => (b.parent >= 0 ? this.bones[b.parent] : this.root).add(this.bones[i]));
    this.sync();
  }

  index(name) { return this.byName.get(name) ?? -1; }

  reset() {
    for (let i = 0; i < this.count; i++) { this.t[i].copy(this.restT[i]); this.q[i].copy(this.restQ[i]); this.s[i].copy(this.restS[i]); }
    this.ver++;
  }

  /** The joint's place in the rig (Unity axes, scales included). */
  world(i) {
    if (this._mv[i] === this.ver) return this._m[i];
    const m = this._m[i].compose(this.t[i], this.q[i], this.s[i]);
    if (this.parent[i] >= 0) m.premultiply(this.world(this.parent[i]));
    this._mv[i] = this.ver;
    return m;
  }

  /** The joint's turn in the rig (the chain of local turns). */
  worldRot(i) {
    if (this._qv[i] === this.ver) return this._q[i];
    const q = this._q[i].copy(this.q[i]);
    if (this.parent[i] >= 0) q.premultiply(this.worldRot(this.parent[i]));
    this._qv[i] = this.ver;
    return q;
  }

  pos(i) { return new THREE.Vector3().setFromMatrixPosition(this.world(i)); }
  rot(i) { return this.worldRot(i).clone(); }

  setRot(i, wq) {
    const p = this.parent[i];
    const local = p >= 0 ? this.worldRot(p).clone().invert().multiply(wq) : wq.clone();
    this.q[i].copy(local.normalize());
    this.ver++;
  }

  setPos(i, wp) {
    const p = this.parent[i];
    this.t[i].copy(p >= 0 ? wp.clone().applyMatrix4(this.world(p).clone().invert()) : wp);
    this.ver++;
  }

  localRot(i) { return this.q[i].clone(); }
  setLocalRot(i, q) { this.q[i].copy(q).normalize(); this.ver++; }

  /** Copies the pose onto the three.js bones. */
  sync() {
    for (let i = 0; i < this.count; i++) {
      const b = this.bones[i];
      b.position.copy(this.t[i]);
      b.quaternion.copy(this.q[i]);
      b.scale.copy(this.s[i]);
    }
    this.root.updateMatrixWorld(true);
  }
}

/** The body (and the cape, dark) as skinned meshes on the vampire's bones; three.js world = mirrored Unity. */
export async function loadVampire(base) {
  const [bonesJson, parts] = await Promise.all([
    fetch(base + 'bones.json').then(r => r.json()),
    fetch(base + 'rig.json').then(r => r.json()),
  ]);
  const v = new Vampire(bonesJson);
  v.meshes = [];
  const loader = new THREE.TextureLoader();
  for (const part of parts) {
    const [vtx, idx] = await Promise.all([
      fetch(base + part.file + '.vtx').then(r => r.arrayBuffer()),
      fetch(base + part.file + '.idx').then(r => r.arrayBuffer()),
    ]);
    const n = part.vertexCount, ch = part.channels;
    const geo = new THREE.BufferGeometry();
    const pos = channel(vtx, n, ch, 0), nor = channel(vtx, n, ch, 1), uv = channel(vtx, n, ch, 4);
    const w = channel(vtx, n, ch, 12), j = channel(vtx, n, ch, 13);
    geo.setAttribute('position', new THREE.BufferAttribute(pos.values, 3));
    if (nor) geo.setAttribute('normal', new THREE.BufferAttribute(nor.values, 3));
    if (uv) geo.setAttribute('uv', new THREE.BufferAttribute(uv.values, uv.n));
    const skinIndex = new Uint16Array(n * 4), skinWeight = new Float32Array(n * 4);
    for (let i = 0; i < n; i++) {
      for (let k = 0; k < 4; k++) {
        skinIndex[i * 4 + k] = j && k < j.n ? j.values[i * j.n + k] : 0;
        skinWeight[i * 4 + k] = w && k < w.n ? w.values[i * w.n + k] : (k === 0 && !w ? 1 : 0);
      }
    }
    geo.setAttribute('skinIndex', new THREE.Uint16BufferAttribute(skinIndex, 4));
    geo.setAttribute('skinWeight', new THREE.Float32BufferAttribute(skinWeight, 4));
    // triangles, the other way round: the mirror turns the faces
    const raw = part.indexFormat === 1 ? new Uint32Array(idx) : new Uint16Array(idx);
    const tri = [];
    for (const [firstByte, indexCount, topology, baseVertex] of part.submeshes) {
      if (topology !== 0) continue;
      const first = firstByte / raw.BYTES_PER_ELEMENT;
      for (let k = 0; k + 2 < indexCount; k += 3) tri.push(raw[first + k] + baseVertex, raw[first + k + 2] + baseVertex, raw[first + k + 1] + baseVertex);
    }
    geo.setIndex(tri);
    if (!nor) geo.computeVertexNormals();

    let material;
    const mat = part.materials?.[0];
    const bc = mat?.textures?.find(t => t[0] === '_BaseColorMap');
    if (part.part === 'Body_GEO' && bc) {
      const tex = loader.load(base + bc[1] + '.png');
      tex.colorSpace = THREE.SRGBColorSpace;
      material = new THREE.MeshStandardMaterial({ map: tex, roughness: 0.75, metalness: 0 });
    } else {
      material = new THREE.MeshStandardMaterial({ color: 0x3a1418, roughness: 0.9, side: THREE.DoubleSide });
    }
    const mesh = new THREE.SkinnedMesh(geo, material);
    mesh.name = part.part;
    mesh.frustumCulled = false;
    mesh.bindMode = THREE.DetachedBindMode;
    const bones = part.bones.map(b => v.bones[b]);
    const inverses = part.bindposes.map(e => new THREE.Matrix4().set(...e));
    mesh.bind(new THREE.Skeleton(bones, inverses), new THREE.Matrix4());
    mesh.normalizeSkinWeights();
    v.meshes.push(mesh);
  }
  return v;
}

/** A still model of the game (AssetPeek `model`: model.json + parts), e.g. the sword the game hangs on Weapon01_JNT with no
 *  offset. Kept in Unity's numbers: put it under a bone of the vampire (the mirror above turns it and its faces). */
export async function loadStill(base) {
  const parts = await fetch(base + 'model.json').then(r => r.json());
  const group = new THREE.Group(), loader = new THREE.TextureLoader();
  for (const part of parts) {
    const [vtx, idx] = await Promise.all([
      fetch(base + part.file + '.vtx').then(r => r.arrayBuffer()),
      fetch(base + part.file + '.idx').then(r => r.arrayBuffer()),
    ]);
    const n = part.vertexCount, ch = part.channels, geo = new THREE.BufferGeometry();
    const pos = channel(vtx, n, ch, 0), nor = channel(vtx, n, ch, 1), uv = channel(vtx, n, ch, 4);
    geo.setAttribute('position', new THREE.BufferAttribute(pos.values, 3));
    if (nor) geo.setAttribute('normal', new THREE.BufferAttribute(nor.values, 3));
    if (uv) geo.setAttribute('uv', new THREE.BufferAttribute(uv.values, uv.n));
    const raw = part.indexFormat === 1 ? new Uint32Array(idx) : new Uint16Array(idx), tri = [];
    for (const [firstByte, indexCount, topology, baseVertex] of part.submeshes) {
      if (topology !== 0) continue;
      const first = firstByte / raw.BYTES_PER_ELEMENT;
      for (let k = 0; k < indexCount; k++) tri.push(raw[first + k] + baseVertex);
    }
    geo.setIndex(tri);
    if (!nor) geo.computeVertexNormals();
    const bc = part.materials?.[0]?.textures?.find(t => t[0] === '_BaseColorMap');
    const material = new THREE.MeshStandardMaterial({ color: bc ? 0xffffff : 0xb0b4ba, metalness: 0.55, roughness: 0.45 });
    if (bc) { material.map = loader.load(base + bc[1] + '.png'); material.map.colorSpace = THREE.SRGBColorSpace; }
    const mesh = new THREE.Mesh(geo, material);
    mesh.name = part.part;
    mesh.matrixAutoUpdate = false;
    mesh.matrix.fromArray(part.matrix);
    group.add(mesh);
  }
  return group;
}

// ---------------------------------------------------------------- the game's clips

const _e = new THREE.Euler(), _qa = new THREE.Quaternion(), _qb = new THREE.Quaternion();

export class GameClip {
  constructor(json, vampire) {
    this.name = json.name;
    this.length = json.length;
    this.fps = json.fps || 30;
    this.frames = json.frames;
    this.tracks = [];
    for (const tr of json.tracks) {
      const bone = vampire.byCrc.get(tr.path);
      if (bone === undefined) continue;
      let kind = tr.kind, v = tr.v;
      if (kind === 'e') {
        // Unity's euler curves (degrees): Quaternion.Euler(x, y, z) = turn about Z, then X, then Y
        const out = [];
        for (let k = 0; k + 2 < v.length; k += 3) {
          _e.set(v[k] * Math.PI / 180, v[k + 1] * Math.PI / 180, v[k + 2] * Math.PI / 180, 'YXZ');
          _qa.setFromEuler(_e);
          out.push(_qa.x, _qa.y, _qa.z, _qa.w);
        }
        kind = 'r';
        v = out;
      }
      const dim = kind === 'r' ? 4 : 3;
      this.tracks.push({ bone, kind, dim, n: v.length / dim, v: Float32Array.from(v) });
    }
  }

  /** Puts the clip's pose at time t (seconds) on the vampire; joints it does not name keep what they have. */
  apply(vamp, t) {
    const f = Math.max(0, Math.min(this.length, t)) * this.fps;
    const i0 = Math.floor(f), w = f - i0;
    for (const tr of this.tracks) {
      const a = Math.min(i0, tr.n - 1), b = Math.min(i0 + 1, tr.n - 1), v = tr.v, d = tr.dim;
      if (tr.kind === 'r') {
        _qa.set(v[a * 4], v[a * 4 + 1], v[a * 4 + 2], v[a * 4 + 3]);
        if (b !== a && w > 0) { _qb.set(v[b * 4], v[b * 4 + 1], v[b * 4 + 2], v[b * 4 + 3]); _qa.slerp(_qb, w); }
        vamp.q[tr.bone].copy(_qa).normalize();
      } else {
        const target = tr.kind === 't' ? vamp.t[tr.bone] : vamp.s[tr.bone];
        target.set(v[a * d], v[a * d + 1], v[a * d + 2]);
        if (b !== a && w > 0) target.lerp(new THREE.Vector3(v[b * d], v[b * d + 1], v[b * d + 2]), w);
      }
    }
    vamp.ver++;
  }
}

const _clipCache = new Map();
export async function loadGameClip(base, entry, vampire) {
  if (_clipCache.has(entry.name)) return _clipCache.get(entry.name);
  const json = await fetch(base + 'clips/' + encodeURIComponent(entry.file)).then(r => r.json());
  const clip = new GameClip(json, vampire);
  _clipCache.set(entry.name, clip);
  return clip;
}

/** The game's clips as moves: one name without its phase (_Antip, _Exec, _Post ...), the phases in playing order. */
const PHASES = ['Init', 'Antip', 'Exec', 'Travel', 'Loop', 'Landing', 'Post'];
export function groupMoves(index) {
  const moves = new Map();
  for (const c of index) {
    const m = c.name.match(/^(.*)_(Init|Antip|Exec|Travel|Loop|Landing|Post)$/);
    const key = m ? m[1] : c.name, phase = m ? m[2] : '';
    if (!moves.has(key)) moves.set(key, { name: key, phases: [] });
    moves.get(key).phases.push({ phase, entry: c });
  }
  for (const mv of moves.values()) mv.phases.sort((a, b) => PHASES.indexOf(a.phase) - PHASES.indexOf(b.phase));
  return [...moves.values()].sort((a, b) => a.name.localeCompare(b.name));
}
