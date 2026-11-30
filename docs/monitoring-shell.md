# Monitoring shell comparison

Reference: the user's original monitoring screenshot and `tracknet.old/frontend/src/app/app.component.html`, `app.component.ts`, and `app.topbar.component.ts`.

The shared authenticated `Home` component now keeps a permanent slim navigation rail (75 CSS px; 48 px on small screens). Management and report menus open alongside the rail without changing its width. Links retain their permission checks. The topbar contains the white logo, transport search and initials/avatar account menu. A home/monitoring breadcrumb separates it from the content card.

Group counters precede the group name on one line. Empty display names fall back to the vehicle name. Existing extra map actions are available from the compact actions menu; the extra sensor/detail panel is collapsed initially. Geozone controls remain available, with a lower position on small screens so the vehicle popup close button stays accessible.

All authenticated routes (including lists, editors, catalogs, reports and the system page) are children of `Home`; login remains outside it. Duplicate page headers and navigation have been removed. Child access and unsaved-change guards remain in place. Logout delegates to the current editor handler, preserving its confirmation. Navigation closes on route changes, outside clicks or Escape; guest management/report menus are hidden. The shell is hidden for printing. The header search binds to the active page’s existing text-filter signal; vehicles no longer duplicate that input in the content toolbar. It is disabled on pages without a text filter. The old tag autocomplete and report-tree search have not been ported in this layout change. The tree/map split is not yet draggable. No legacy version number is displayed as the new application's version. This is not a claim of complete pixel or behavior parity.

Validation: Angular production build and browser checks for shell, tree, popup, following, trip history, printing, ruler, sensors and fuel controls. Server authorization logic is unchanged.
