// The shield on the page, placed the way the game places it: the mod gives the game an attachment (a bone, a shift in
// the bone's own axes, a turn as Unity's Euler angles, a size), the game hangs the shield's model there
// (Client/WeaponModel.cs, PlaceManual / PoseOf). Everything here is in Unity's numbers (rig space, as vampire.js).
//
// In the weapon file (Shared/Packs/swordshield.json):
//   weapons[i].shieldPlace = { "bone": "LeftHand" | "LeftElbow", "position": [x, y, z] cm, "rotation": [x, y, z] deg,
//                              "height": m }         absent = the mod's own place from the hand (as the game shows now)
//   moves[i].shieldKeys    = [ { "t": clip seconds, "position": [x, y, z] cm, "rotation": [x, y, z] deg }, ... ]
//                            corrections of that move: a shift and turn in the shield's own axes on top of its place;
//                            between keys the shield goes smoothly, before the first and after the last it comes from and
//                            goes back to its place (as if there were empty keys at the clip's start and end).
import * as THREE from 'three';

const D = Math.PI / 180;

// HybridBoneEnum names the file may use -> the vampire's joint the game hangs the attachment on
export const BONES = {
  LeftHand: { joint: 'Left_Wrist_JNT', title: 'кисть' },
  LeftElbow: { joint: 'Left_Elbow_JNT', title: 'предплечье' },
};

// the mod's constants (WeaponModel.cs) and his client's [Shield] settings (Size 1, Turn 0, Out 0, Along 0 on 2026-12-12)
const FOREARMS_TALL = 2.0, HANDLE_BAR = 0.012, GRIP_AT = 0.6;
const AUTO = { size: 1, turn: 0, out: 0, along: 0 };

/** Unity's Quaternion.Euler(x, y, z) (degrees): z, then x, then y, around the fixed axes = three's order 'YXZ'. */
export function eulerQ(r) { return new THREE.Quaternion().setFromEuler(new THREE.Euler(r[0] * D, r[1] * D, r[2] * D, 'YXZ')); }
export function qEuler(q) {
  const e = new THREE.Euler().setFromQuaternion(q, 'YXZ');
  return [e.x / D, e.y / D, e.z / D].map(v => Math.round(v * 100) / 100);
}

/** A shield model as the mod reads it (Assets.Shield): 48-byte vertices (position, normal, tangent, uv), 16-bit corners. */
export async function loadShieldModel(name) {
  const base = `/files/shields/${name}/`;
  const [vtx, idx] = await Promise.all([fetch(base + 'part0.vtx'), fetch(base + 'part0.idx')].map(p => p.then(r => {
    if (!r.ok) throw new Error(`нет файла модели щита ${name}`);
    return r.arrayBuffer();
  })));
  const f = new Float32Array(vtx), n = f.length / 12;
  const pos = new Float32Array(n * 3), nor = new Float32Array(n * 3), uv = new Float32Array(n * 2);
  const lo = [Infinity, Infinity, Infinity], hi = [-Infinity, -Infinity, -Infinity];
  for (let i = 0; i < n; i++) {
    for (let k = 0; k < 3; k++) {
      pos[i * 3 + k] = f[i * 12 + k]; nor[i * 3 + k] = f[i * 12 + 3 + k];
      lo[k] = Math.min(lo[k], f[i * 12 + k]); hi[k] = Math.max(hi[k], f[i * 12 + k]);
    }
    // uv as Unity has it: 0 at the picture's bottom, as three reads a loaded picture (flipY)
    uv[i * 2] = f[i * 12 + 10]; uv[i * 2 + 1] = f[i * 12 + 11];
  }
  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.BufferAttribute(pos, 3));
  geo.setAttribute('normal', new THREE.BufferAttribute(nor, 3));
  geo.setAttribute('uv', new THREE.BufferAttribute(uv, 2));
  geo.setIndex(Array.from(new Uint16Array(idx)));
  const tex = new THREE.TextureLoader().load(base + 'shield_bc.png');
  tex.colorSpace = THREE.SRGBColorSpace;
  const mesh = new THREE.Mesh(geo, new THREE.MeshStandardMaterial({ map: tex, roughness: 0.6, metalness: 0.2 }));
  mesh.name = 'shield_' + name;
  return { name, mesh, height: hi[1] - lo[1], width: hi[0] - lo[0], back: lo[2], front: hi[2] };
}

