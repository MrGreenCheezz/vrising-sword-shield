// His own animations on the vampire, the way the mod does it in the game (a line-by-line copy of Client/Anim/PoseSolve.cs
// and the parts of Performer.cs that feed it): each driven joint turns so the line to its next joint points like the
// source's; the vampire keeps his bone lengths; the turn around that line starts from a reference pose (the game's
// idle with the sword). Rig space = Unity axes, as the mod sees it.
import * as THREE from 'three';

const TABLE = [
  ['Pelvis_JNT', 'Spine_JNT', 'pelvis', 'spine_01', 'Left_Hip_JNT', 'Right_Hip_JNT', 'thigh_l', 'thigh_r', true, null],
  ['Left_Hip_JNT', 'Left_Knee_JNT', 'thigh_l', 'calf_l', null, null, null, null, true, null],
  ['Left_Knee_JNT', 'Left_Ankle_JNT', 'calf_l', 'foot_l', null, null, null, null, true, null],
  ['Left_Ankle_JNT', 'Left_Ball_JNT', 'foot_l', 'ball_l', null, null, null, null, true, null],
  ['Right_Hip_JNT', 'Right_Knee_JNT', 'thigh_r', 'calf_r', null, null, null, null, true, null],
  ['Right_Knee_JNT', 'Right_Ankle_JNT', 'calf_r', 'foot_r', null, null, null, null, true, null],
  ['Right_Ankle_JNT', 'Right_Ball_JNT', 'foot_r', 'ball_r', null, null, null, null, true, null],
  ['Spine_JNT', 'Gut_JNT', 'spine_01', 'spine_02', null, null, null, null, false, null],
  ['Gut_JNT', 'Chest_JNT', 'spine_02', 'spine_03', null, null, null, null, false, null],
  ['Chest_JNT', 'Ribcage_JNT|NeckHead01_JNT', 'spine_03', 'neck_01', null, null, null, null, false, null],
  ['Ribcage_JNT', 'NeckBase_JNT', 'spine_03', 'neck_01', 'Left_Collar_JNT', 'Right_Collar_JNT', 'clavicle_l', 'clavicle_r', false, null],
  ['Left_Collar_JNT', 'Left_Shoulder_JNT', 'clavicle_l', 'upperarm_l', null, null, null, null, false, null],
  ['Left_Shoulder_JNT', 'Left_Elbow_JNT', 'upperarm_l', 'lowerarm_l', null, null, null, null, false, null],
  ['Left_Elbow_JNT', 'Left_Wrist_JNT', 'lowerarm_l', 'hand_l', null, null, null, null, false, null],
  ['Left_Wrist_JNT', 'Left_Middle01_JNT', 'hand_l', 'middle_01_l', 'Left_Index01_JNT', 'Left_Pinky01_JNT', 'index_01_l', 'pinky_01_l', false, 'Left_Elbow_roll02_JNT'],
  ['Right_Collar_JNT', 'Right_Shoulder_JNT', 'clavicle_r', 'upperarm_r', null, null, null, null, false, null],
  ['Right_Shoulder_JNT', 'Right_Elbow_JNT', 'upperarm_r', 'lowerarm_r', null, null, null, null, false, null],
  ['Right_Elbow_JNT', 'Right_Wrist_JNT', 'lowerarm_r', 'hand_r', null, null, null, null, false, null],
  ['Right_Wrist_JNT', 'Right_Middle01_JNT', 'hand_r', 'middle_01_r', 'Right_Index01_JNT', 'Right_Pinky01_JNT', 'index_01_r', 'pinky_01_r', false, 'Right_Elbow_roll02_JNT'],
  ['NeckBase_JNT', 'Neck01_JNT', 'neck_01', 'head', null, null, null, null, false, null],
  ['Neck01_JNT', 'Neck02_JNT', 'neck_01', 'head', null, null, null, null, false, null],
  ['Neck02_JNT', 'Head_JNT', 'neck_01', 'head', null, null, null, null, false, null],
];

const V = (x, y, z) => new THREE.Vector3(x, y, z);
const unit = a => { const l = a.length(); return l < 1e-12 ? V(0, 0, 0) : a.clone().multiplyScalar(1 / l); };
const cross = (a, b) => new THREE.Vector3().crossVectors(a, b);
const nlerp = (a, b, w) => {
  const d = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w, s = d < 0 ? -1 : 1;
  return new THREE.Quaternion(a.x + (b.x * s - a.x) * w, a.y + (b.y * s - a.y) * w, a.z + (b.z * s - a.z) * w, a.w + (b.w * s - a.w) * w).normalize();
};
const inv = q => q.clone().invert();
const rotate = (q, v) => v.clone().applyQuaternion(q);
const mul = (a, b) => a.clone().multiply(b);

