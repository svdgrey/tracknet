# Optimus UI frontend

The Angular 22 application uses Optimus UI 2.1.0, Aura from `@openng/optimus-ui-themes` 2.1.0 and `@openng/icons` 1.0.0. Optimus UI is the MIT-licensed community continuation of PrimeNG. The previous copied Material theme is no longer loaded. The application shell, original logos and map assets remain.

Forms use InputText, Textarea, Select, Checkbox, ToggleSwitch, MultiSelect, Slider and DatePicker. Vehicle catalog selectors retain filtering, image previews, unknown current values and restricted assignments. Date adapters exchange `YYYY-MM-DD` calendar dates without converting them through UTC. Range selection commits only after both dates have been chosen.

Management lists use Table; height follows content for short lists and is capped by the available viewport for long lists, with internal scrolling and a sticky header. Report output remains semantic printable HTML, with server-side ClosedXML exports unchanged. Both monitoring and report selection use Tree; monitoring retains counters, group expansion and vehicle actions. Tabs, modal dialogs and tag autocomplete use Optimus UI. Native disclosure elements, specialized Leaflet controls and the fuel SVG chart are application content, not Material components. The external Keycloak login page remains a Keycloak theme.

Optimus UI components are imported by each lazy standalone page. Shared adapters handle date serialization, modal cancellation and the table viewport. Explicit disabled bindings preserve fieldset restrictions for composite controls. API authorization and business logic are unchanged.

## Dependencies and configuration

`provideOptimus` configures Aura, Ukrainian translations and overlay stacking. Components are imported from `@openng/optimus-ui/*`. The package lock contains no PrimeNG, PrimeUI license manager or PrimeUI themes dependency. No browser license key or generated runtime configuration is required.

AutoComplete uses the Optimus loading/input API. Report trees use selected TreeNode objects and partial-selection state, preserving duplicate memberships, filtered group selection and deduplicated report IDs.

Official documentation: https://optimus.openng.org/installation and https://github.com/openng-org/optimus-ui.

The initial bundle warning budget is 600kB (hard limit still 1MB) to account for the current theme configuration. Component code remains split into lazy chunks.
