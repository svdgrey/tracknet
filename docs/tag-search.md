# Shared toolbar tag search

Sources: legacy `app.topbar.component.ts`, `search/searchservice.ts`, `CatalogController.java`, `reports/filter-tree.ts` and report subscriptions.

Optimus UI AutoComplete (2.1.0) provides the toolbar input and suggestion navigation. Selected tags use the standard AutoComplete chips inside the wide, centered input, including built-in removal and keyboard handling. There is no separate tag overlay. Free text is integrated through the component model API.

The toolbar accepts free-text tags with Enter and catalog suggestions with mouse or arrow keys/Enter. Tags display their catalog label, use the raw value for matching, reject duplicates, and can be removed with × or Backspace in an empty input. Escape/outside clicks dismiss suggestions. Typing a draft does not filter; committed tags combine with AND and persist while navigating inside authenticated Home. Leaving Home clears them.

Each tag matches any of the legacy vehicle fields: name, module serial, VIN, license, driver name/phone, brand, type, motorcade, department or area. Filtering applies to the vehicle list, existing monitoring tree filter, trip-report selectors and module-state-report selectors. The report selectors now use Optimus UI Tree with enterprise/group/vehicle branches; group selection uses filtered rows, duplicate memberships share selection and report IDs are deduplicated. Geozone report selectors use the same tree adapter for transport and zones. Existing explicit report selections are retained as in the old tree. The legacy geozone report search subscriptions were commented out; they remain unfiltered, as do unrelated dictionaries and user editors.

`GET /api/catalog/search?q=...` requires an authenticated user with map-view or vehicle-view rights. Suggestions are limited to catalog values referenced by `VehicleReader.VisibleVehicles`, use no-store, and recheck session/rights before returning. Monitoring includes only visible vehicles' search fields so report and map filtering can use the same fields without fetching unrestricted vehicle catalogs. Backend report/object authorization is unchanged.

Deliberate safety differences: literal case-insensitive matching instead of constructing a regular expression from user text; 200 characters per tag/query, 20 tags, 20 suggestions. Empty queries make no request; requests debounce 300 ms, cancel on changes/dismissal and discard stale responses. Errors clear suggestions; text is Angular-interpolated, never interpreted as HTML.

Validation includes restored-PostgreSQL visibility/revocation tests and browser coverage of suggestion selection, free tags, AND, persistence, report filtering, punctuation, escaped text, narrow screens, stale responses and denial.