function fromTo(a, b) {
  const an = unit(a), bn = unit(b), d = an.dot(bn);
  if (d < -0.999999) {
    let axis = cross(an, V(1, 0, 0));
    if (axis.length() < 1e-6) axis = cross(an, V(0, 1, 0));
    axis = unit(axis);
    return new THREE.Quaternion(axis.x, axis.y, axis.z, 0);
  }
  const c = cross(an, bn);
  return new THREE.Quaternion(c.x, c.y, c.z, 1 + d).normalize();
}

function frame(localPrimary, localSide, primary, side) {
  const x1 = unit(localPrimary); let z1 = cross(x1, localSide);
  const x2 = unit(primary); let z2 = cross(x2, side);
  if (z1.length() < 1e-6 || z2.length() < 1e-6) return null;
  z1 = unit(z1); z2 = unit(z2);
  const y1 = cross(z1, x1), y2 = cross(z2, x2);
  const b1 = new THREE.Matrix4().makeBasis(x1, y1, z1), b2 = new THREE.Matrix4().makeBasis(x2, y2, z2);
  const r = b2.multiply(b1.transpose());
  return new THREE.Quaternion().setFromRotationMatrix(r).normalize();
}

export class Solver {
  /** vamp: Vampire (vampire.js); joints: the source's joint names (OwnAnimData.Joints). */
  constructor(vamp, joints) {
    this.v = vamp;
    this.joints = joints;
    const src = n => (n == null ? -1 : joints.indexOf(n));
    const find = n => (n ? vamp.index(n) : -1);
    const first = names => { if (!names) return -1; for (const n of names.split('|')) { const j = find(n); if (j >= 0) return j; } return -1; };
    this.drives = [];
    this.missing = [];
    for (const [joint, child, from, to, sideA, sideB, srcA, srcB, lower, roll] of TABLE) {
      const j = find(joint), c = first(child), f = src(from), t = src(to);
      if (j < 0 || c < 0 || f < 0 || t < 0) { this.missing.push(joint); continue; }
      const d = { name: joint, joint: j, child: c, from: f, to: t, lower, sideA: -1, sideB: -1, srcSideA: -1, srcSideB: -1, srcSideA2: -1, srcSideB2: -1, sideF: 0, ref: null, refSide: null, roll: -1, rollParent: -1 };
      const a = find(sideA), b = find(sideB), sa = src(srcA), sb = src(srcB);
      if (a >= 0 && b >= 0 && sa >= 0 && sb >= 0) { d.sideA = a; d.sideB = b; d.srcSideA = sa; d.srcSideB = sb; }
      if (roll) { d.roll = find(roll); d.rollParent = d.roll >= 0 ? find(joint.replace('Wrist', 'Elbow')) : -1; }
      this.drives.push(d);
    }
    this.pelvis = find('Pelvis_JNT');
    this.lAnkle = find('Left_Ankle_JNT'); this.rAnkle = find('Right_Ankle_JNT');
    this.lWrist = find('Left_Wrist_JNT'); this.rWrist = find('Right_Wrist_JNT');
    this.weapon1 = find('Weapon01_JNT'); this.weapon2 = find('Weapon02_JNT');
    this.sPelvis = src('pelvis'); this.sFootL = src('foot_l'); this.sFootR = src('foot_r');
    this.lHip = find('Left_Hip_JNT'); this.rHip = find('Right_Hip_JNT'); this.lCollar = find('Left_Collar_JNT'); this.rCollar = find('Right_Collar_JNT');
    for (const d of this.drives) {
      const f = { Spine_JNT: 0.25, Gut_JNT: 0.5, Chest_JNT: 0.75 }[d.name] ?? 0;
      if (f <= 0 || d.sideA >= 0) continue;
      d.srcSideA = src('thigh_l'); d.srcSideB = src('thigh_r'); d.srcSideA2 = src('clavicle_l'); d.srcSideB2 = src('clavicle_r'); d.sideF = f;
    }
    const driven = new Set(this.drives.map(d => d.name));
    this.extras = [];
    vamp.names.forEach((n, i) => {
      if (!n.endsWith('_JNT') || driven.has(n)) return;
      const helper = /_roll/i.test(n) || n.includes('VPJ') || n === 'Head_JNT' || n === 'Left_Ball_JNT' || n === 'Right_Ball_JNT';
      if (!helper) return;
      this.extras.push({ name: n, joint: i, lower: n.includes('Hip') || n.includes('Ball') || n.includes('Knee'), ref: null });
    });
    // Performer's constants: the vampire's leg, pelvis and ankle at rest (the measured male values the mod falls back to)
    const kn = vamp.restT[find('Left_Knee_JNT')], an = vamp.restT[find('Left_Ankle_JNT')];
    this.vLeg = (kn ? kn.length() : 0.3499) + (an ? an.length() : 0.483);
    this.c = { K: 1, PelvisRest: V(0, 0.9854, 0.0388), SourcePelvis0: V(0, 0, 0), SourceAnkleStand: 0.097, AnkleStand: 0.0757 };
  }

