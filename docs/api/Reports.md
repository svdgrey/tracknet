# Reports

## GET /api/reports/geozones

Report geozone crossings

Returns entry and exit events and totals for selected vehicles and geozones. Inspect skippedZoneIds for exclusions.

## GET /api/reports/geozone-stops

Report stops inside geozones

Returns stop intervals, totals and data quality information. Invalid geozones are listed separately.

## GET /api/reports/trips

Report trips and stops

Choose the view to get combined trip data, stops, daily details or a summary. Daily reports require one calendar day.

## GET /api/reports/module-state

Report module states at a time

Returns vehicle module states for a local timestamp without a UTC offset. Includes skipped geozone IDs.
