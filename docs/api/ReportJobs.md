# Report jobs

## GET /api/report-jobs/options

List report options

Returns visible vehicle and group names, memberships and permitted geozones. Requires Reports view. Coordinates and live telemetry are excluded.

## GET /api/report-jobs

List my report jobs

Returns up to 51 jobs, newest first. For pages of 50 use the extra item to detect another page. Guests cannot access report jobs.

## POST /api/report-jobs

Queue an Excel report

Provide a new non-empty UUID and request. Kind is combined, stops, daily, summary, geozones, geozone-stops, module-state or speeding. Use yyyy-MM-dd dates, a single day for daily, zones for zone reports, at for module-state or maxSpeed for speeding. Poll the Location URL for completion.

Example request body

```json
{
  "id": "9414b31d-eed2-45eb-b50f-8f72907335a0",
  "request": {
    "kind": "combined",
    "vehicles": [
      42
    ],
    "from": "2026-01-01",
    "to": "2026-01-07"
  }
}
```

## GET /api/report-jobs/{id}

Check report progress

Returns your job status, stage, progress percentage and any error. Download the file only when status is ready.

## DELETE /api/report-jobs/{id}

Delete a report job

Removes the selected job from your report history. Cancel active work first.

## POST /api/report-jobs/{id}/cancel

Cancel a report job

Requests cancellation for the specified job owned by you. Read the job again to check its state.

## GET /api/report-jobs/{id}/file

Download a completed report

Returns an XLSX attachment. Access to the report data is checked again before delivery.
