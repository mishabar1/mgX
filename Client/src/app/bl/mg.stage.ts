import {GameData} from '../entities/game.data';
import {PlayerData} from '../entities/player.data';
import {ItemData} from '../entities/item.data';
import {AssetData} from '../entities/asset.data';
import {GAMES_BASE} from './mg.three';

// =====================================================================================
// THE HTML STAGE. A 3D game's scene (GameData.table: a tree of items, each with a position, a
// rotation, a scale and an asset) drawn as HTML elements in 3D space, for a phone or a computer
// screen. It is a second way to draw what mg.game.ts draws with three.js, from the same data, and
// like it knows no game: an item is drawn by the type of its asset and by its attributes.
//
// One item -> one element (.st-item) carrying the item's place and turn; its children are inside
// it, so they move with it. Scale is not left to CSS (the browser would draw an element small and
// stretch it, blurred): an item's scale, times its parents', goes into the sizes of what is drawn
// and into the places of its children. What the item looks like is its "body", by asset type:
//   TOKEN     a flat picture lying on the item's XZ plane, with a back
//   CYLINDER  a round disc
//   TEXT3D    letters in the item's XY plane; a text that is not laid down (no turn about x or z) faces the camera
//   ARROW     a flat arrow along the item's +X ("len" attribute)
//   OBJECT    a 3D model, as a cardboard cut-out of its picture (tools/model-pictures) that turns
//             to face the camera; a flat model (a marker) lies on the table instead
//   DIE       the die's picture (dices/d.glb), facing the camera, with the number it shows ("result") over it
//   SOUND     is played
// Each seated player's own table and hand (PlayerData.table / hand: Splendor's gems and cards) are drawn where the
// 3D view puts them: at the seat's avatar, turned to face the middle of the table, then at the seat's
// "tableAnchor" / "handAnchor" ("x,y,z") turned by "tableRot" / "handRot" (degrees; the seat's attribute, else the game's).
// A holder on the viewer's own camera or hand (anchor "camera" / "hand": what a seat holds, a hand of
// cards) is not in the world: its items are drawn flat in a row across the bottom of the screen, in the
// order the server gave them, and only for the holder's owner. Other anchors are not drawn here yet.
// While there is such a row, the scene is drawn in the part of the screen above it.
// An item with a "label" attribute that this seat can click (Durak's TAKE / DONE) is a button: it is
// drawn in the scene, and also given to the page (onButtons) to show as a real button.
// The world's axes are three.js's (x right, y up, z towards the viewer); CSS's y points down, so a
// height is negated, and so are the turns about x and z.
//
// The camera is the world element's transform: it looks at a point from a side (yaw), from a
// height (pitch) and from a distance, starting where the server put this seat's camera; or, as the
// "above" spot, straight down on the table, the seat's side at the bottom.
// One finger or the left mouse button turns it, two fingers or the wheel zoom, two fingers or the
// right button (or Shift) move what it looks at.
//
// "Confirm moves": a click on a move target (a marked or a playable item) does not send it but marks it as pending;
// a second click on it, or confirmPending(), sends it. Any other click, or the move going away, drops it.
// =====================================================================================

/** A model's picture: GameContent/games/model-pictures.json, written by tools/model-pictures. */
interface ModelPicture {
  pic: string;      // the model in its own colours
  clay: string;     // painted white: multiplied by the item's tint
  w: number;        // the picture's size, with the model's footprint taken as 1
  h: number;
  ax: number;       // where the model's origin is in the picture: from the left, from the top (0..1)
  ay: number;
  flat: boolean;    // drawn from straight above: it lies on the table
}

interface StageNode {
  item: ItemData;
  el: HTMLElement;
  parent: HTMLElement;
  body: HTMLElement | null;
  made: string;     // what the body was made from; it is made again when this changes
  scale: Size;      // the item's scale times its parents'
  yaw: number;      // the turn about y of the item's frame, its parents' included (degrees): what faces the camera undoes it
}

interface Size { x: number; y: number; z: number; }

const U = 100;                 // CSS pixels in one world unit
const FOV = 75;                // degrees, top to bottom: the 3D view's camera, for which the server places its cameras
const DEG = Math.PI / 180;
const clamp = (v: number, lo: number, hi: number) => Math.min(hi, Math.max(lo, v));
const div = (cls: string) => { const d = document.createElement('div'); d.className = cls; return d; };
const ONE: Size = {x: 1, y: 1, z: 1};

