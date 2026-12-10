# Persistent report jobs

The report icon opens `/reports`. `/reports/new` opens the four-step overlay immediately. Eight report kinds share the wizard and ClosedXML: combined trips/stops, stops, daily work-time, summary mileage, zone entries/exits, stops inside zones, module state and speeding. Legacy report URLs remain available for existing links and printable HTML.

## Speeding report (added 08.12.2026)

`speeding` is a new user-requested report, not a reproduction of a legacy calculation/template. On the period step the wizard accepts an integer `maxSpeed` from 1 to 300 km/h (initial value 60). The review, job list and workbook show this threshold. The API validates it, persists it in the request JSON and checks checkpoint parameters during assembly. Other report kinds normalize this optional field to null; existing jobs remain readable.

`Monitoring/SpeedingReport.cs` reads all raw observations in the selected full-day range, including non-speeding points so separate episodes are not accidentally joined. Speed must be strictly above the threshold; equal values are not violations. Consecutive qualifying points form one episode. Missing/negative speed, a point at or below the threshold, or a gap greater than 15 minutes closes an episode. Duplicate/non-increasing timestamps are rejected as ambiguous. Episode boundaries are the first and last qualifying observations, not an interpolated crossing or a presumed duration of speeding between samples. A single-point episode has equal start/end times.

Each vehicle has an Arial, white, bordered A4 landscape worksheet. Columns: number, first/last observation, peak time, peak speed, excess above threshold, observation count, and coordinates of the earliest peak. Coordinates link to Google Maps. Invalid/missing coordinates do not remove an observed speeding event; the link is omitted. Empty input and no detected violations have distinct messages. No road-specific speed limits or reverse geocoding are inferred. Time uses legacy GPS timestamps without conversion.

The common rights, queue, cancellation, restart and limits apply (including 100,000 observations per vehicle, 250,000 overall and 20,000 episodes overall). `SpeedingReportTests` covers boundaries, gaps, invalid values, serialized parameters/checkpoints, multi-vehicle assembly and Excel structure/hyperlinks. `report-wizard.spec.mjs` covers numeric validation, review and submission, including switching back to another kind without leaking the threshold.

The new page lists only the current user's jobs (50 per page), including queued/running/ready/cancelled/failed states and error messages. It polls every three seconds. Excel downloads are authenticated requests, not public URLs. Creation and cancellation require the existing CSRF token. The client reuses a request UUID after an uncertain submission response; the server rejects reuse with different parameters.

## Storage and recovery

`report_job` stores the normalized request, owner, metadata fingerprint, state, timestamps, completed vehicle count, worker token, lease deadline, error, filename and **Excel bytes in PostgreSQL bytea**. `report_part` stores typed JSON calculation checkpoints per vehicle. There are no filesystem dependencies for completed reports. `scripts/sql/003-report-jobs.sql` is embedded in the [shared versioned migration catalog](database-migrations.md) and applied before services start. The store uses the same migrator for standalone initialization; there is no separate schema definition. Existing legacy tables are not changed by the report migration.

Business readers continue to use EF Core. Atomic queue claims/leases/checkpoint commits use parameterized Npgsql commands. A worker claims a queued job or an expired lease using `FOR UPDATE SKIP LOCKED`; leases last 20 seconds and renew every second. A changed worker token fences all checkpoint and final-result writes. Graceful shutdown returns unfinished work to queued. After a crash, another worker reclaims the expired lease. Completed vehicle calculations are reused; only the interrupted vehicle is recalculated. If interrupted during workbook generation, only workbook assembly repeats.

Progress is completed vehicles / total, scaled to 0–90%; Excel assembly is a named stage, and only a persisted ready file is 100%. Cancellation atomically records cancelled in PostgreSQL and prevents further writes/publication. The worker observes it on its next heartbeat. ClosedXML's SaveAs has no cancellation callback: cancellation prevents publishing its result even if the in-memory save must finish first.

## Access and consistency

Only enabled, non-guest users with map-view permission can create, inspect or download their own jobs. Vehicle visibility is checked at enqueue, before each vehicle, before/after workbook assembly and again at download. Current vehicle metadata, selected zone geometry/names and module assignments/identifiers are fingerprinted. Changed metadata or revoked visibility prevents stale/mixed results from being delivered. A revoked permission is checked through the current user directory, not a serialized authentication cookie. Checkpoints use the GPS data available when each vehicle is processed; they are not a historical transaction snapshot of late-arriving GPS records.

Existing limits remain: 50 vehicles, 31 days, up to 100 selected zones; aggregate GPS/row/geometry limits are checked again across checkpoints. Each vehicle calculation has a five-minute deadline. At most five active jobs per user are accepted. There is one consumer per API instance. Users can delete their own jobs after confirmation. DELETE requires CSRF and current map-view permission; it removes the file and cascades calculation checkpoints. A running worker loses its lease and cannot recreate or publish a deleted job. There is no automatic retention policy.

## Verification

ReportJobTests uses an isolated PostgreSQL schema. It covers lease reclaim after simulated crash, stale-worker fencing, checkpoint persistence, stopping/restarting a real background worker, cancellation and ownership, retained file bytes, request validation, aggregate limits, and current permission/metadata rechecks. Browser tests cover steps, selection, date validation, mobile layout, reload, cancellation and downloading. The live login test creates all seven kinds against the restored database and downloads actual XLSX files; its fixture jobs are cleaned up with the existing login test fixture.
