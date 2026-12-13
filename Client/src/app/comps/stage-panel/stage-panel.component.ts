import {Component, ElementRef, EventEmitter, HostListener, Input, OnDestroy, Output} from '@angular/core';
import {PanelSpec, splitPanels, UiNode} from '../../bl/mg.panel3d';
import {GAMES_BASE} from '../../bl/mg.three';

// A seat's panel (PlayerData.screen, a UiNode tree) as HTML on the UI kit, for the stage view: the same nodes
// that the 3D view draws in its scene (bl/mg.panel3d.ts), the same way to send what is pressed (an action and
// its args). Each panel is docked by the edge the server named: on a wide screen "left" and "right" are columns
// beside the scene and "top" / "bottom" bars between them; on a narrow one all of them are one sheet across the bottom.
// `room` tells the page how much of the screen the panels take, so the scene keeps clear of them.
@Component({
  selector: 'app-stage-panel',
  template: `
    @if (!wide && panels.length) {   <!-- a narrow screen: every panel in one sheet across the bottom, that scrolls -->
      <div class="sp-panel" data-dock="sheet">
        @for (p of panels; track $index) { <ng-container *ngTemplateOutlet="tree; context: {$implicit: p.nodes}"></ng-container> }
      </div>
    }
    @for (p of wide ? panels : []; track $index) {
      <div class="sp-panel" [attr.data-dock]="p.dock"
           [style.left.px]="bar(p) ? (sides.left ? 360 : 10) : null" [style.right.px]="bar(p) ? (sides.right ? 360 : 10) : null">
        <ng-container *ngTemplateOutlet="tree; context: {$implicit: p.nodes}"></ng-container>
      </div>
    }
    <ng-template #tree let-list>
      @for (n of list; track $index) {
        @switch (n.type || 'text') {
          @case ('col') {
            <div class="sp-col" [style.gap.px]="n.size ?? 8" [style.background]="hex(n.bg)"><ng-container *ngTemplateOutlet="tree; context: {$implicit: n.children || []}"></ng-container></div>
          }
          @case ('row') {
            <div class="sp-row" [style.gap.px]="n.size ?? 8" [style.background]="hex(n.bg)"><ng-container *ngTemplateOutlet="tree; context: {$implicit: n.children || []}"></ng-container></div>
          }
          @case ('title') { <div class="sp-title" [style.color]="hex(n.color)" [style.font-size.px]="n.size">{{ n.text }}</div> }
          @case ('note') { <div class="sp-note" [style.color]="hex(n.color)" [style.font-size.px]="n.size">{{ n.text }}</div> }
          @case ('banner') { <div [class]="'sp-banner ' + styles(n)" [style.color]="hex(n.color)" [style.font-size.px]="n.size">{{ n.text }}</div> }
          @case ('log') { <div class="sp-log" [style.color]="hex(n.color)" [style.background]="hex(n.bg)" [style.font-size.px]="n.size">{{ n.text }}</div> }
          @case ('space') { <div [style.height.px]="n.size ?? 8"></div> }
          @case ('image') {
            <div class="sp-img">
              <img [src]="url(n.url)" [style.height.px]="n.size" alt="">
              @for (o of n.overlays || []; track $index) {
                <img class="sp-over" [src]="url(o.url)" [style.left.%]="o.x" [style.top.%]="o.y" [style.width.%]="o.w" alt="">
              }
            </div>
          }
          @case ('model') { <img class="sp-pic" [src]="modelPic(n.url)" [style.height.px]="n.size || 64" alt=""> }
          @case ('item3d') { <img class="sp-pic" [class.sp-click]="!!n.action" [src]="itemPic(n.item)" [style.height.px]="n.size || 80" (click)="n.action && send(n.action, n.args || {})" alt=""> }
          @case ('button') {
            <button [class]="'ui-btn sp-btn ' + styles(n)" [style.background]="hex(n.bg)" [style.color]="hex(n.color)" [style.font-size.px]="n.size" [disabled]="n.disabled" (click)="press(n)">
              @if (n.url) { <img class="sp-btn-pic" [src]="isModel(n.url) ? modelPic(n.url) : url(n.url)" alt=""> }
              {{ n.text }}
            </button>
          }
          @case ('check') {
            <label class="sp-check"><input type="checkbox" [checked]="n.checked" (change)="check(n, $event)"><span>{{ n.text }}</span></label>
          }
          @case ('select') {
            @if (dropdown(n)) {
              <select class="sp-select" (change)="choose(n, $any($event.target).value)">
                @for (o of n.options || []; track $index) {
                  <option [value]="o.value" [selected]="o.value === field(n)" [disabled]="!o.value">{{ o.label }}</option>
                }
              </select>
            } @else {
              <div class="sp-radios">
                @for (o of n.options || []; track $index) {
                  @if (o.value) {
                    <button class="ui-opt" [class.on]="o.value === field(n)" (click)="choose(n, o.value)">{{ o.label }}</button>
                  }
                }
              </div>
            }
          }
          @case ('checks') {
            <div class="sp-checks">
              @for (o of n.options || []; track $index) {
                <label class="sp-check"><input type="checkbox" [checked]="picks(n).has(o.value)" (change)="pick(n, o.value)"><span>{{ o.label }}</span></label>
              }
              <button class="ui-btn primary sp-btn" [disabled]="n.need != null && picks(n).size !== n.need" (click)="submit(n)">
                {{ n.text || 'OK' }}{{ n.need != null ? ' (' + picks(n).size + '/' + n.need + ')' : '' }}
              </button>
            </div>
          }
          @case ('animpick') { }
          @default {
            <div [class]="'sp-text ' + styles(n)" [style.color]="hex(n.color)" [style.background]="hex(n.bg)" [style.font-size.px]="n.size">{{ n.text }}</div>
          }
        }
      }
    </ng-template>`,
  styles: [`
    :host { display: contents; }
    .sp-panel { display: flex; flex-direction: column; gap: 8px; padding: 12px; overflow: auto; pointer-events: auto; text-align: start;
      border: 1px solid var(--line); border-radius: 14px; background: rgba(20, 16, 13, .92); color: var(--ink); box-shadow: 0 10px 28px rgba(0, 0, 0, .4); }
    .sp-panel[data-dock=right], .sp-panel[data-dock=left] { position: fixed; top: 62px; bottom: 120px; width: 340px; }
    .sp-panel[data-dock=right] { right: 10px; }
    .sp-panel[data-dock=left] { left: 10px; }
    .sp-panel[data-dock=top] { position: fixed; top: 62px; max-height: 30vh; }
    .sp-panel[data-dock=bottom] { position: fixed; bottom: 120px; max-height: 30vh; }
    .sp-panel[data-dock=sheet] { width: 100%; max-width: 640px; max-height: 42vh; }
    .sp-col { display: flex; flex-direction: column; border-radius: 10px; }
    .sp-row { display: flex; flex-wrap: wrap; align-items: center; border-radius: 10px; }
    .sp-title { font-size: 18px; font-weight: 800; }
    .sp-note { font-size: 13px; color: var(--mute); }
    .sp-text { font-size: 14px; }
    .sp-text.pill, .sp-text.chip { padding: 3px 10px; border-radius: 999px; background: rgba(255, 255, 255, .1); font-weight: 700; }
    .sp-text.pill { flex: 1; text-align: center; }
    .sp-banner { padding: 10px 14px; border-radius: 12px; font-size: 18px; font-weight: 800; text-align: center; background: rgba(255, 255, 255, .1); }
    .sp-banner.win { background: #2f7a45; }
    .sp-banner.lose { background: #7a2f2f; }
    .sp-log { white-space: pre-wrap; font-size: 12.5px; line-height: 1.4; padding: 8px 10px; border-radius: 10px; background: rgba(0, 0, 0, .3); }
    .sp-img { position: relative; align-self: center; }
    .sp-img img:first-child { display: block; max-width: 100%; }
    .sp-over { position: absolute; transform: translate(-50%, -50%); }
    .sp-pic { align-self: center; max-width: 100%; object-fit: contain; }
    .sp-click { cursor: pointer; }
    .sp-btn { width: auto; min-width: 0; padding: 10px 14px; }
    .sp-btn.ok, .sp-btn.win, .sp-btn.team { background: linear-gradient(180deg, #3f9a5a, #2a6d3e) !important; color: #fff !important; }
    .sp-btn.no, .sp-btn.lose { background: linear-gradient(180deg, #c04545, #8e2c2c) !important; color: #fff !important; }
    .sp-btn.ghost { background: transparent !important; }
.sp-btn.tile { padding: 6px 10px; font-size: 13px; }
    .sp-btn-pic { height: 22px; margin-inline-end: 6px; vertical-align: middle; }
    .sp-check { display: flex; align-items: center; gap: 8px; font-size: 14px; cursor: pointer; }
    .sp-check input { width: 18px; height: 18px; accent-color: #f0a03c; }
    .sp-checks { display: flex; flex-direction: column; gap: 6px; }
    .sp-radios { display: flex; flex-wrap: wrap; gap: 6px; }
    .sp-select { padding: 8px; border-radius: 8px; background: #1b1714; color: var(--ink); border: 1px solid var(--line); }
  `],
  standalone: false,
})
export class StagePanelComponent implements OnDestroy {
  /** The seat's panels, from its screen. */
  panels: PanelSpec[] = [];
  /** A wide screen: side columns. A narrow one: sheets across the bottom. */
  wide = window.innerWidth >= 760;
  /** Which side columns there are: a top or bottom bar sits between them. */
  sides = {left: false, right: false};
  @Input() pictures: {[model: string]: {pic: string}} = {};
  @Input() assets: {[name: string]: {frontURL?: string, backURL?: string}} | undefined;
  @Input() seat = '';
  /** An action to send, as the seat: the action and its args. */
  @Output() act = new EventEmitter<{action: string, args: {[k: string]: string}}>();
  /** How much of the screen the panels take: px on the left, on the right, at the bottom. */
  @Output() room = new EventEmitter<{left: number, right: number, bottom: number}>();