export class MgStage {

  /** A click on an item that has an action for this seat. */
  onAction: (itemId: string, action: string, at: {x: number, y: number, z: number}) => void = () => {};
  /** The buttons this seat has now: clickable items with a "label". */
  onButtons: (buttons: {id: string, label: string}[]) => void = () => {};
  /** A move now waits for its confirmation (true), or no longer does. */
  onPending: (pending: boolean) => void = () => {};
  /** A move is made in two steps: the target, then its confirmation. */
  confirmMoves = false;

  private static pictures: Promise<{[model: string]: ModelPicture}> | null = null;
  /** The models' pictures (GameContent/games/model-pictures.json), loaded once: the stage's HTML panel shows them too. */
  static pictureList() { return MgStage.pictures ??= fetch(GAMES_BASE + 'model-pictures.json').then(r => r.json()).catch(() => ({})); }
  private static aspects = new Map<string, number>();   // a token picture's width / height, by URL

  private world = div('st-world');
  private nodes = new Map<string, StageNode>();
  private tags = new Map<string, HTMLElement>();
  private pics: {[model: string]: ModelPicture} = {};
  private game?: GameData;
  private waiting?: GameData;      // a state that came while the pictures' list was still loading
  private seat = '';
  private held?: ItemData;         // the holder on this viewer's camera or hand, drawn at the bottom
  private buttons = '';
  private cam = {x: 0, y: 0, z: 0, yaw: 0, pitch: 45, dist: 10};
  private serverCam = '';
  private view: 'seat' | 'above' = 'seat';
  private pending?: StageNode;   // the move waiting for its confirmation
  private dragged = false;
  private gone = false;
  private audio?: AudioContext;
  private cleanup: (() => void)[] = [];

  /** `hand`: where what the viewer holds is drawn (an element across the bottom of the screen). */
  constructor(private host: HTMLElement, private hand: HTMLElement) {
    host.classList.add('st-host');
    host.appendChild(this.world);
    const resize = new ResizeObserver(() => { this.place(); if (this.held) this.hold(this.held, new Set<string>()); });
    resize.observe(host);
    this.cleanup.push(() => resize.disconnect());
    this.gestures();
    this.world.addEventListener('click', ev => this.click(ev));
    hand.addEventListener('click', ev => {
      const el = (ev.target as HTMLElement).closest('.st-hcard') as HTMLElement | null;
      this.act(el ? this.nodes.get(el.dataset['id'] || '') : undefined);
    });
  }

  /** Draw the game for the first time. `seat` is the viewer's seat id, or '' for a spectator. */
  async load(game: GameData, seat: string) {
    this.waiting = game;
    this.seat = seat;
    this.pics = await MgStage.pictureList();
    if (this.gone) return;
    this.game = this.waiting;
    this.waiting = undefined;
    this.held = undefined;
    this.build(this.scene(this.game), this.world, ONE, new Set<string>());
    if (!this.held) this.hand.style.height = '0';
    this.seatTags();
    this.offerButtons();
    this.home();
  }

  /** The game changed: make the scene say so. Items that moved glide; new ones appear, gone ones go. */
  update(game: GameData, seat: string) {
    this.seat = seat;
    if (!this.game) { this.waiting = game; return; }
    const before = this.census();
    this.game = game;
    const seen = new Set<string>();
    const held = !!this.held;
    this.held = undefined;
    this.sync(this.scene(game), this.world, ONE, seen);
    if (!this.held) this.hand.style.height = '0';
    if (held !== !!this.held) this.place();   // a hand came or went: the scene's part of the screen changed
    for (const [id, n] of this.nodes) if (!seen.has(id)) { n.el.remove(); this.nodes.delete(id); }
    this.offerButtons();   // after the gone items went: a game that makes its items anew must not leave old buttons
    this.seatTags();
    if (this.serverCamKey() !== this.serverCam) this.home(true);   // the server moved this seat's camera
    const p = this.pending;
    if (p && (this.nodes.get(p.item.id) !== p || !MgStage.isMove(p) || !p.el.classList.contains('st-click'))) this.setPending();
    this.cue(before, this.census());
  }

  dispose() {
    this.gone = true;
    this.cleanup.forEach(f => f());
    this.audio?.close();
    this.world.remove();
  }

