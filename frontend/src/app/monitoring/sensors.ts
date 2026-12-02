import { ButtonDirective } from '@openng/optimus-ui/button';
import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { AuthService } from '../auth/auth.service';
import { FuelCalibrationEditor } from './fuel-calibration';
import { FuelHistoryPanel } from './fuel-history';
import { HttpClient } from '@angular/common/http';
import { timeout } from 'rxjs';

interface Sensors { time: string | null; profile: string; sensors: { id: number; name: string; display: string; unit: string; status: string; raw: string }[] }

@Component({
  selector: 'app-sensors',
  imports: [ButtonDirective, FuelCalibrationEditor, FuelHistoryPanel],
  template: `
    <h3>Датчики</h3>
    <button pButton class="ui-button ui-widget ui-state-default ui-corner-all" (click)="historyOpen.set(!historyOpen())"><span class="ui-button-text">Графік пального</span></button>
    @if (historyOpen()) { @for (id of [vehicleId()]; track id) { <app-fuel-history [vehicleId]="id" [initialDate]="data()?.time?.slice(0,10) || ''" (closed)="historyOpen.set(false)" /> } }
    @if (canEdit()) { <button pButton class="ui-button ui-widget ui-state-default ui-corner-all" (click)="editing.set(!editing())"><span class="ui-button-text">Калібрування пального</span></button> }
    @if (editing() && canEdit()) { @for (id of [vehicleId()]; track id) { <app-fuel-calibration [vehicleId]="id" (closed)="editing.set(false)" (saved)="editing.set(false); historyOpen.set(false); revision.set(revision()+1)" /> } }
    @if (loading()) { <p role="status">Завантаження датчиків…</p> }
    @if (error()) { <p role="alert">{{ error() }}</p> }
    @if (data(); as snapshot) {
      @if (snapshot.time) {
        <p class="note">{{ snapshot.profile }} · Час вимірювання: {{ snapshot.time!.replace('T', ' ').slice(0, 19) }} (час бази)</p>
        <p class="note">Значення з останнього пакета; час може відрізнятися від поточної позиції.</p>
        <div class="sensor-table"><table><thead><tr><th>Датчик</th><th>Значення</th></tr></thead><tbody>
          @for (sensor of snapshot.sensors; track sensor.id) {
            <tr><td>{{ sensor.name }}</td><td>{{ sensor.display }} {{ sensor.status === 'ok' ? sensor.unit : '' }}
              @if (sensor.status !== 'ok') { <details><summary>Вихідне значення</summary><code>{{ sensor.raw || 'Порожнє' }}</code></details> }
            </td></tr>
          } @empty { <tr><td colspan="2">У цьому пакеті немає датчиків.</td></tr> }
        </tbody></table></div>
      } @else { <p>Дані датчиків ще не надходили.</p> }
    }`,
  styles: `:host { display:block; border-top:1px solid #ddd; margin-top:12px; padding-top:8px; } h3 { font-size:16px; margin:4px 0; } .note { color:#757575; font-size:11px; } table { width:100%; border-collapse:collapse; font-size:13px; background:#fff; } th,td { text-align:left; border:1px solid #ddd; padding:7px 10px; } th { background:#eee; } .sensor-table { max-height:320px; overflow:auto; } code { overflow-wrap:anywhere; } summary { cursor:pointer; color:#757575; }`
})
export class SensorsPanel {
  readonly vehicleId = input.required<number>();
  private readonly auth = inject(AuthService);
  readonly canEdit = computed(() => { const rights = this.auth.user()?.rights['vehicles'] as {view?: boolean; edit?: boolean} | undefined; return rights?.view === true && rights?.edit === true; });
  readonly editing = signal(false);
  readonly historyOpen = signal(false);
  readonly revision = signal(0);
  private readonly http = inject(HttpClient);
  readonly data = signal<Sensors | null>(null);
  readonly loading = signal(false);
  readonly error = signal('');
  constructor() {
    effect(onCleanup => {
      const id = this.vehicleId();
      this.revision();
      let request: { unsubscribe(): void } | undefined;
      const refresh = () => {
        request?.unsubscribe(); this.data.set(null); this.error.set(''); this.loading.set(true);
        request = this.http.get<Sensors>(`/api/monitoring/vehicles/${id}/sensors`).pipe(timeout(15000)).subscribe({
          next: data => { this.data.set(data); this.loading.set(false); },
          error: err => { this.loading.set(false); this.error.set(err.status === 403 || err.status === 404 || err.status === 401 ? 'Транспорт або датчики більше недоступні.' : 'Не вдалося завантажити датчики. Повторна спроба через 30 с.'); }
        });
      };
      refresh(); const timer = setInterval(refresh, 30000);
      onCleanup(() => { clearInterval(timer); request?.unsubscribe(); });
    });
  }
}
