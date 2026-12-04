import { Injectable } from '@angular/core';
import { GpsTrack } from './route-parts';

/** One-time handoff; GPS history is not stored in URLs or browser storage. */
@Injectable({providedIn:'root'})
export class RouteHistoryDraft {
  track: GpsTrack | null = null;
}