  /** The table, and each seated player's own table and hand (see the top). */
  private scene(game: GameData): ItemData {
    const zero = {x: 0, y: 0, z: 0};
    const group = (id: string, position: object, rotation: object, items: ItemData[]) =>
      ({id, asset: '', position, rotation, scale: ONE, attributes: {}, items, visible: {}, clickActions: {}} as unknown as ItemData);
    const vec = (p: PlayerData, key: string) => {
      const v = String(p.attributes?.[key] ?? game.attributes?.[key] ?? '').split(',').map(Number);
      return v.length >= 3 && v.every(n => !isNaN(n)) ? {x: v[0], y: v[1], z: v[2]} : zero;
    };
    const seats = (game.players || [])
      .filter(p => String(p.type) !== 'EMPTY_SEAT' && (p.table?.items?.length || p.hand?.items?.length))
      .map(p => {
        const a = p.avatar?.position || zero;
        const zone = (key: 'table' | 'hand') => group(p.id + ':' + key, vec(p, key + 'Anchor'), vec(p, key + 'Rot'), p[key] ? [p[key]] : []);
        // as three.js's lookAt: the seat's +z towards the middle, a turn about y, then a tilt about x
        const turn = group(p.id + ':face', zero, {x: Math.atan2(a.y, Math.hypot(a.x, a.z)) / DEG, y: 0, z: 0}, [zone('table'), zone('hand')]);
        return group(p.id + ':seat', a, {x: 0, y: Math.atan2(-a.x, -a.z) / DEG, z: 0}, [turn]);
      });
    return seats.length ? {...game.table, items: [...(game.table.items || []), ...seats]} as ItemData : game.table;
  }

  // ---- the items ----
  private build(item: ItemData, parent: HTMLElement, around: Size, seen: Set<string>) {
    if (MgStage.onScreen(item)) { this.hold(item, seen); return; }
    const el = div('st-item');
    el.dataset['id'] = item.id;
    parent.appendChild(el);
    const n: StageNode = {item, el, parent, body: null, made: '', scale: ONE, yaw: 0};
    this.nodes.set(item.id, n);
    seen.add(item.id);
    this.dress(n, around);
    for (const child of item.items || []) this.build(child, el, n.scale, seen);
  }

  private sync(item: ItemData, parent: HTMLElement, around: Size, seen: Set<string>) {
    if (MgStage.onScreen(item)) { this.hold(item, seen); return; }
    const n = this.nodes.get(item.id);
    if (!n) { this.build(item, parent, around, seen); return; }
    seen.add(item.id);
    if (n.parent !== parent) { parent.appendChild(n.el); n.parent = parent; }
    n.item = item;
    this.dress(n, around);
    for (const child of item.items || []) this.sync(child, n.el, n.scale, seen);
  }

  /** Everything about one item that the screen shows: where it is, what it looks like, what state it is in. \`around\` is its parents' scale. */
  private dress(n: StageNode, around: Size) {
    const it = n.item, a = it.attributes || {};
    const asset = it.asset ? this.game!.assets?.[it.asset] : undefined;
    const pic = asset?.type === 'OBJECT' ? this.pics[asset.frontURL] : undefined;
    // a cut-out faces the camera, so its own turn is not applied
    const p = it.position, r = it.rotation;
    const upright = (asset?.type === 'OBJECT' && !pic?.flat) || asset?.type === 'DIE' || (asset?.type === 'TEXT3D' && Math.abs(r.x) < 1 && Math.abs(r.z) < 1);
    n.yaw = (this.nodes.get(n.parent.dataset['id'] || '')?.yaw || 0) + (upright ? 0 : r.y);
    n.el.style.setProperty('--py', n.yaw + 'deg');
    const s = n.scale = {x: around.x * it.scale.x, y: around.y * it.scale.y, z: around.z * it.scale.z};
    n.el.style.transform = `translate3d(${p.x * around.x * U}px,${-p.y * around.y * U}px,${p.z * around.z * U}px)`
      + (upright ? '' : ` rotateX(${-r.x}deg) rotateY(${r.y}deg) rotateZ(${-r.z}deg)`);

    // "owner": a card whose face only its owner sees; everyone else is shown its back
    const mine = !a['owner'] || a['owner'] === this.seat;
    const marked = !!a['moveMarker'] || a['captureTarget'] == '1';
    const colour = MgStage.colour(a['tint']) || (marked && asset?.type === 'OBJECT' ? '#ffe000' : '');
    const made = [it.asset || '', asset?.type || '', it.text || '', colour, mine, a['len'] || '', a['textColor'] || '', a['result'] || '', s.x, s.y, s.z].join('|');
    if (made !== n.made) {
      n.body?.remove();
      n.body = asset ? this.body(it, asset, pic, colour, mine, s) : null;
      if (n.body) n.el.prepend(n.body);
      n.made = made;
    }

    const action = this.seat ? (it.clickActions?.[this.seat] || it.clickActions?.['']) : null;
    // the words a game writes on the table for VR (attribute "vrText": whose turn, scores, hints) are not drawn:
    // the page has its own lines for them ("what now", the score)
    const shown = (Object.keys(it.visible || {}).length === 0 || (!!this.seat && it.visible[this.seat] === true)) && a['vrText'] != '1';
    const turn = this.game!.attributes?.['turn'];
    const c = n.el.classList;
    c.toggle('st-hidden', !shown);
    c.toggle('st-click', !!action && shown);
    // the board, and a piece of the side that is not to move, stay clickable but do not light up under the pointer
    c.toggle('st-hover', !!action && a['scene'] != '1' && !(a['color'] && turn && a['color'] !== turn));
    c.toggle('st-selected', a['selected'] == '1');
    c.toggle('st-check', a['check'] == '1');
    c.toggle('st-playable', a['playable'] == '1' && mine);
    c.toggle('st-marked', marked);
  }

