import {ChangeDetectionStrategy, Component, EventEmitter, Input, OnDestroy, OnInit, Output} from '@angular/core';
import {I18nService} from '../../bl/i18n.service';
import {DALService, TvInfo} from '../../dal/dal.service';

// The host's way to put this table on a TV, like adding a bot: every screen that is a TV right now
// (bl/tv.service.ts), each with Show / Stop. Several TVs can show one table. The list refreshes
// while it is open, so a TV switched on meanwhile appears.
@Component({
    selector: 'app-tv-sheet',
    template: `
      <div class="ui ui-layer" [attr.dir]="i18n.dir">
        <div class="ui-pop open" (click)="closed.emit()">
          <div class="ui-sheet tv-sheet" (click)="$event.stopPropagation()">
            <button class="ui-close" (click)="closed.emit()"><i class="ic ic-close"></i></button>
            <div class="ui-label">MG X</div>
            <div class="ui-h1">{{ 'tv.add' | t }}</div>
            <div class="ui-p">{{ 'tv.how' | t }}</div>
            <div class="ui-list">
              @for (t of tvs; track t.id) {
                <div class="ui-seat tv-row">
                  <span class="ui-av"><i class="ic ic-tv"></i></span>
                  <div class="ui-grow"><div class="ui-seat-n">{{ t.name }}</div></div>
                  <button class="ui-tool tv-show" [class.on]="t.showing" (click)="toggle(t)">{{ (t.showing ? 'tv.shown' : 'tv.show') | t }}</button>
                </div>
              } @empty {
                <div class="ui-empty">{{ 'tv.none' | t }}</div>
              }
            </div>
          </div>
        </div>
      </div>`,
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class TvSheetComponent implements OnInit, OnDestroy {
  @Input() gameId = '';
  @Output() closed = new EventEmitter<void>();
  tvs: TvInfo[] = [];
  private timer?: ReturnType<typeof setInterval>;

  constructor(public i18n: I18nService, private dal: DALService) {}

  ngOnInit() {
    this.load();
    this.timer = setInterval(() => this.load(), 3000);
  }

  ngOnDestroy() { clearInterval(this.timer); }

  private load() {
    this.dal.tvs(this.gameId).subscribe(list => this.tvs = list);
  }

  toggle(t: TvInfo) {
    this.dal.showOnTv(this.gameId, t.id, !t.showing).subscribe(() => this.load());
  }
}
