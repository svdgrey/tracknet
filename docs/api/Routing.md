# Routing

## POST /api/routing/optimize

Simplify route waypoints

Returns the indices of points to keep and the number removed. Apply indices to the original ordered point list.

## POST /api/routing/optimize-track

Convert a GPS track to waypoints

Supply a track with kind gps-track from a visible vehicle. Returns editable points, the original point count and raw section count.

## POST /api/routing/match

Match GPS points to roads

Supply a gps-track object for a visible vehicle. Inspect matched and unmatched counts, segment geometry and simplification tolerance.

## POST /api/routing/route

Calculate a road route

Provide 2–100 ordered latitude and longitude points. Returns longitude-latitude coordinate pairs, distance in metres, duration in seconds and navigation steps.

Example request body

```json
{
  "points": [
    {
      "lat": 50.45,
      "lng": 30.52
    },
    {
      "lat": 50.47,
      "lng": 30.5
    }
  ]
}
```