  private body(it: ItemData, asset: AssetData, pic: ModelPicture | undefined, colour: string, mine: boolean, s: Size): HTMLElement | null {
    const url = (u?: string) => GAMES_BASE + u;
    const a = it.attributes || {};
    switch (asset.type) {

      case 'TOKEN': {
        const b = div('st-body st-token');
        const front = url(asset.frontURL), back = url(asset.backURL || asset.frontURL);
        const face = (cls: string, src: string) => { const f = div(cls); f.style.backgroundImage = `url("${src}")`; return f; };
        b.append(face('st-face', mine ? front : back), face('st-face st-back', back));
        this.sizeToken(b, front, s);
        return b;
      }

      case 'CYLINDER': {   // diameter 1, thickness 0.16, times the asset's scale
        const b = div('st-body st-disc');
        b.style.setProperty('--w', asset.scale.x * s.x * U + 'px');
        b.style.setProperty('--d', asset.scale.z * s.z * U + 'px');
        b.style.setProperty('--t', 0.16 * asset.scale.y * s.y * U + 'px');
        b.style.setProperty('--c', colour || '#ffffff');
        b.append(div('st-disc-rim'), div('st-disc-top'));
        return b;
      }

      case 'TEXT3D': {
        const r = it.rotation, stand = Math.abs(r.x) < 1 && Math.abs(r.z) < 1;
        const b = div('st-body st-text' + (stand ? ' st-stand' : ''));
        b.textContent = it.text || '';
        b.style.fontSize = 0.5 * s.y * U + 'px';
        if (s.x !== s.y) b.style.setProperty('--sx', String(s.x / s.y));
        b.style.color = colour || (a['textColor'] ? '#' + a['textColor'] : '#ff0000');
        return b;
      }

      case 'ARROW': {
        const b = div('st-body st-arrow');
        b.style.setProperty('--len', parseFloat(a['len'] || '1') * s.x * U + 'px');
        b.style.setProperty('--head', 0.42 * s.x * U + 'px');
        b.style.setProperty('--wide', s.z * U + 'px');
        b.style.setProperty('--c', colour || '#ffffff');
        b.append(div('st-arrow-shaft'), div('st-arrow-head'));
        return b;
      }

      case 'OBJECT': {
        if (!pic) { console.warn('[stage] no picture of the model', asset.frontURL, '- make one with tools/model-pictures'); return null; }
        const b = div('st-body ' + (pic.flat ? 'st-flat' : 'st-card'));
        const w = pic.w * asset.scale.x * s.x * U, h = pic.h * (pic.flat ? asset.scale.z * s.z : asset.scale.y * s.y) * U;
        b.style.width = w + 'px';
        b.style.height = h + 'px';
        b.style.left = -pic.ax * w + 'px';
        b.style.top = -pic.ay * h + 'px';
        b.style.transformOrigin = `${pic.ax * 100}% ${pic.ay * 100}%`;
        // the picture sits in a "skin" of its own, so that a glow on the body goes round the model's shape
        const skin = div('st-skin'), img = new Image();
        img.draggable = false;
        img.src = url(colour ? pic.clay : pic.pic);
        skin.append(img);
        if (colour) {   // the tint, in the shape of the model, times the white model's light and shade
          const mask = `url("${url(pic.clay)}") center / 100% 100% no-repeat`;
          skin.style.backgroundColor = colour;
          skin.style.setProperty('-webkit-mask', mask);
          skin.style.setProperty('mask', mask);
          skin.classList.add('st-tinted');
        }
        b.append(skin);
        return b;
      }

      case 'DIE': {   // about two units tall, as the 3D view draws it
        const b = div('st-body st-card st-die'), size = 2 * s.y * U, pic = this.pics['dices/d.glb'];
        Object.assign(b.style, {width: size + 'px', height: size + 'px', left: -size / 2 + 'px', top: -size / 2 + 'px', fontSize: size * 0.32 + 'px'});
        if (pic) { const img = new Image(); img.draggable = false; img.src = url(pic.pic); b.append(img); }
        const n = div('st-die-n');
        n.textContent = parseInt(a['result'] || '0', 10) > 0 ? a['result'] : '?';
        b.append(n);
        return b;
      }

      case 'SOUND': {
        const sound = new Audio(url(asset.frontURL));
        sound.loop = it.playType === 'LOOP';
        sound.play().catch(() => { /* the browser lets a page play only after the user has touched it */ });
        return null;
      }
    }
    return null;
  }

