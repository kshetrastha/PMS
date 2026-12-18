# PMS design system (Pms.Web)

The UI is Bootstrap 5.3 with a PMS theme on top. Almost every rule lives in `src/Pms.Web/wwwroot/css/site.css`. The theme maps Bootstrap's own CSS variables onto PMS tokens, so plain Bootstrap markup (`btn`, `card`, `table`, `badge`, `form-control`) already looks right. A new screen should need no custom CSS.

## Principles

- **Calm and dense.** Front-desk staff use this all shift. Surfaces are quiet, colour carries meaning (room status, balances, warnings), and tables stay compact.
- **One accent.** Teal is for actions and the current place. Everything else is neutral or semantic.
- **Works without decoration.** There are no web fonts or images. The system font stack keeps pages fast, and only MIT, Apache or BSD assets are used.
- **Light, dark, phone.** Every screen must work in both themes and from 360 px wide.

## Tokens (`--pms-*`)

| Group | Tokens | Notes |
|---|---|---|
| Accent | `--pms-accent`, `--pms-accent-hover`, `--pms-accent-soft` | Teal `#0f766e`; `#2bb3a3` in dark mode |
| Surfaces | `--pms-bg`, `--pms-surface`, `--pms-surface-2`, `--pms-border` | Page background, card, table head and inset, hairlines |
| Text | `--pms-text`, `--pms-text-muted` | |
| Sidebar | `--pms-sidebar-*` | Ink `#0e1726` in both themes |
| Semantic | `--pms-success-*`, `--pms-warning-*`, `--pms-danger-*`, `--pms-info-*` | `-soft` backgrounds, `-text` and `-border` |
| Charts | `--pms-chart-1..3`, `--pms-chart-muted` | Read by `js/pages/reports/dashboard.js` |
| Shape | `--pms-radius-sm/-/lg/xl`, `--pms-shadow-sm/-/lg` | |
| Layout | `--pms-sidebar-width` (16rem), `--pms-topbar-height` (3.75rem) | |

To change a colour, change the token. Don't add hex values in views.

## Typography

- System UI stack: Segoe UI Variable on Windows, SF on Apple, Roboto or Ubuntu elsewhere.
- Body text is .9375rem. Headings are weight 650. Numbers use tabular figures, so money and counts line up in columns.
- A page title is `<h1 class="h3">` with a `bi-*` icon, which is drawn in the accent colour.

## Shell

- **Sidebar** (`Components/Sidebar`): the sections from `Navigation/Menu.cs` collapse. The section holding the current page is always open. `site.js` remembers which sections a user opened (`localStorage` key `pms.nav`). Below 992 px the sidebar is an off-canvas drawer opened from the top bar.
- **Top bar** (`Components/TopBar`):
  - property switcher
  - business-date chip
  - theme toggle (`js/theme.js`, key `pms.theme`; it follows the OS until the user picks)
  - user menu
- **Sign-in** (`_AuthLayout`): a brand panel and a form panel. Below 992 px only the form shows.
- **Error pages**: `.pms-status-page` with an icon per status (403, 404, 5xx).

## Components

| Use | Markup |
|---|---|
| Primary action | `btn btn-primary`; one per view |
| Secondary actions | `btn btn-outline-secondary` |
| Status | `badge text-bg-success`, `text-bg-warning` and so on, drawn as soft tints |
| Section tabs | `nav nav-pills`: a segmented control, one scrolling row on phones |
| Lists | the paged-list pattern in CLAUDE.md; tables sit in a `card` |
| Forms | modal partials (`_XForm.cshtml`); full screen on phones |
| Empty state | a full-width table cell `text-center text-body-secondary py-5` with `<i class="bi bi-inbox fs-2 d-block mb-2">` and one line of text; site.css draws the icon in a soft circle |
| Stat tiles | `card` with an uppercase `small` label and an `h3`-sized value |
| Room tiles | `.pms-room-cell` plus the status `text-bg-*` class: a tinted tile, a coloured top edge and the code badge |

## Checking a change

CSS and JS changes show on reload. For a design review without signing in, `tests/Pms.IntegrationTests/Design/UiSnapshotTests.cs` saves the main screens and two dialogs as HTML, signed in as the seeded admin. It runs only when `PMS_SNAPSHOT_DIR` is set. Serve that folder together with `src/Pms.Web/wwwroot`, from the address in `PMS_SNAPSHOT_ASSETS` (default `http://localhost:7199/`). Then check desktop, 1024 px, a phone and dark mode.
