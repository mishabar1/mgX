import * as THREE from 'three';
import {MgThree} from './mg.three';

// LIVE PRESENCE - where the other players' pointers, heads and hands are right now.
//
// This is not game state. The server keeps none of it and no rule reads it: the hub passes each
// pose on to everyone else watching the game (NotificationHub.Presence), and that is all. Every
// client sends its own pose a few times a second and draws the others', in the seat's colour:
//   on a screen  - the point of the table the mouse or the finger is on
//   in a headset - the head and both hands

/** One player's pose. A position is [x, y, z]; head and hands add a rotation: [x, y, z, qx, qy, qz, qw]. */
export interface Pose {
  seat: string;
  ptr?: number[] | null;
  head?: number[] | null;
  hands?: number[][] | null;
}

const SAMPLE_EVERY_MS = 100;    // my pose is read, and sent if it changed, ten times a second
const KEEPALIVE_MS = 2000;      // an unchanged pose is repeated this often, so it is not taken for gone
const GONE_AFTER_MS = 5000;     // no pose for this long: that player's marks are hidden
const EASE = 0.35;              // how far a mark moves toward its newest pose each frame

/** One thing drawn for another player, and where its newest pose says it should be. */
interface Mark { obj: THREE.Object3D; pos: THREE.Vector3; quat: THREE.Quaternion; }
interface Remote { group: THREE.Group; ptr: Mark; head: Mark; hands: Mark[]; seen: number; }

const round = (n: number) => Math.round(n * 1000) / 1000;

export class MgPresence {
  private root = new THREE.Group();
  private remotes: { [seat: string]: Remote } = {};
  private raycaster = new THREE.Raycaster();
  private ndc = new THREE.Vector2();
  private pointerOn = false;
  private lastSample = 0;
  private lastSent = 0;
  private lastKey = '';

  /**
   * @param mySeat  my seat id, or '' for a spectator - who sees the others and shows nothing
   * @param tintOf  a seat's colour
   * @param send    hands one pose to the hub
   */
  constructor(private mgThree: MgThree,
              private mySeat: () => string,
              private tintOf: (seat: string) => number,
              private send: (pose: Pose) => void) {
    this.root.name = 'PRESENCE';
    mgThree.scene.add(this.root);
    const el = mgThree.renderer.domElement;
    el.addEventListener('pointermove', this.onPointer);
    el.addEventListener('pointerdown', this.onPointer);
    el.addEventListener('pointerup', this.onPointerUp);
    el.addEventListener('pointerleave', this.onPointerGone);
  }

  dispose() {
    const el = this.mgThree.renderer?.domElement;
    el?.removeEventListener('pointermove', this.onPointer);
    el?.removeEventListener('pointerdown', this.onPointer);
    el?.removeEventListener('pointerup', this.onPointerUp);
    el?.removeEventListener('pointerleave', this.onPointerGone);
    this.root.removeFromParent();
  }

  private onPointer = (e: PointerEvent) => {
    const r = this.mgThree.renderer.domElement.getBoundingClientRect();
    this.ndc.set((e.clientX - r.left) / r.width * 2 - 1, -(e.clientY - r.top) / r.height * 2 + 1);
    this.pointerOn = true;
  };
  // A finger that lifts points at nothing any more; a mouse still does.
  private onPointerUp = (e: PointerEvent) => { if (e.pointerType !== 'mouse') this.pointerOn = false; };
  private onPointerGone = () => { this.pointerOn = false; };

  /** Once a frame (an mg.three frame hook): send my pose when it is due, move the others' marks. */
  tick = () => {
    const now = performance.now();
    if (now - this.lastSample >= SAMPLE_EVERY_MS) {
      this.lastSample = now;
      const pose = this.myPose();
      if (pose) {
        const key = JSON.stringify(pose);
        const showsSomething = !!pose.ptr || !!pose.head;
        if (key !== this.lastKey || (showsSomething && now - this.lastSent >= KEEPALIVE_MS)) {
          this.lastKey = key;
          this.lastSent = now;
          this.send(pose);
        }
      }
    }
    for (const r of Object.values(this.remotes)) {
      r.group.visible = now - r.seen < GONE_AFTER_MS;
      for (const m of [r.ptr, r.head, ...r.hands]) {
        m.obj.position.lerp(m.pos, EASE);
        m.obj.quaternion.slerp(m.quat, EASE);
      }
    }
  };