  /** A token is one unit along its longer side; the other follows the picture. */
  private sizeToken(b: HTMLElement, src: string, s: Size) {
    const set = (aspect: number) => {
      b.style.width = (aspect >= 1 ? 1 : aspect) * s.x * U + 'px';
      b.style.height = (aspect >= 1 ? 1 / aspect : 1) * s.z * U + 'px';
    };
    const known = MgStage.aspects.get(src);
    if (known) { set(known); return; }
    set(1);
    const img = new Image();
    img.onload = () => { const aspect = (img.naturalWidth / img.naturalHeight) || 1; MgStage.aspects.set(src, aspect); set(aspect); };
    img.src = src;
  }

  /** "0xE3D5B8" -> "#e3d5b8". */
  private static colour(tint?: string): string {
    const v = parseInt(tint || '', 16);
    return tint && !isNaN(v) ? '#' + v.toString(16).padStart(6, '0') : '';
  }

  // ---- what the viewer holds: a holder on the camera or the hand, flat across the bottom of the screen ----
  private static onScreen(it: ItemData): boolean {
    const a = (it.anchor || '').toLowerCase();
    return a === 'camera' || a === 'hand';
  }

  /** Lay the holder's items out in a row, overlapping when they do not fit. Another seat's holder is not drawn. */
  private hold(holder: ItemData, seen: Set<string>) {
    if (holder.owner !== this.seat) return;
    this.held = holder;
    const items = (holder.items || []).filter(it => it.asset);
    const room = Math.max(120, this.hand.clientWidth || this.host.clientWidth);
    const w = Math.min(this.host.clientHeight * 0.15, 130, room / (items.length * 0.62 + 0.38));
    const step = items.length > 1 ? Math.min(w + 6, (room - w) / (items.length - 1)) : 0;
    const left = (room - w - step * (items.length - 1)) / 2;
    let tall = 0;
    items.forEach((it, i) => {
      let n = this.nodes.get(it.id);
      if (!n) {
        n = {item: it, el: div('st-hcard'), parent: this.hand, body: null, made: '', scale: ONE, yaw: 0};
        n.el.dataset['id'] = it.id;
        this.nodes.set(it.id, n);
      }
      if (n.el.parentElement !== this.hand || this.hand.children[i] !== n.el) this.hand.insertBefore(n.el, this.hand.children[i] || null);
      n.item = it;
      seen.add(it.id);
      const src = GAMES_BASE + (this.game!.assets?.[it.asset]?.frontURL || '');
      if (n.made !== src) { n.el.style.backgroundImage = `url("${src}")`; n.made = src; }
      const aspect = MgStage.aspects.get(src) || 0.7;
      if (!MgStage.aspects.has(src)) this.measure(src, () => this.held === holder && this.hold(holder, new Set<string>()));
      n.el.style.width = w + 'px';
      n.el.style.height = w / aspect + 'px';
      n.el.style.left = left + i * step + 'px';
      tall = Math.max(tall, w / aspect);
      const action = it.clickActions?.[this.seat] || it.clickActions?.[''];
      n.el.classList.toggle('st-click', !!action);
      n.el.classList.toggle('st-playable', it.attributes?.['playable'] == '1');
    });
    this.hand.style.height = tall + 22 + 'px';   // room for a card that is lifted
  }