/** The mod's own place (PoseOf): on the left wrist, face = back of the hand, top = thumb side, grip in the fist. */
export function autoPlace(vamp, d) {
  const w = vamp.index('Left_Wrist_JNT');
  const index = vamp.t[vamp.index('Left_Index01_JNT')].clone(), pinky = vamp.t[vamp.index('Left_Pinky01_JNT')].clone();
  const forearm = vamp.t[w].length() * Math.abs(vamp.s[w].x || 1);
  const mid = index.clone().add(pinky).multiplyScalar(0.5);
  const f = mid.clone().normalize();                                                   // towards the knuckles
  const t0 = index.clone().sub(pinky);
  const t = t0.clone().addScaledVector(f, -t0.dot(f)).normalize();                     // the thumb's side
  const b = new THREE.Vector3().crossVectors(f, t).normalize();                        // the back of the (left) hand
  const turn = AUTO.turn * D;
  if (turn) t.multiplyScalar(Math.cos(turn)).addScaledVector(new THREE.Vector3().crossVectors(b, t), Math.sin(turn)).normalize();
  const height = forearm * FOREARMS_TALL * Math.max(0.2, AUTO.size);
  const k = height / Math.max(0.05, d.height);
  const outwards = -(d.back + HANDLE_BAR) * k + AUTO.out * 0.01, along = AUTO.along * 0.01;
  const p = mid.clone().multiplyScalar(GRIP_AT).addScaledVector(b, outwards).addScaledVector(f, along);
  // Quaternion.LookRotation(b, t): z = b, x = up x z, y = z x x
  const z = b.clone(), x = new THREE.Vector3().crossVectors(t, z).normalize(), y = new THREE.Vector3().crossVectors(z, x);
  const q = new THREE.Quaternion().setFromRotationMatrix(new THREE.Matrix4().makeBasis(x, y, z));
  return { bone: 'LeftHand', position: p, rotation: q, height };
}

/** The weapon's place as numbers to show and to write: from the file, else the mod's own. */
export function placeOf(w, vamp, d) {
  const sp = w.shieldPlace;
  if (sp && BONES[sp.bone]) {
    return { bone: sp.bone, position: new THREE.Vector3(...sp.position).multiplyScalar(0.01), rotation: eulerQ(sp.rotation), height: sp.height, auto: false };
  }
  return { ...autoPlace(vamp, d), auto: true };
}

export function writePlace(w, place) {
  const p = place.position;
  w.shieldPlace = {
    bone: place.bone,
    position: [p.x, p.y, p.z].map(v => Math.round(v * 1000) / 10),
    rotation: qEuler(place.rotation),
    height: Math.round(place.height * 1000) / 1000,
  };
}

const smooth = u => u * u * (3 - 2 * u);

/** The move's correction at clip time t: { position (m), rotation } in the shield's own axes. */
export function correctionAt(keys, t, length) {
  const zero = { t: 0, p: new THREE.Vector3(), q: new THREE.Quaternion() };
  const list = (keys ?? []).map(k => ({ t: k.t, p: new THREE.Vector3(...k.position).multiplyScalar(0.01), q: eulerQ(k.rotation) })).sort((a, b) => a.t - b.t);
  if (!list.length) return { position: zero.p, rotation: zero.q };
  if (list[0].t > 1e-4) list.unshift({ ...zero, t: 0 });
  if (list[list.length - 1].t < length - 1e-4) list.push({ t: length, p: new THREE.Vector3(), q: new THREE.Quaternion() });
  if (t <= list[0].t) return { position: list[0].p, rotation: list[0].q };
  for (let i = 0; i + 1 < list.length; i++) {
    const a = list[i], b = list[i + 1];
    if (t > b.t) continue;
    const u = smooth(b.t - a.t < 1e-6 ? 1 : (t - a.t) / (b.t - a.t));
    return { position: a.p.clone().lerp(b.p, u), rotation: a.q.clone().slerp(b.q, u) };
  }
  const z = list[list.length - 1];
  return { position: z.p, rotation: z.q };
}

/** The shield's local place under its bone: the weapon's place with the move's correction on top. */
export function localOf(place, corr) {
  return {
    position: place.position.clone().add(corr.position.clone().applyQuaternion(place.rotation)),
    rotation: place.rotation.clone().multiply(corr.rotation),
  };
}

/** Unity rig space <-> the page's world (X mirrored): a point flips x; a turn keeps x and flips y, z (S R S). */
export const mirrorP = v => new THREE.Vector3(-v.x, v.y, v.z);
export const mirrorQ = q => new THREE.Quaternion(q.x, -q.y, -q.z, q.w);