  private myPose(): Pose | null {
    const seat = this.mySeat();
    if (!seat) return null;
    const xr = this.mgThree.renderer.xr;
    if (xr.isPresenting) {
      const hands: any[] = (this.mgThree.controllers || []).slice(0, 2);
      return { seat, head: worldPose(xr.getCamera()), hands: hands.map(worldPose) };
    }
    // On a screen: the first thing of the scene under the pointer. Not while the pointer is on
    // my own panel - that hangs off the camera and is no part of the table.
    let ptr: number[] | null = null;
    if (this.pointerOn && !this.mgThree.isUiHovered) {
      this.raycaster.setFromCamera(this.ndc, this.mgThree.camera);
      const table = this.mgThree.scene.children.filter(o => o !== this.mgThree.camera && o !== this.root);
      const hit = this.raycaster.intersectObjects(table, true).find(h => (h.object as any).isMesh && shown(h.object));
      if (hit) ptr = [round(hit.point.x), round(hit.point.y), round(hit.point.z)];
    }
    return { seat, ptr };
  }

  /** A pose of another player arrived. */
  receive(pose: Pose) {
    if (!pose?.seat || pose.seat === this.mySeat()) return;
    const r = this.remotes[pose.seat] ??= this.makeRemote(pose.seat);
    r.seen = performance.now();
    aim(r.ptr, pose.ptr);
    aim(r.head, pose.head);
    r.hands.forEach((h, i) => aim(h, pose.hands?.[i]));
  }

  private makeRemote(seat: string): Remote {
    const tint = this.tintOf(seat);
    const group = new THREE.Group();
    this.root.add(group);
    const mark = (obj: THREE.Object3D): Mark => {
      obj.visible = false;
      group.add(obj);
      return { obj, pos: new THREE.Vector3(), quat: new THREE.Quaternion() };
    };
    const solid = new THREE.MeshStandardMaterial({ color: tint, roughness: 0.6 });

    // The pointer: a dot of the seat's colour, the same size on screen at any distance and drawn
    // over whatever it is on.
    const dot = new THREE.Sprite(new THREE.SpriteMaterial({
      map: dotTexture(tint), depthTest: false, depthWrite: false, sizeAttenuation: false, transparent: true,
    }));
    dot.scale.setScalar(0.035);
    dot.renderOrder = 5;   // after the table's own transparent things, before the panels (HUD_RENDER_ORDER)

    // The head, life-size in a world where one unit is one metre (which a headset assumes), with
    // a nose so one can tell where it is looking. A hand is a flat block, long the way it points.
    const head = new THREE.Mesh(new THREE.SphereGeometry(0.12, 20, 14), solid);
    const nose = new THREE.Mesh(new THREE.ConeGeometry(0.04, 0.1, 12), solid);
    nose.rotation.x = -Math.PI / 2;
    nose.position.z = -0.15;
    head.add(nose);
    const hand = () => new THREE.Mesh(new THREE.BoxGeometry(0.08, 0.03, 0.16), solid);

    return { group, ptr: mark(dot), head: mark(head), hands: [mark(hand()), mark(hand())], seen: 0 };
  }
}

/** Point a mark at a new pose, or hide it when that part of the pose is absent. */
function aim(m: Mark, v?: number[] | null) {
  if (!v || v.length < 3) { m.obj.visible = false; return; }
  m.pos.set(v[0], v[1], v[2]);
  if (v.length >= 7) m.quat.set(v[3], v[4], v[5], v[6]);
  // A mark that was hidden starts where it is now told to be, it does not glide in from its old place.
  if (!m.obj.visible) { m.obj.position.copy(m.pos); m.obj.quaternion.copy(m.quat); m.obj.visible = true; }
}

function worldPose(o: THREE.Object3D): number[] {
  const p = o.getWorldPosition(new THREE.Vector3());
  const q = o.getWorldQuaternion(new THREE.Quaternion());
  return [p.x, p.y, p.z, q.x, q.y, q.z, q.w].map(round);
}

/** Is this object drawn? three's raycaster also hits hidden objects. */
function shown(o: THREE.Object3D | null): boolean {
  for (let x = o; x; x = x.parent) if (!x.visible) return false;
  return true;
}

function dotTexture(tint: number): THREE.Texture {
  const c = document.createElement('canvas');
  c.width = c.height = 64;
  const ctx = c.getContext('2d')!;
  ctx.beginPath();
  ctx.arc(32, 32, 22, 0, Math.PI * 2);
  ctx.fillStyle = '#' + tint.toString(16).padStart(6, '0');
  ctx.fill();
  ctx.lineWidth = 6;
  ctx.strokeStyle = '#ffffff';
  ctx.stroke();
  const tex = new THREE.CanvasTexture(c);
  tex.colorSpace = THREE.SRGBColorSpace;
  return tex;
}