  /** Tell the page which buttons this seat has, when that changes. */
  private offerButtons() {
    const list = [...this.nodes.values()]
      .filter(n => n.item.attributes?.['label'] && n.el.classList.contains('st-click'))
      .map(n => ({id: n.item.id, label: n.item.attributes['label']}));
    const key = JSON.stringify(list);
    if (key !== this.buttons) { this.buttons = key; this.onButtons(list); }
  }

  /** A button the page shows was pressed. */
  press(itemId: string) { this.act(this.nodes.get(itemId)); }

  /** The part of the screen the scene is drawn in: above what lies across the bottom while there is a hand
   *  (the tallest hand, and the buttons and the line under it), so it does not move as the hand changes. */
  private viewHeight(): number {
    const h = Math.max(1, this.host.clientHeight);
    return this.held ? Math.max(h * 0.5, h - Math.min(h * 0.15, 130) / 0.7 - 22 - 150) : h;
  }

  /** A picture's width / height, once it has loaded. */
  private measure(src: string, then: () => void) {
    const img = new Image();
    img.onload = () => { MgStage.aspects.set(src, (img.naturalWidth / img.naturalHeight) || 1); then(); };
    img.src = src;
  }

  // ---- the players: a name where each seat's avatar stands (not the viewer's own) ----
  private seatTags() {
    const live = new Set<string>();
    for (const p of this.game!.players || []) {
      if (p.type === 'EMPTY_SEAT' || p.id === this.seat || !p.avatar?.position) continue;
      live.add(p.id);
      let el = this.tags.get(p.id);
      if (!el) {
        el = div('st-item st-seat');
        el.append(div('st-tag'));
        this.world.append(el);
        this.tags.set(p.id, el);
      }
      const at = p.avatar.position;
      el.style.transform = `translate3d(${at.x * U}px,${-at.y * U}px,${at.z * U}px)`;
      el.firstElementChild!.textContent = p.user?.name || p.name || 'AI';
    }
    for (const [id, el] of this.tags) if (!live.has(id)) { el.remove(); this.tags.delete(id); }
  }

  // ---- clicks ----
  private click(ev: MouseEvent) {
    if (this.dragged || !this.seat) return;   // the end of a camera drag is not a click
    // Everything clickable under the pointer, nearest first. A cut-out leans over the squares behind
    // it, so a marked square (where a move may go) wins over a piece drawn in front of it.
    const under = document.elementsFromPoint(ev.clientX, ev.clientY)
      .map(e => e.closest('.st-click') as HTMLElement | null)
      .filter((e): e is HTMLElement => !!e && this.world.contains(e));
    const el = under.find(e => e.classList.contains('st-marked')) || under[0];
    this.act(el ? this.nodes.get(el.dataset['id'] || '') : undefined);
  }

  /** A move: a marked item (where a piece may go) or a playable one (a card that may be played). */
  private static isMove(n: StageNode): boolean {
    return n.el.classList.contains('st-marked') || n.el.classList.contains('st-playable');
  }

  /** A click on an item (or on nothing): its action, or - with "confirm moves" - first the move marked. */
  private act(n?: StageNode) {
    const action = n && (n.item.clickActions?.[this.seat] || n.item.clickActions?.['']);
    if (!n || !action) { this.setPending(); return; }
    if (this.confirmMoves && MgStage.isMove(n) && this.pending !== n) { this.setPending(n); return; }
    this.setPending();
    this.onAction(n.item.id, action, n.item.position);
  }

  /** Make the move that waits for its confirmation. */
  confirmPending() {
    const n = this.pending;
    this.setPending();
    const action = n && (n.item.clickActions?.[this.seat] || n.item.clickActions?.['']);
    if (n && action) this.onAction(n.item.id, action, n.item.position);
  }

  cancelPending() { this.setPending(); }

  private setPending(n?: StageNode) {
    if (this.pending === n) return;
    this.pending?.el.classList.remove('st-pending');
    this.pending = n;
    n?.el.classList.add('st-pending');
    this.onPending(!!n);
  }