  /** Takes the vampire's current pose as the reference (the game's idle with the sword). */
  captureReference() {
    const v = this.v;
    for (const d of this.drives) {
      d.ref = v.localRot(d.joint);
      if (d.sideF > 0) {
        const hips = unit(v.pos(this.lHip).sub(v.pos(this.rHip))), collars = unit(v.pos(this.lCollar).sub(v.pos(this.rCollar)));
        const side = unit(hips.clone().add(collars.clone().sub(hips).multiplyScalar(d.sideF)));
        d.refSide = rotate(inv(v.rot(d.joint)), side);
      }
    }
    for (const e of this.extras) e.ref = v.localRot(e.joint);
  }

  sourceLeg(s) {
    const h = this.joints.indexOf('thigh_l'), k = this.joints.indexOf('calf_l'), a = this.joints.indexOf('foot_l');
    return s[k].distanceTo(s[h]) + s[a].distanceTo(s[k]);
  }

  /** Performer.Start: the numbers taken from the clip's first frame. */
  start(first) {
    const p = this.joints.indexOf('pelvis');
    this.c.SourcePelvis0 = first[p].clone();
    this.c.K = this.vLeg / this.sourceLeg(first);
  }

  grip(wrist, weapon) {
    if (wrist < 0 || weapon < 0) return null;
    const v = this.v, wi = inv(v.rot(wrist));
    return { wrist, weapon, rot: mul(wi, v.rot(weapon)).normalize(), offset: rotate(wi, v.pos(weapon).sub(v.pos(wrist))) };
  }

  restore(g, w) {
    if (!g || w < 0.001) return;
    const v = this.v, wr = v.rot(g.wrist);
    const rot = mul(wr, g.rot).normalize(), pos = v.pos(g.wrist).add(rotate(wr, g.offset));
    v.setRot(g.weapon, nlerp(v.rot(g.weapon), rot, w));
    const cur = v.pos(g.weapon);
    v.setPos(g.weapon, cur.add(pos.sub(cur).multiplyScalar(w)));
  }

  /** PoseSolve.Turn: one driven joint, its line (and side line) as the source's, with weight w against the pose it has now. */
  turn(d, s, w) {
    const v = this.v;
    const game = v.rot(d.joint);
    if (d.ref) v.setLocalRot(d.joint, d.ref);
    const cur = v.rot(d.joint);
    const lp = rotate(inv(cur), v.pos(d.child).sub(v.pos(d.joint)));
    const dp = s[d.to].clone().sub(s[d.from]);
    if (lp.length() < 1e-6 || dp.length() < 1e-6) { v.setRot(d.joint, game); return; }
    let target;
    if (d.sideA >= 0) {
      const ls = rotate(inv(cur), v.pos(d.sideA).sub(v.pos(d.sideB)));
      const ds = s[d.srcSideA].clone().sub(s[d.srcSideB]);
      target = frame(lp, ls, dp, ds) ?? mul(fromTo(rotate(cur, lp), dp), cur);
    } else if (d.refSide && d.srcSideA2 >= 0) {
      const hips = unit(s[d.srcSideA].clone().sub(s[d.srcSideB])), collars = unit(s[d.srcSideA2].clone().sub(s[d.srcSideB2]));
      target = frame(lp, d.refSide, dp, hips.clone().add(collars.sub(hips).multiplyScalar(d.sideF))) ?? mul(fromTo(rotate(cur, lp), dp), cur);
    } else target = mul(fromTo(rotate(cur, lp), dp), cur);
    v.setRot(d.joint, nlerp(game, target.normalize(), w));
  }

  /** PoseSolve.Roll: half of the wrist's twist (against its reference, around the forearm) goes to the forearm's roll joint. */
  roll(d, w) {
    const v = this.v;
    if (d.roll < 0 || d.rollParent < 0 || !d.ref || w < 0.001) return;
    const rel = mul(inv(v.rot(d.rollParent)), v.rot(d.joint)).normalize();
    const diff = mul(rel, inv(d.ref)).normalize();
    const axis = unit(rotate(inv(v.rot(d.rollParent)), v.pos(d.joint).sub(v.pos(d.rollParent))));
    const along = diff.x * axis.x + diff.y * axis.y + diff.z * axis.z;
    const twist = new THREE.Quaternion(axis.x * along, axis.y * along, axis.z * along, diff.w).normalize();
    v.setLocalRot(d.roll, mul(nlerp(new THREE.Quaternion(), twist, 0.5 * w), v.localRot(d.roll)));
  }

