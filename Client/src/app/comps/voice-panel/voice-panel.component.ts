import {ChangeDetectionStrategy, Component, Input} from '@angular/core';
import {VoiceService} from '../../bl/voice.service';
import {GeneralService} from '../../bl/general.service';
import {I18nService} from '../../bl/i18n.service';

// The voice-chat controls of one game: join, who is in the call, mute, captions, leave.
// Shared by the 3D view (which passes lang="en") and the 2D view. It draws nothing unless the
// game allows voice for this viewer. The view that hosts it leaves the call when it closes.
@Component({
    selector: 'app-voice-panel',
    templateUrl: './voice-panel.component.html',
    styleUrls: ['./voice-panel.component.scss'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class VoicePanelComponent {
  @Input() game?: {id: string, attributes?: any};
  @Input() isPlayer = false;
  /** Force a language ('en' in a 3D game); otherwise the user's. */
  @Input() lang?: string;

  constructor(public voice: VoiceService, private general: GeneralService, private i18n: I18nService) {}

  // The game allows voice AND (spectators are allowed OR you hold a seat).
  get allowed(): boolean {
    const a = this.game?.attributes;
    if (!a || !a['allowVoice']) return false;
    return !!a['voiceSpectators'] || this.isPlayer;
  }

  t(key: string): string { return this.i18n.t(key, [], this.lang); }

  join() { this.voice.join(this.game!.id, this.general.User?.name || 'player'); }
}