  // ---- the camera ----
  private serverCamKey(): string {
    const me = this.game?.players?.find(p => p.id === this.seat);
    const pos = me?.camera?.position ?? this.game?.observer?.position;
    return pos ? `${pos.x},${pos.y},${pos.z}` : '';
  }

  /** Look from the seat or from above the table, and go there. */
  look(view: 'seat' | 'above') {
    this.view = view;
    this.home(true);
  }

  /** Back to where the server put this seat's camera (a spectator: the observer's), or above the table. */
  home(glide = false) {
    this.serverCam = this.serverCamKey();
    const [x, y, z] = this.serverCam ? this.serverCam.split(',').map(Number) : [0, 10, 10];
    const d = Math.hypot(x, y, z) || 10;
    const aspect = Math.max(1, this.host.clientWidth) / this.viewHeight();
    // The server places the camera for a wide screen. On an upright one it looks from higher up (the
    // table then fills more of the height) and stands where the table just fits from side to side,
    // at its near edge.
    const pitch = Math.max(Math.asin(clamp(y / d, -1, 1)), aspect >= 1 ? 0 : 55 * DEG);
    const dist = aspect >= 1 ? d : this.reach() * (1.08 / (Math.tan(FOV / 2 * DEG) * aspect) + Math.cos(pitch));
    this.cam = {x: 0, y: 0, z: 0, yaw: Math.atan2(x, z) / DEG, pitch: pitch / DEG, dist};
    // above: straight down, the whole table in sight, this seat's side at the bottom
    if (this.view === 'above') Object.assign(this.cam, {pitch: 90, dist: this.reach() * 1.08 / (Math.tan(FOV / 2 * DEG) * Math.min(1, aspect))});
    if (glide) {
      this.world.classList.add('st-glide');
      setTimeout(() => this.world.classList.remove('st-glide'), 900);
    }
    this.place();
  }

  /** How far from the middle of the table its things reach (world units). */
  private reach(): number {
    let far = 1;
    const walk = (it: ItemData, x0: number, z0: number, around: Size) => {
      if (MgStage.onScreen(it) || it.attributes?.['decor'] === '1') return;   // not on the table, or background bigger than the play (a felt, a mat)
      const n = this.nodes.get(it.id);
      const x = x0 + it.position.x * around.x, z = z0 + it.position.z * around.z;
      if (n?.body) far = Math.max(far, Math.hypot(x, z) + Math.max(n.scale.x, n.scale.z) / 2);
      for (const child of it.items || []) walk(child, x, z, n?.scale || around);
    };
    if (this.game) walk(this.scene(this.game), 0, 0, ONE);
    return far;
  }

  /** Put the world where the camera sees it. */
  private place() {
    const view = this.viewHeight();
    const eye = view / 2 / Math.tan(FOV / 2 * DEG);   // the eye's distance from the screen, in pixels
    const c = this.cam;
    this.host.style.perspective = eye + 'px';
    this.host.style.perspectiveOrigin = `50% ${view / 2}px`;
    this.world.style.top = view / 2 + 'px';
    this.world.style.transform = `translateZ(${eye - c.dist * U}px) rotateX(${-c.pitch}deg) rotateY(${-c.yaw}deg)`
      + ` translate3d(${-c.x * U}px,${c.y * U}px,${-c.z * U}px)`;
    // what turns a cut-out or a name to face the camera: the world's turn, undone. A cut-out never lies all the way down:
    // from straight above it would lie in the board's own plane, and the browser would draw some of them under the board.
    this.world.style.setProperty('--yaw', c.yaw + 'deg');
    this.world.style.setProperty('--tilt', Math.min(c.pitch, 80) + 'deg');
  }

  /** Move what the camera looks at, along the table, by a drag of this many pixels. */
  private pan(dx: number, dy: number) {
    const c = this.cam;
    const unit = c.dist / (parseFloat(this.host.style.perspective) || 1);   // world units in one pixel, at what the camera looks at
    const depth = unit / Math.max(0.35, Math.sin(c.pitch * DEG));
    const sin = Math.sin(c.yaw * DEG), cos = Math.cos(c.yaw * DEG);
    c.x += -dx * unit * cos - dy * depth * sin;
    c.z += dx * unit * sin - dy * depth * cos;
  }