  /** PoseSolve.SolveLeftArm (0.7.0, the stance): the left arm alone after one source frame, the source's lines taken
   *  relative to its chest and put on the vampire's chest as it stands now. False when it cannot be done. */
  solveLeftArm(s, w) {
    const v = this.v;
    if (w < 0.001) return false;
    const chest = this.drives.find(d => d.name === 'Ribcage_JNT' && d.sideA >= 0);
    if (!chest || !chest.ref) return false;
    const turn = frame(s[chest.to].clone().sub(s[chest.from]), s[chest.srcSideA].clone().sub(s[chest.srcSideB]),
      v.pos(chest.child).sub(v.pos(chest.joint)), v.pos(chest.sideA).sub(v.pos(chest.sideB)));
    if (!turn) return false;
    const r = s.map(p => rotate(turn, p));
    const arm = n => n.startsWith('Left_') && (n.includes('Shoulder') || n.includes('Elbow') || n.includes('Wrist'));
    const g2 = this.grip(this.lWrist, this.weapon2);
    for (const d of this.drives) if (arm(d.name)) this.turn(d, r, w);
    for (const e of this.extras) if (e.ref && arm(e.name)) v.setLocalRot(e.joint, nlerp(v.localRot(e.joint), e.ref, w));
    for (const d of this.drives) if (arm(d.name)) this.roll(d, w);
    this.restore(g2, w);
    return true;
  }

  /** PoseSolve.Solve: s = the source joints' places (rig space), wLow legs and pelvis, wUp the rest. */
  solve(s, wLow, wUp) {
    const v = this.v, c = this.c;
    const g1 = this.grip(this.rWrist, this.weapon1), g2 = this.grip(this.lWrist, this.weapon2);
    if (wLow > 0.001 && this.pelvis >= 0 && this.sPelvis >= 0) {
      const cur = v.pos(this.pelvis);
      const target = V(c.PelvisRest.x + (s[this.sPelvis].x - c.SourcePelvis0.x) * c.K, cur.y, c.PelvisRest.z + (s[this.sPelvis].z - c.SourcePelvis0.z) * c.K);
      v.setPos(this.pelvis, cur.clone().add(target.sub(cur).multiplyScalar(wLow)));
    }
    for (const d of this.drives) {
      const w = d.lower ? wLow : wUp;
      if (w < 0.001) continue;
      this.turn(d, s, w);
    }
    for (const e of this.extras) {
      const w = e.lower ? wLow : wUp;
      if (w < 0.001 || !e.ref) continue;
      v.setLocalRot(e.joint, nlerp(v.localRot(e.joint), e.ref, w));
    }
    for (const d of this.drives) this.roll(d, wUp);
    if (wLow > 0.001 && this.pelvis >= 0 && this.lAnkle >= 0 && this.rAnkle >= 0 && this.sFootL >= 0) {
      const lowest = Math.min(v.pos(this.lAnkle).y, v.pos(this.rAnkle).y);
      const wanted = (Math.min(s[this.sFootL].y, s[this.sFootR].y) - c.SourceAnkleStand) * c.K + c.AnkleStand;
      const lift = (wanted - lowest) * wLow, p = v.pos(this.pelvis);
      v.setPos(this.pelvis, V(p.x, p.y + lift, p.z));
    }
    this.restore(g1, wUp);
    this.restore(g2, wUp);
  }
}

/** His clip's frame at time t: the source joints' places (OwnAnimData: Unity axes, metres, 31 joints a frame). */
export function sampleOwn(clip, data, jointCount, t) {
  const frames = data.length / (jointCount * 3);
  const f = Math.max(0, Math.min(clip.length, t)) * clip.fps;
  const i = Math.min(Math.floor(f), frames - 1), j = Math.min(i + 1, frames - 1), u = f - i;
  const s = new Array(jointCount);
  for (let k = 0; k < jointCount; k++) {
    const a = (i * jointCount + k) * 3, b = (j * jointCount + k) * 3;
    s[k] = V(data[a] + (data[b] - data[a]) * u, data[a + 1] + (data[b + 1] - data[a + 1]) * u, data[a + 2] + (data[b + 2] - data[a + 2]) * u);
  }
  return s;
}
