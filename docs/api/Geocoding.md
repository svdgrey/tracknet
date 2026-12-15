# Geocoding

## POST /api/geocoding/search

Search for an address

Send a query of 2–200 characters. Returns up to eight matches with latitude and longitude. Set includeGeometry=true to request available polygon geometry.

Example request body

```json
{
  "query": "Kyiv",
  "includeGeometry": false
}
```