  private gestures() {
    const points = new Map<number, {x: number, y: number}>();
    let start = {x: 0, y: 0}, moving = false, span = 0, mid = {x: 0, y: 0};
    const two = () => {
      const [a, b] = [...points.values()];
      return {span: Math.hypot(a.x - b.x, a.y - b.y), mid: {x: (a.x + b.x) / 2, y: (a.y + b.y) / 2}};
    };
    const down = (e: PointerEvent) => {
      if (points.size === 0) { this.dragged = false; start = {x: e.clientX, y: e.clientY}; moving = e.button === 2 || e.shiftKey; }
      points.set(e.pointerId, {x: e.clientX, y: e.clientY});
      if (points.size === 2) { ({span, mid} = two()); this.dragged = true; }
    };
    const move = (e: PointerEvent) => {
      const was = points.get(e.pointerId);
      if (!was) return;
      points.set(e.pointerId, {x: e.clientX, y: e.clientY});
      if (points.size === 1) {
        if (!this.dragged && Math.hypot(e.clientX - start.x, e.clientY - start.y) < 6) return;   // a finger that barely moved is a tap
        this.dragged = true;
        const dx = e.clientX - was.x, dy = e.clientY - was.y;
        if (moving) this.pan(dx, dy);
        else { this.cam.yaw -= dx * 0.4; this.cam.pitch = clamp(this.cam.pitch + dy * 0.3, 8, 90); }
      } else if (points.size === 2) {
        const now = two();
        if (span > 0 && now.span > 0) this.cam.dist = clamp(this.cam.dist * span / now.span, 2, 80);
        this.pan(now.mid.x - mid.x, now.mid.y - mid.y);
        ({span, mid} = now);
      }
      this.place();
    };
    const up = (e: PointerEvent) => { points.delete(e.pointerId); };
    const wheel = (e: WheelEvent) => {
      e.preventDefault();
      this.cam.dist = clamp(this.cam.dist * Math.exp(e.deltaY * 0.0012), 2, 80);
      this.place();
    };
    const menu = (e: Event) => e.preventDefault();
    this.host.addEventListener('pointerdown', down);
    this.host.addEventListener('wheel', wheel, {passive: false});
    this.host.addEventListener('contextmenu', menu);
    window.addEventListener('pointermove', move);
    window.addEventListener('pointerup', up);
    window.addEventListener('pointercancel', up);
    this.cleanup.push(() => {
      this.host.removeEventListener('pointerdown', down);
      this.host.removeEventListener('wheel', wheel);
      this.host.removeEventListener('contextmenu', menu);
      window.removeEventListener('pointermove', move);
      window.removeEventListener('pointerup', up);
      window.removeEventListener('pointercancel', up);
    });
  }

  // ---- the sound of a move: a short tone; a lower one when a piece is taken ----
  private static REAL = ['piece', 'disc', 'stone', 'item', 'card', 'fieldAtt', 'fieldDef'];
  private static CAPTURABLE = ['piece', 'disc', 'stone', 'item'];

  /** The pieces on the table: which they are, where they are, and how many of them can be taken. */
  private census() {
    const has = (it: ItemData, keys: string[]) => keys.some(k => it.attributes?.[k] != null);
    const real: string[] = [];
    let capturable = 0;
    for (const n of this.nodes.values()) {
      if (has(n.item, MgStage.REAL)) real.push(`${n.item.id}@${n.item.position.x},${n.item.position.y},${n.item.position.z}`);
      if (has(n.item, MgStage.CAPTURABLE)) capturable++;
    }
    return {real: real.sort().join(';'), capturable};
  }

  private cue(before: {real: string, capturable: number}, now: {real: string, capturable: number}) {
    if (now.capturable < before.capturable) this.tone(150, 0.15, 0.09, 'sawtooth');
    else if (now.real !== before.real) this.tone(320, 0.08, 0.05, 'triangle');
  }

  private tone(freq: number, seconds: number, gain: number, type: OscillatorType) {
    try {
      this.audio ??= new AudioContext();
      const o = this.audio.createOscillator(), g = this.audio.createGain();
      o.type = type;
      o.frequency.value = freq;
      g.gain.setValueAtTime(gain, this.audio.currentTime);
      g.gain.exponentialRampToValueAtTime(0.0001, this.audio.currentTime + seconds);
      o.connect(g).connect(this.audio.destination);
      o.start();
      o.stop(this.audio.currentTime + seconds);
    } catch { /* no sound on this device */ }
  }
}
