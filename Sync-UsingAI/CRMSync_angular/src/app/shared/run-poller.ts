import { Observable, of, timer } from 'rxjs';
import { catchError, filter, map, switchMap, takeWhile } from 'rxjs/operators';
import { ApiService } from '../core/api.service';
import { RunDetails } from '../models/api.models';

/** Polls GET /sync/runs/{id} every 2 seconds (design doc, section 4) until the run is no longer Running. */
export function pollRun(api: ApiService, runId: string, everyMs = 2000): Observable<RunDetails> {
  return timer(0, everyMs).pipe(
    switchMap(() => api.run(runId).pipe(catchError(() => of(null)))), // a failed poll is retried on the next tick
    filter((d): d is RunDetails => d !== null),
    takeWhile((d) => d.run.status === 'Running', true),
    map((d) => d),
  );
}
