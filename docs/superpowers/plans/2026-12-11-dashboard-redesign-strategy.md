# LabMonitor dashboard redesign: strategy and phased plan

Status: **proposal, waiting for approval.** No code has been changed.
Scope: `web/dashboard` only, plus the small API changes listed in §7. Each one needs separate approval. The Windows agent is not touched.

## 1. What the audit found

**Codebase (web/dashboard, ~2,400 lines)**
- React 19.3, TS 5.9, Vite 8.3. The only runtime dependencies are `react` and `react-dom`. The bundle is 260 KB JS and 12 KB CSS. Fonts come from the system stack; nothing loads from a CDN.
- `router.ts` is a 23-line hash router. `useApi` fetches with a generation guard and refreshes only while the tab is visible. `api.ts` sends `X-LabMonitor-Request` on mutations and has a global 401 handler. All of this is sound, and the redesign keeps it.
- Styling is one hand-written `styles.css` (1,011 lines) with no tokens. Colours and spacing are repeated as literals.
- Shared components (`common.tsx`): `StatusBadge`, `HealthBadge`, `Usage`, `Panel`, `Facts`, `ChangeFeed`, `Loading`, `ErrorAlert`, `Empty`. Icons are inline SVG paths.
- Pages: Overview, Computers (`Devices.tsx`), Computer detail (tabs), Changes, Software and software history, Settings (codes, admins, audit), Scan settings, Login.
- `Settings.tsx` and `DeviceDetail.tsx` are written as very long single lines, which makes them hard to review. They are rewritten in their phases.