  private fields: {[id: string]: string} = {};          // a select's value, for a button that gathers it
  private chosen = new Map<string, Set<string>>();       // a checks group's ticked options
  private resize = new ResizeObserver(() => this.tellRoom());

  constructor(private host: ElementRef<HTMLElement>) {}

  @Input() set screen(screen: UiNode[] | null | undefined) {
    this.panels = screen?.length ? splitPanels(screen).filter(p => p.nodes.length) : [];
    this.sides = {left: this.panels.some(p => p.dock === 'left'), right: this.panels.some(p => p.dock === 'right')};
    setTimeout(() => {
      this.resize.disconnect();
      this.mine().forEach(p => this.resize.observe(p));
      this.tellRoom();
    });
  }

  @HostListener('window:resize') onResize() { this.wide = window.innerWidth >= 760; setTimeout(() => this.tellRoom()); }

  ngOnDestroy() { this.resize.disconnect(); }

  private mine(): HTMLElement[] {
    return Array.from(this.host.nativeElement.querySelectorAll<HTMLElement>(':scope > .sp-panel'));
  }

  private tellRoom() {
    const room = {left: 0, right: 0, bottom: 0};
    for (const p of this.mine()) {
      const dock = p.dataset['dock'], r = p.getBoundingClientRect();
      if (dock === 'right') room.right = Math.max(room.right, window.innerWidth - r.left + 10);
      else if (dock === 'left') room.left = Math.max(room.left, r.right + 10);
      else if (dock === 'sheet' || dock === 'bottom') room.bottom = Math.max(room.bottom, window.innerHeight - r.top + 10);
    }
    this.room.emit(room);
  }

  bar(p: PanelSpec) { return p.dock === 'top' || p.dock === 'bottom'; }
  hex(c?: string) { return c ? '#' + c.replace(/^#|^0x/, '') : null; }
  url(u?: string) { return !u ? '' : /^(https?:|data:|\/)/.test(u) ? u : GAMES_BASE + u; }
  isModel(u: string) { return /\.(glb|gltf|stl)$/i.test(u); }
  /** The style keywords as classes: a fill (ok, no, primary, win, lose, team, cur), ghost, pill, chip, big. */
  styles(n: UiNode) { return (n.style || '').toLowerCase().split(/[\s,]+/).filter(Boolean).map(s => s === 'cur' ? 'primary' : s).join(' '); }
  modelPic(u?: string) { const p = u ? this.pictures[u.replace(GAMES_BASE, '')] : undefined; return p ? GAMES_BASE + p.pic : ''; }
  itemPic(item: any) {
    const asset = this.assets?.[item?.asset];
    if (!asset) return '';
    const pic = this.pictures[asset.frontURL || ''];
    if (pic) return GAMES_BASE + pic.pic;
    const mine = !item.attributes?.['owner'] || item.attributes['owner'] === this.seat;
    return GAMES_BASE + (mine ? asset.frontURL : asset.backURL || asset.frontURL);
  }

  send(action: string, args: {[k: string]: string}) { this.act.emit({action, args}); }

  press(n: UiNode) {
    if (!n.action || (n.confirm && !window.confirm(n.confirm))) return;
    const args = {...(n.args || {})};
    for (const id of n.gather || []) args[id] = this.fields[id] ?? '';
    this.send(n.action, args);
  }

  check(n: UiNode, ev: Event) {
    if (n.action) this.send(n.action, {...(n.args || {}), [n.argKey || 'value']: (ev.target as HTMLInputElement).checked ? '1' : '0'});
  }

  dropdown(n: UiNode) { const s = (n.style || '').toLowerCase(); return s.includes('dropdown') || (!s.includes('list') && (n.options || []).filter(o => o.value).length > 5); }
  field(n: UiNode) { return this.fields[n.id || ''] ?? (n.options || []).find(o => o.selected)?.value ?? ''; }
  choose(n: UiNode, value: string) {
    if (n.id) this.fields[n.id] = value;
    if (n.onChange && n.action) this.send(n.action, {...(n.args || {}), [n.argKey || 'value']: value});
  }

  private key(n: UiNode) { return (n.action || '') + '|' + (n.argKey || ''); }
  picks(n: UiNode) {
    let s = this.chosen.get(this.key(n));
    if (!s) { s = new Set((n.options || []).filter(o => o.checked).map(o => o.value)); this.chosen.set(this.key(n), s); }
    return s;
  }
  pick(n: UiNode, value: string) { const s = this.picks(n); if (s.has(value)) s.delete(value); else s.add(value); }
  submit(n: UiNode) {
    if (!n.action) return;
    this.send(n.action, {...(n.args || {}), [n.argKey || 'value']: Array.from(this.picks(n)).join(',')});
    this.chosen.delete(this.key(n));
  }
}