**Where the brief differs from the code**
- **Re-enrollment UI already exists** (PR #9): the "Needs approval" badge on Computers, and on the detail page the requesting IP, a warning, the **Approve** button and "Approved until". Phase 7 restyles it and builds on it; it is not built from scratch.
- **The UCU crest is not in the repo.** `public/` contains only `favicon.svg`.

**Gaps that matter now**
1. **There is no change-password screen.** `POST /auth/change-password` exists, but nothing in the UI calls it. My earlier advice to "change the password in Settings" cannot be followed yet. → I recommend a **small separate PR first**, before the redesign (see §8).
2. Admins can be listed, but not added or removed in the UI, although `POST /users` and `DELETE /users/{id}` exist.
3. Deleting a computer uses the browser's `confirm()`. Actions give no success feedback.
4. `GET /devices` returns every computer with no paging. That is fine for tens of computers; for thousands it means a multi-MB response every 30 s and a DOM table thousands of rows long.
5. Status is shown by colour plus a text label, which is good. Keyboard focus styles and landmark structure are inconsistent.

## 2. Design direction

The dashboard is the ICT team's control room for the university's labs. Its main job is to answer three questions in seconds: *which lab has a problem*, *which machine*, and *what changed*. It should feel calm and institutional, not "SaaS startup".

- **Colour:** the brief's palette exactly, as CSS tokens: navy `#10243D` for the shell, primary `#2563EB`, background `#F5F7FA`, surface `#FFFFFF`, text `#0F172A` / `#64748B`, border `#E2E8F0`, and status online `#16A34A`, degraded `#D97706`, offline `#DC2626`, blocked `#64748B`. Status colour is **never the only signal**: every status also has a shape and a word (● Online, ▲ Needs attention, ■ Offline, ⊘ Blocked). All text/background pairs are checked against AA, and small amber text uses a darker shade.
- **Type:** Inter (variable), self-hosted, with `tabular-nums` on every number so columns of percentages and IPs line up. Mono (system) only for IDs, serials and MACs, not for labels. Sentence case throughout; no all-caps eyebrow labels.
- **The one distinctive element: the lab map.** On Overview, each lab becomes a block of small tiles, one per computer, coloured and shaped by its real status. Hover or focus shows the hostname; click opens the machine. It shows 2,000 machines on one screen, and you spot the lab with a red cluster instantly. It uses only real data and has no invented trends. Everything else stays quiet and disciplined: flat surfaces, 1 px borders, a single radius scale, and almost no shadow.
- **Motion:** only in answer to the user (a dialog opening, a toast, a row expanding). `prefers-reduced-motion` is respected. No entrance animations.

```
┌──────────┬───────────────────────────────────────────────────────┐
│ ▓ navy   │ Overview                       Updated 12 s ago  ⟳    │
│ LabMonitor│ ─────────────────────────────────────────────────────│
│ Uganda   │ 1,842 computers · 1,790 online · 31 need attention ·  │ ← counts are links
│ Christian│ 21 offline                                            │
│ Univ.    │ ┌ Lab map ─────────────────────────────────────────┐  │
│          │ │ Lab 1  ■■■■■■■■■■■■■■■■■■▲■■■■  38/40 online     │  │
│ Overview │ │ Lab 2  ■■■■■■■■■■■■■□□□□■■■■■■  34/40            │  │
│ Computers│ │ Library ■■■■■■■■■■■■■■■■■■■■■   60/60           │  │
│ Changes  │ └──────────────────────────────────────────────────┘  │
│ Software │ ┌ Needs attention ──────────┐ ┌ Recent changes ────┐  │
│ Settings │ │ host · lab · reason · disk│ │ feed               │  │
│ ──────── │ └───────────────────────────┘ └────────────────────┘  │
│ admin ▾  │                                                       │
└──────────┴───────────────────────────────────────────────────────┘
```
Branding in the sidebar is text only: "LabMonitor / Uganda Christian University / ICT Infrastructure Management". The crest appears only once you supply an authentic file (§9).

## 3. Dependencies (all versions checked against npm today)

| Package | Decision | Why |
|---|---|---|
| `tailwindcss` 4.3 + `@tailwindcss/vite` 4.3 | **Use** | Peer `vite ^8` ✓. v4's CSS-first `@theme` turns the palette into tokens in one place and replaces the 1,011-line stylesheet gradually. It is build-time only, with no runtime cost. |
| `radix-ui` 1.8 (Dialog, DropdownMenu, Tooltip, Tabs, AlertDialog) | **Use** | Peer React ^19 ✓. Provides correct focus trapping, keyboard behaviour and ARIA, which are the hard part of WCAG 2.2. |
| shadcn/ui | **Use as a pattern, not a dependency** | It is copy-in source on top of Radix and Tailwind. We keep only the ~8 components we need, restyled to our tokens, and the code is ours. |
| `lucide-react` 1.90 | **Use** | Peer React ^19 ✓. Icons are tree-shaken and bundled locally (no icon font, no CDN). They replace the hand-drawn SVG paths. |
| `@tanstack/react-table` 9.3 | **Use** (Computers, Software) | Peer React ≥18 ✓. Headless sorting, column visibility and selection; we keep the markup and styles. |
| `@tanstack/react-virtual` 3.14 | **Use** (Computers) | Peer React ^19 ✓. Renders only the visible rows, so 5,000 computers stay smooth. |
| `sonner` 2.0 | **Use** | Peer React ^19 ✓. Accessible toasts for "Approved", "Code created", "Computer deleted". It is small. |
| `@fontsource-variable/inter` 5.3 | **Use** | Self-hosted WOFF2, bundled by Vite, latin subset only. |
| `recharts` 3.11 | **Do not use** | The existing 160-line `LineChart` already handles gaps and hover. Recharts would add ~100 KB+ for one chart. I'll restyle ours and add keyboard access. |
| `react-hook-form` + `zod` | **Do not use** | The forms are small (login, code, location/notes, password, new admin). Native validation plus a small helper is enough. |
| `motion` | **Do not use** | The few interactions we need are CSS transitions. |

No new router, global state or data-fetching library: the existing `useRoute`/`useApi` are enough.
Expected bundle: roughly 260 KB → ~330 KB JS (≈ +25 KB gzip), plus ~50 KB font.

## 4. Design-system architecture

```
src/
  styles/   tokens.css (@theme: colours, type scale, space, radius)  base.css
  ui/       Button, IconButton, Input, Select, Dialog, ConfirmDialog, Menu,
            Tooltip, Tabs, Badge, StatusIndicator, Toast, Table (+virtual),
            EmptyState, ErrorState, Skeleton, PageHeader, Panel, Facts
  layout/   AppShell (sidebar, top bar, skip link), Sidebar, UserMenu
  features/ overview/LabMap …, computers/…, detail/…, settings/…
  pages/    thin route components (unchanged routes)
```
Rules: pages use only `ui/` primitives; there are no colour literals outside `tokens.css`; one shared `StatusIndicator` is used everywhere a status appears.

## 5. Page-by-page

- **Login:** a centred card with a navy brand band, the full branding text, and clear errors (the existing 401/429 messages). The username is not pre-filled with "admin"; the field shows a placeholder instead.
- **Shell:** navy sidebar that collapses on narrow screens; a top bar showing the page title, "Updated N s ago", and a refresh button wired to `reload`; a user menu with **Change password** and **Sign out**; a skip-to-content link; one `<main>` and one `<h1>` per page.
- **Overview:** status counts as links (existing behaviour), the lab map, "Needs attention" (now including re-enrollment requests), and recent changes. The getting-started panel is kept for an empty estate.
- **Computers:** TanStack table with sortable columns, column chooser, status, location and search filters (all already supported by the server), sticky header and virtualised rows. Filters stay in the hash query, as today. Clicking a row opens the detail page.
- **Computer detail:** a header with hostname, status, location and actions (Approve re-enrollment, Block/Unblock, Delete) using an accessible confirm dialog instead of `confirm()`. Tabs as today (summary, hardware, software, performance, changes), using Radix Tabs that keep the URL in sync.
- **Changes / Software / Software history:** consistent table and filter bar, the existing "Load more" paging, and proper empty states.
- **Settings:** split into clear sections: Enrollment codes (create in a dialog, code shown once with a copy button, revoke with confirm), Administrators (**add, remove**, change your own password), Scan settings, and Audit log. The re-enrollment approvals appear under Computers and Overview, not hidden away here.

## 6. States and accessibility (every page)
- Each page has loading skeletons, an error state with a retry button, and an empty state that says what to do next.
- WCAG 2.2 AA covers: contrast, focus visible (2 px primary ring), target size ≥ 24 px, keyboard paths for every action, `aria-live` for refresh and toasts, labelled forms, and no colour-only meaning.
- Every control does something real. There are no placeholder buttons, and no fake numbers, sparklines or trends.

## 7. API changes (each needs your approval; none affect the agent)
1. **Paged and sorted `GET /devices`** (Phase 4): add `limit`, `offset` and `sort`. When `limit` is present the response is `{ rows, total }`; without it the response is unchanged, so nothing breaks. Tests are written first.
2. **Compact `GET /devices/map`** (Phase 4): returns only `[id, hostname, location, status]` per machine, so the lab map stays small with thousands of PCs.
3. **Optional: `POST /devices/{id}/dismiss-reenrollment`** (Phase 7): lets an admin clear a request they don't want to approve (a deferred item from PR #9).
If you prefer no API changes, (1) and (2) can wait until the estate is large. The UI works without them by loading everything, as it does today.

## 8. Phases (each one is a separate PR)

| # | PR | Contents |
|---|---|---|
| 0 | **Change-password screen** (now, separate from the redesign) | A small form in the current Settings page, using the existing endpoint. It is urgent because the admin password was exposed. |
| 1 | Audit | This document. |
| 2 | Foundations | Tailwind v4, tokens, Inter, Lucide, the `ui/` primitives, Sonner. Pages look almost the same; old CSS stays until each page moves. |
| 3 | Shell + login | AppShell, sidebar branding, user menu, skip link, responsive sidebar. |
| 4 | Overview + Computers | Lab map, needs-attention list, TanStack/virtual table, and API 1–2 if approved. |
| 5 | Detail + telemetry | Header actions, confirm dialogs, tabs, chart restyle and keyboard access. |
| 6 | Changes + software | Tables, filters, empty states. |
| 7 | Settings + admin + re-enrollment | Codes dialog, add/remove admins, password in the user menu, re-enrollment polish, API 3 if approved. |
| 8 | A11y / performance / regression | axe pass, keyboard walkthrough, Lighthouse, bundle check, screenshots at 360 / 768 / 1440 px, removal of the leftover old CSS. |

**Every phase ends with:** `npm run build` (typecheck plus build into wwwroot), ESLint (added in Phase 2, since none exists today), Vitest and Testing Library tests for new components and logic (added in Phase 2), the server tests when the API changes, a Playwright walkthrough of the real flows against a local server, and a summary of the files changed, the dependencies added and any issues found.

## 9. Risks and what I need from you
- **UCU crest:** please supply an official file (SVG preferred) and confirm we're allowed to use it. Until then the branding is text only.
- **Two style systems during migration:** old CSS and Tailwind live side by side for Phases 2–7. The risk is mitigated by migrating page by page and deleting the old rules in Phase 8.
- **Deploys:** each merged phase can ship with the existing `update.sh`, because the UI is built into wwwroot. There are no database changes except where API items 1–3 are approved, and those are additive.
- **Testing gap:** there are no frontend tests today. Phase 2 adds Vitest, so behaviour is pinned before larger rewrites.
