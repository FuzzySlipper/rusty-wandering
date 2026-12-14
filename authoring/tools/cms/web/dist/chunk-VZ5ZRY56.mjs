/* @asset-studio 174a01e52216 */
var Ut=`/* Scoped under the plugins' root (host/mount.ts), so nothing here reaches Studio's own page. */
.wandering-cms {
& {
  color-scheme: dark;
  --bg: #151918;
  --panel: #202622;
  --raised: #252e27;
  --line: #39443c;
  --text: #f2eee5;
  --muted: #b1bdb2;
  --accent: #e4b282;
  --accent-ink: #271c13;
  --green: #9ed2ad;
  font: 16px/1.5 system-ui, sans-serif;
  background: var(--bg);
  color: var(--text);
}
& *, & { box-sizing: border-box; }
a { color: var(--accent); text-underline-offset: .16em; }
:focus-visible { outline: 2px solid var(--accent); outline-offset: 3px; }
h1, h2, h3, p { margin: 0; }
h1, h2 { font-family: Georgia, serif; font-weight: 500; }
h1 { font-size: clamp(2.3rem, 4vw, 3.7rem); line-height: 1.1; letter-spacing: -.035em; }
h2 { font-size: 1.5rem; }
h3 { font-size: 1.05rem; }
.muted, dt, small, caption { color: var(--muted); }
code { color: var(--accent); font-size: .85em; }
small { font-size: .83rem; }
.visually-hidden { clip-path: inset(50%); position: absolute; width: 1px; height: 1px; overflow: hidden; white-space: nowrap; }
.shell { max-width: 2100px; margin: auto; min-height: 100%; }
.navigation { display: flex; flex-wrap: wrap; gap: 4px; padding: 8px clamp(18px, 3.4vw, 64px) 0; border-bottom: 1px solid var(--line); background: #1a211c; }
.navigation a, .external { color: var(--muted); text-decoration: none; padding: 7px 12px; border-radius: 5px 5px 0 0; }
.navigation a:hover, .navigation a[aria-current] { background: var(--raised); color: var(--text); }
.navigation a[aria-current] { box-shadow: inset 0 -3px var(--accent); }
.external { display: block; margin-top: 25px; border: 1px solid var(--line); color: var(--accent); }
.workspace { padding: 0 clamp(18px, 3.4vw, 64px) 60px; min-width: 0; }
.actions, .filters { display: flex; align-items: end; flex-wrap: wrap; gap: 8px; }

input, select, button, .button { font: inherit; color: var(--text); background: var(--panel); border: 1px solid var(--line); border-radius: 5px; min-height: 36px; padding: 6px 11px; }
select { appearance: none; padding-right: 34px; background-image: linear-gradient(45deg, transparent 50%, var(--muted) 50%), linear-gradient(135deg, var(--muted) 50%, transparent 50%); background-position: calc(100% - 15px) 54%, calc(100% - 10px) 54%; background-size: 5px 5px; background-repeat: no-repeat; }
button, .button { cursor: pointer; text-decoration: none; display: inline-flex; align-items: center; width: fit-content; white-space: nowrap; }
button:hover, .button:hover, .external:hover { border-color: var(--accent); }
button:disabled { opacity: .62; cursor: wait; }
.primary { background: var(--accent); color: var(--accent-ink); border-color: var(--accent); font-weight: 650; }
.page-heading, .section-heading, .output { display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 12px; }
.page-heading { margin: 28px 0 22px; }
.page-heading p, .output p, .brief { color: var(--muted); margin-top: 6px; }
.breadcrumb { display: inline-block; margin-top: 24px; font-size: .89rem; }
.breadcrumb + .page-heading { margin-top: 13px; }
.brief { max-width: 800px; margin: -6px 0 22px; }
.panel { background: var(--panel); border: 1px solid var(--line); border-radius: 7px; }
.panel { padding: 16px; margin-bottom: 14px; }
.panel h2 { margin-bottom: 6px; }
.table-wrap { overflow-x: auto; }
table { width: 100%; border-collapse: collapse; font-size: .88rem; text-align: left; }
th { color: var(--muted); font-weight: 550; }
th, td { padding: 9px 9px; border-bottom: 1px solid var(--line); vertical-align: top; }
tbody tr:last-child td { border-bottom: 0; }
td:first-child code { display: block; }
.chip { display: inline-block; color: var(--muted); background: #2b332c; padding: 2px 7px; border-radius: 4px; font-size: .77rem; white-space: nowrap; }
.chip.approved { color: #d1f0d7; background: #224533; }
.chip.needs-Patch, .chip.needs-check { color: #f6d9a2; background: #493a24; }
.chip.failed, .chip.rejected { color: #ffb5ac; background: #4a2925; }
.filters { margin: 0 0 16px; }
.filters output { color: var(--muted); padding: 5px 4px; }

.preview { height: 126px; display: grid; place-items: center; overflow: hidden; min-width: 0; background: #303a31; border-radius: 5px; }
.preview img { display: block; width: 100%; height: 100%; min-height: 0; object-fit: contain; padding: 5px; }
.preview.pixel img { image-rendering: pixelated; }
.output { margin: 10px 0 2px; font-size: .9rem; }
.output p { margin: 3px 0 0; font-size: .86rem; }
.facts { display: flex; flex-wrap: wrap; gap: 12px 25px; }
.facts dt { font-size: .82rem; }
.facts dd { margin: 1px 0 0; font-size: .94rem; }
figcaption { font-size: .82rem; margin-top: 6px; color: var(--muted); }
figcaption button { font-size: .8rem; min-height: 28px; margin-top: 4px; }
.source-link { display: inline-block; margin: 2px 0 5px; font-size: .88rem; }
.asset-views { grid-template-columns: repeat(2, minmax(0, 1fr)); }
.asset-views .preview { height: auto; aspect-ratio: 16 / 9; }
.empty { color: var(--muted); padding: 13px 0; }
#action-status { margin: 8px 0; color: var(--accent); }
#action-status:empty { display: none; }
summary { cursor: pointer; color: var(--accent); }
pre { overflow: auto; max-height: 340px; padding: 10px; background: var(--bg); }
pre.report { max-height: none; white-space: pre-wrap; font-size: .82rem; }
@media (max-width: 800px) {
  .shell { grid-template-columns: 1fr; }
  .sidebar { position: static; min-height: 0; padding: 12px 18px; border-right: 0; border-bottom: 1px solid var(--line); }
  .brand { padding-bottom: 8px; }
  .navigation { display: flex; flex-wrap: wrap; }
  .external { margin-top: 8px; width: fit-content; }
}
.rating-bar { display: flex; flex-wrap: wrap; align-items: center; gap: 7px; }
.filters .mark-filter { display: flex; align-items: center; align-self: center; gap: 6px; padding: 20px 2px 4px; }
button[data-mark][aria-pressed="true"] { color: var(--accent); border-color: var(--accent); background: #392e23; }
.review-good { color: #d1f0d7; background: #224533; }
.review-maybe { color: #f6d9a2; background: #493a24; }
.review-bad { color: #ffb5ac; background: #4a2925; }
.rating-bar button[aria-pressed="true"] { border-color: currentColor; }
.record-review .rating-bar { margin-bottom: 10px; }
.record-review label { display: block; margin-bottom: 6px; color: var(--muted); font-size: .89rem; }
.record-review textarea { display: block; width: 100%; margin-top: 3px; padding: 7px; font: inherit; color: var(--text); background: var(--bg); border: 1px solid var(--line); border-radius: 4px; }
.record-review output, .mark-bar output { color: var(--accent); padding-left: 5px; }
.record-review details { margin-top: 8px; }

/* Wandering additions */
.shell.wide { max-width: none; }
.warning { color: #f6d9a2; background: #3a3020; border: 1px solid #5c4a2a; border-radius: 5px; padding: 6px 10px; margin: 8px 0; }
.plain { list-style: none; padding: 0; margin: 6px 0; display: grid; gap: 4px; }
pre.json { max-height: 480px; font-size: .8rem; }
.golden-status { display: flex; flex-wrap: wrap; align-items: baseline; gap: 4px 14px; padding: 6px clamp(18px, 3.4vw, 64px); font-size: .86rem; color: var(--muted); border-bottom: 1px solid var(--line); }
.golden-status.stale strong { color: #f6d9a2; }
.golden-status .warning { margin: 0; }
.git-status { font-size: .82rem; color: var(--muted); }
&.inspector-slot .inspector { display: grid; gap: 6px; font-size: .9rem; min-width: 0; overflow-wrap: anywhere; }
&.inspector-slot .inspector pre.json { max-height: 320px; overflow: auto; }
.git-status li { overflow-wrap: anywhere; }
.atlas-heading { margin: 18px 0 12px; }
.atlas-heading h1 { font-size: 2rem; }
.atlas-body { display: grid; grid-template-columns: 270px minmax(0, 1fr); gap: 14px; align-items: start; }
.atlas-controls { display: grid; gap: 8px; position: sticky; top: 8px; max-height: calc(100vh - 16px); overflow: auto; }
.atlas-controls label { display: grid; gap: 3px; color: var(--muted); font-size: .86rem; }
.atlas-controls h3 { margin-top: 8px; font-family: Georgia, serif; font-weight: 500; }
.atlas-controls .toggle { display: flex; align-items: center; gap: 7px; color: var(--text); }
.toggle input { min-height: 0; accent-color: var(--accent); }
.toggle i, .legend i { display: inline-block; width: 12px; height: 12px; border-radius: 2px; border: 1px solid #0006; }
.legend { list-style: none; margin: 0; padding: 0; display: grid; grid-template-columns: 1fr 1fr; gap: 3px 8px; font-size: .78rem; color: var(--muted); }
.legend li { display: flex; align-items: center; gap: 5px; }
.legend-ramp { display: grid; grid-template-columns: 1fr 1fr; font-size: .78rem; color: var(--muted); }
.legend-ramp i { grid-column: 1 / -1; height: 12px; border-radius: 3px; }
.legend-ramp span:last-child { text-align: right; }
.atlas-main { min-width: 0; }
.atlas-canvas { height: calc(100vh - 230px); min-height: 420px; border: 1px solid var(--line); border-radius: 7px; overflow: hidden; }
.atlas-canvas canvas { width: 100%; height: 100%; display: block; cursor: crosshair; touch-action: none; }
.atlas-readout { display: flex; flex-wrap: wrap; gap: 6px 16px; padding: 6px 2px; font-size: .84rem; min-height: 2em; }
.atlas-inspector { margin-top: 8px; }
.atlas-inspector .facts dd { overflow-wrap: anywhere; }
@media (max-width: 1000px) { .atlas-body { grid-template-columns: 1fr; } .atlas-controls { position: static; max-height: none; } }
.findings { margin: 4px 0 12px; padding-left: 20px; }
.findings li { margin: 3px 0; }
.findings li.bad { color: #ffb5ac; }
.cave-views { display: flex; flex-wrap: wrap; gap: 14px; align-items: flex-start; }
.cave-views figure { margin: 0; }
.cave-canvas { display: block; border: 1px solid var(--line); border-radius: 4px; image-rendering: pixelated; max-width: 100%; }
.cave-legend { grid-template-columns: repeat(auto-fill, minmax(190px, 1fr)); margin: 8px 0 12px; }
.route-profile { width: 100%; max-width: 900px; height: auto; background: #1a211c; border-radius: 6px; }
.warning-text { color: #f6d9a2; display: block; }
.cave-3d-controls { display: flex; flex-wrap: wrap; gap: 6px 16px; align-items: center; margin-bottom: 8px; }
.cave-3d-controls label { display: inline-flex; gap: 6px; align-items: center; color: var(--muted); font-size: .86rem; }
.cave-3d-controls input[type="range"] { min-height: 0; width: 140px; accent-color: var(--accent); }
.relief .atlas-controls > * { min-width: 0; }
.relief .atlas-controls select { width: 100%; }
.relief .atlas-controls small { overflow-wrap: anywhere; }
.relief-canvas { position: relative; height: calc(100vh - 150px); min-height: 480px; border: 1px solid var(--line); border-radius: 6px; overflow: hidden; }
.relief-labels { position: absolute; inset: 0; pointer-events: none; overflow: hidden; }
.relief-label { position: absolute; left: 0; top: 0; padding: 0 4px; border-radius: 3px; background: #101412b0; color: #fff3d6; font: 600 .78rem/1.4 system-ui, sans-serif; white-space: nowrap; }
.relief-main { display: grid; gap: 8px; min-width: 0; }
.relief-readout { display: flex; flex-wrap: wrap; gap: 4px 18px; align-items: baseline; font-size: .9rem; }
.relief-readout code { font-size: .95rem; }
.relief-goto { display: flex; gap: 6px; }
.relief-goto input { width: 9.5em; }
.cave-3d-canvas { height: min(70vh, 620px); border: 1px solid var(--line); border-radius: 6px; overflow: hidden; }
.influence-rules > div { display: grid; gap: 4px; }
.influence-rule { display: flex; justify-content: space-between; gap: 8px; text-align: left; min-height: 30px; padding: 4px 9px; }
.influence-rule small { color: inherit; opacity: .75; white-space: nowrap; }
.influence-map { border: 1px solid var(--line); border-radius: 7px; overflow: hidden; max-width: min(100%, calc(100vh - 230px)); aspect-ratio: 1; }
.influence-map canvas { width: 100%; height: 100%; display: block; cursor: crosshair; touch-action: none; }
.swatch { display: inline-block; width: 12px; height: 12px; border-radius: 2px; border: 1px solid #0006; vertical-align: -1px; }
.town-blocks { display: grid; grid-template-columns: 220px minmax(0, 1fr); gap: 14px; align-items: start; }
.town-block-list { display: grid; gap: 10px; position: sticky; top: 8px; max-height: calc(100vh - 16px); overflow: auto; }
.town-block-list h3 { margin: 0 0 4px; font-family: Georgia, serif; font-weight: 500; text-transform: capitalize; }
.town-block-list a { display: flex; gap: 8px; align-items: center; padding: 4px; border: 1px solid transparent; border-radius: 5px; color: var(--text); text-decoration: none; }
.town-block-list a[aria-current="page"] { border-color: var(--accent); background: var(--panel); }
.town-block-list small { display: block; }
.town-block-main { display: grid; gap: 12px; min-width: 0; }
.town-block-main h2 { margin: 0; }
.town-block-canvas { height: min(62vh, 560px); border: 1px solid var(--line); border-radius: 6px; overflow: hidden; background: #1a211c; }
.town-block-columns { display: grid; grid-template-columns: auto minmax(0, 1fr); gap: 12px; align-items: start; }
.town-plan { display: block; border-radius: 3px; flex: none; }
@media (max-width: 1000px) { .town-blocks, .town-block-columns { grid-template-columns: 1fr; } .town-block-list { position: static; max-height: none; } }
.globe-main { display: grid; gap: 12px; min-width: 0; align-content: start; }
.globe-main > .panel { margin-bottom: 0; }
.culture-layout { display: grid; grid-template-columns: minmax(0, 3fr) minmax(240px, 1fr); gap: 14px; align-items: start; }
.culture-map svg { width: 100%; height: auto; max-height: 72vh; display: block; background: #182029; border-radius: 5px; }
.culture-map circle { cursor: pointer; }
.culture-swatch { display: inline-block; width: 10px; height: 10px; border-radius: 2px; margin-right: 6px; vertical-align: middle; }
tr.selected td { background: rgba(228, 178, 130, .12); }
.globe-editor textarea { display: block; width: 100%; min-height: 460px; margin: 8px 0; padding: 8px; font: .78rem/1.45 ui-monospace, SFMono-Regular, monospace; color: var(--text); background: var(--bg); border: 1px solid var(--line); border-radius: 4px; resize: vertical; }
.globe-editor .actions label { display: grid; gap: 3px; color: var(--muted); font-size: .86rem; }
.globe-tabs { display: flex; flex-wrap: wrap; gap: 6px; margin: 12px 0 8px; }
.globe-tabs button[aria-pressed="true"] { color: var(--accent); border-color: var(--accent); background: #392e23; }
.globe-picture { margin: 0; }
.globe-picture img { display: block; width: 100%; height: auto; border-radius: 5px; background: #0d1110; }
.globe-runs li { display: grid; font-size: .86rem; }
.globe-runs a[aria-current] { color: var(--text); font-weight: 600; }
.globe-error { color: #ffb5ac; white-space: pre-wrap; font-size: .86rem; margin: 0; }
.globe-log { font-size: .74rem; max-height: 10rem; overflow: auto; margin: 0; white-space: pre-wrap; }
.globe-controls input:not([type="checkbox"]), .globe-controls select { width: 100%; min-width: 0; }
.wildlife-kpis { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 10px; }
.wildlife-kpi { background: var(--panel); border: 1px solid var(--line); border-radius: 6px; padding: 7px 11px; display: grid; gap: 1px; min-width: 140px; }
.wildlife-kpi span { font-size: .76rem; color: var(--muted); }
.wildlife-kpi strong { font-size: 1.05rem; }
.wildlife-kpi small { font-size: .75rem; color: var(--muted); }
.wildlife-kpi-warn { border-color: #9e48a6; background: #2c1e2e; }
.wildlife-kpi-warn strong { color: #f2a4fa; }
.chip.wildlife-overlap { color: #f7c6fc; background: #4f2254; }
.wildlife-presets { display: flex; flex-wrap: wrap; gap: 4px; }
.wildlife-presets button { min-height: 26px; padding: 2px 7px; font-size: .78rem; }
.wildlife-group { border-top: 1px solid var(--line); padding-top: 6px; }
.wildlife-group > summary { display: flex; align-items: center; justify-content: space-between; gap: 6px; list-style: none; color: var(--text); }
.wildlife-group > summary::-webkit-details-marker { display: none; }
.wildlife-species-list { display: grid; gap: 3px; margin-top: 6px; padding-left: 4px; }
.wildlife-species-row { display: grid; grid-template-columns: minmax(0, 1fr) auto auto; align-items: center; gap: 5px; font-size: .82rem; }
.wildlife-species-row .toggle { min-width: 0; overflow: hidden; }
.wildlife-species-row .toggle span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.wildlife-mini { min-height: 20px; padding: 0 6px; font-size: .72rem; color: var(--muted); }
.music-cms { display: grid; gap: 12px; padding-bottom: 72px; }
.music-lock-fieldset { border: 0; margin: 0; padding: 0; min-width: 0; }
.music-toolbar { padding: 12px 0 4px; }
.music-layout { display: grid; grid-template-columns: minmax(0, 1fr) 340px; gap: 14px; align-items: start; }
.music-main { display: grid; gap: 12px; min-width: 0; }
.music-side { display: grid; gap: 12px; position: sticky; top: 8px; max-height: calc(100vh - 90px); overflow: auto; }
.music-matrix-wrap { overflow-x: auto; margin-top: 8px; }
.music-matrix { width: 100%; border-collapse: collapse; table-layout: fixed; font-size: .88rem; }
.music-matrix th, .music-matrix td { border: 1px solid var(--line); padding: 7px 8px; vertical-align: top; text-align: left; }
.music-matrix thead th { background: #1a211c; text-transform: capitalize; font-weight: 600; }
.music-matrix tbody th { width: 150px; background: #1a211c; text-transform: capitalize; display: table-cell; }
.music-matrix tbody th small { display: block; text-transform: none; font-weight: 400; font-size: .74rem; }
.music-cell { cursor: pointer; min-height: 54px; transition: background .12s, border-color .12s; }
.music-cell.is-selected, .music-card.is-selected { outline: 2px solid var(--accent); outline-offset: -2px; background: rgba(228, 178, 130, .09); }
.music-cell.is-drop, .music-card.is-drop, .music-inbox-drop.is-drop { background: rgba(158, 210, 173, .14); outline: 2px dashed var(--green); outline-offset: -2px; }
.music-cell.is-sim, .music-card.is-sim { box-shadow: inset 0 0 0 2px var(--green); }
.music-inherit { color: var(--muted); font-size: .76rem; opacity: .78; }
.music-pills { display: flex; flex-wrap: wrap; gap: 4px; }
.music-pill { display: inline-flex; align-items: center; gap: 2px; background: var(--raised); border: 1px solid var(--line); border-radius: 4px; padding: 1px 4px; font-size: .78rem; cursor: grab; }
.music-pill.is-playing { border-color: var(--green); color: var(--green); }
.music-pill-play, .music-pill-x { background: transparent; border: none; min-height: 20px; padding: 0 3px; font-size: .78rem; }
.music-pill-x { color: var(--muted); }
.music-pill-x:hover { color: #ffb5ac; }
.music-override-groups { display: grid; gap: 12px; margin-top: 10px; }
.music-group h4 { margin: 0 0 6px; font-size: .9rem; color: var(--muted); text-transform: uppercase; letter-spacing: .04em; }
.music-cards { display: grid; grid-template-columns: repeat(auto-fill, minmax(220px, 1fr)); gap: 8px; }
.music-card { background: var(--panel); border: 1px solid var(--line); border-radius: 6px; padding: 8px 10px; cursor: pointer; display: grid; gap: 6px; }
.music-card-head { display: flex; justify-content: space-between; gap: 6px; align-items: baseline; font-size: .86rem; }
.music-card-head code { font-size: .74rem; }
.music-add-bucket { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 10px; padding: 10px; background: var(--bg); border: 1px solid var(--line); border-radius: 6px; align-items: center; }
.music-form-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(175px, 1fr)); gap: 10px; margin-top: 8px; }
.music-form-grid label, .music-inspector label { display: grid; gap: 3px; font-size: .82rem; color: var(--muted); }
.music-form-grid input, .music-form-grid select, .music-inspector input:not([type="checkbox"]), .music-inspector select { width: 100%; min-width: 0; }
.music-inspector { display: grid; gap: 8px; margin-top: 8px; }
.music-sim-out { margin-top: 10px; padding-top: 8px; border-top: 1px solid var(--line); font-size: .84rem; display: grid; gap: 3px; }
.music-track-list { display: grid; gap: 6px; margin-top: 8px; }
.music-track-row { border: 1px solid var(--line); border-radius: 5px; padding: 6px 8px; background: var(--bg); display: grid; gap: 4px; cursor: grab; }
.music-track-row.is-unassigned { border-color: #8c6a47; }
.music-track-head { display: flex; justify-content: space-between; align-items: center; gap: 6px; }
.music-track-head button { min-height: 26px; padding: 2px 8px; font-size: .82rem; }
.music-track-meta { display: flex; justify-content: space-between; align-items: center; gap: 8px; font-size: .78rem; }
.music-track-meta label { display: inline-flex; align-items: center; gap: 4px; color: var(--muted); }
.music-track-meta input { width: 64px; min-height: 26px; padding: 2px 6px; font-size: .78rem; }
.music-track-meta button { min-height: 26px; padding: 2px 7px; font-size: .76rem; }
.music-unscanned { margin-top: 8px; padding: 6px 8px; border: 1px dashed var(--accent); border-radius: 5px; font-size: .78rem; }
.music-unscanned ul { margin: 4px 0 0; padding-left: 16px; }
.music-warn { border-color: #9e48a6; background: #2c1e2e; }
.music-audition { position: sticky; bottom: 8px; display: flex; align-items: center; gap: 12px; flex-wrap: wrap; z-index: 4; }
.music-audition audio { flex: 1; min-width: 240px; height: 34px; }
@media (max-width: 1050px) { .music-layout { grid-template-columns: 1fr; } .music-side { position: static; max-height: none; } }
}
`;var se=class extends Error{status;issues;constructor(t,n,r=[]){super(t),this.name="ApiError",this.status=n,this.issues=r}};function Ht(e){return e instanceof Error&&e.name==="AbortError"}var H="",K="",q=[];function ke(e){return e.replace(/\/+$/,"")}function le(e,t,n){if(!t||n.length===0||e===null||e===void 0)return e;if(typeof e=="string"){if(e.startsWith(t+"/"))return e;for(let r of n)if(r&&e.startsWith(r))return`${t}${e}`;return e}if(Array.isArray(e))return e.map(r=>le(r,t,n));if(typeof e=="object"){let r=e,o={};for(let[i,a]of Object.entries(r))o[i]=le(a,t,n);return o}return e}async function Se(e,t,n){if(H=ke(e||""),K=ke(t||""),q=[],n?.probeMounts===!1||!H)return q;let r=n?.fetchImpl??fetch;try{let o=await r(`${H}/api/mounts`,{headers:{Accept:"application/json"}});if(o.ok){let i=await o.json();q=(Array.isArray(i)?i:Array.isArray(i?.mounts)?i.mounts:Array.isArray(i?.prefixes)?i.prefixes:[]).map(l=>typeof l=="string"?l:typeof l?.prefix=="string"?l.prefix:"").filter(l=>l.startsWith("/"))}}catch{}return q}function lt(e){if(!e)return H;if(e.startsWith("http://")||e.startsWith("https://")||H&&e.startsWith(H+"/"))return e;let t=e.startsWith("/")?e:`/${e}`;return`${H}${t}`}function pt(e){if(!e)return K;if(e.startsWith("http://")||e.startsWith("https://")||K&&e.startsWith(K+"/"))return e;let t=e.startsWith("/")?e:`/${e}`;return`${K}${t}`}async function Re(e,t){let n={Accept:"application/json",...t?.headers??{}},r;t?.body!==void 0&&(typeof t.body=="string"||t.body instanceof FormData||t.body instanceof Blob?r=t.body:(n["Content-Type"]="application/json",r=JSON.stringify(t.body)));let o=await fetch(e,{method:t?.method??"GET",headers:n,body:r,signal:t?.signal}),i=await o.text(),a;if(i)try{a=JSON.parse(i)}catch{a=i}if(!o.ok){let l=a&&typeof a=="object"?a:null,c=typeof l?.error=="string"&&l.error||typeof l?.message=="string"&&l.message||`HTTP ${o.status}`,p=Array.isArray(l?.errors)?l.errors:Array.isArray(l?.issues)?l.issues:[];throw new se(c,o.status,p)}return a}async function $t(e,t){let n=await Re(lt(e),t);return le(n,H,q)}async function $(e,t){return Re(pt(e),t)}async function Lt(e,t,n){return(await $(`/tools/${encodeURIComponent(e)}/run`,{method:"POST",body:{args:t??{},label:n}})).job}async function Nt(e,t){let n={};return t?.allowMainEdit&&(n["X-Studio-Allow-Main-Edit"]="true"),$(`/mounts/${encodeURIComponent(e)}/upload`,{method:"GET",headers:n,signal:t?.signal})}async function jt(e,t,n,r){let o=new FormData;o.append("path",t),r?.overwrite&&o.append("overwrite","true");let i=t.split("/").pop()||"upload.bin",a=r?.fileName||(typeof File<"u"&&n instanceof File&&n.name?n.name:i);o.append("file",n,a);let l={};return r?.allowMainEdit&&(l["X-Studio-Allow-Main-Edit"]="true"),$(`/mounts/${encodeURIComponent(e)}/upload`,{method:"POST",body:o,headers:l,signal:r?.signal})}var Ce="__asPluginKitMounted",T=null,Te=[],M="",J=null,pe=new Set;function L(e){let t=(e??"").trim();return!t||t==="/"?"":t.startsWith("/")?t:`/${t}`}function Ee(){for(let e of pe)try{e(M)}catch{}}function Pe(e,t=[]){if(T=e,Te=t,M=L(e.route),typeof window<"u"){let r=window;r[Ce]?J=null:(r[Ce]=!0,J=M)}let n=e.onRouteChange(r=>{let o=L(r);o!==M&&(M=o,Ee())});return{pluginId:e.pluginId,siblings:t,dispose:()=>{n(),T===e&&(T=null)}}}function Dt(e){return J!==null&&L(e)===J}function Wt(){return M}function Ot(e){return pe.add(e),()=>{pe.delete(e)}}function ct(e,t=!1,n=!1){let r=L(e);M=r,!t&&T&&T.navigate(r,{replace:n}),Ee()}function Bt(e){let t=L(e);t!==M&&(M=t,T?.navigate(t,{replace:!0}))}function dt(e,t="",n=!1){let r=L(t);if(T&&e===T.pluginId){ct(r,!1,n);return}T?.openPlugin(e,r,{replace:n})}function N(e,t="",n){let r=n??(typeof window<"u"?window.location.search:""),o=new URLSearchParams(r),i=new URLSearchParams,a=o.get("p"),l=o.get("wt");a&&i.set("p",a),l&&l!=="main"&&i.set("wt",l),i.set("tab",`plugin:${e}`);let c=L(t);return c&&i.set("view",c),`?${i.toString()}`}function ut(e){try{let t=new URL(e,typeof window<"u"?window.location.href:"http://localhost/"),n=t.searchParams.get("tab")??"";if(!n.startsWith("plugin:"))return null;let r=n.slice(7);return r?{pluginId:r,view:L(t.searchParams.get("view")??"")}:null}catch{return null}}function gt(e,t=!1){let n=ut(e);return n&&T&&(n.pluginId===T.pluginId||Te.includes(n.pluginId))?(dt(n.pluginId,n.view,t),!0):!1}function ce(e){if(e.defaultPrevented||e.button!==0||e.metaKey||e.ctrlKey||e.shiftKey||e.altKey)return!1;let n=e.target?.closest?.("a[href]");if(!n||n.target||n.hasAttribute("download"))return!1;let r=n.getAttribute("href");return r&&gt(r)?(e.preventDefault(),!0):!1}function ze(e,t=""){let n=(t??"").trim(),r=(e.contentHash??"").trim();return!!e.stale||n!==""&&r!==""&&r!==n?{...e,stale:!0,previousRating:e.previousRating||e.rating||"",rating:""}:{...e,stale:!1}}var de=class{scope;revision;rows=new Map;listeners=new Set;loadPromise=null;constructor(t,n=""){this.scope=t,this.revision=n}subscribe(t){return this.listeners.add(t),()=>{this.listeners.delete(t)}}emit(){for(let t of this.listeners)try{t()}catch{}}get(t){return this.rows.get(t)}all(){return Array.from(this.rows.values())}async load(t=!1){if(this.loadPromise&&!t)return this.loadPromise;let n=new URLSearchParams({scope:this.scope});return this.revision&&n.set("liveHash",this.revision),this.loadPromise=$(`/reviews?${n.toString()}`).then(r=>{this.rows.clear();let o=r?.reviews,i=Array.isArray(o)?o:o&&typeof o=="object"?Object.values(o):[];for(let a of i)a&&a.assetId&&this.rows.set(a.assetId,ze(a,this.revision));this.emit()}).catch(()=>{this.loadPromise=null}),this.loadPromise}buildSavePayload(t,n){let r={scope:this.scope,assetId:t};return n.rating!==void 0&&(r.rating=n.rating,this.revision&&(r.contentHash=this.revision)),n.marked!==void 0&&(r.marked=n.marked),n.note!==void 0&&(r.note=n.note),r}async save(t,n){let r=this.buildSavePayload(t,n),o=await $("/reviews",{method:"PUT",body:r}),i=ze(o,this.revision);return this.rows.set(t,i),this.emit(),i}},Ae=new Map;function Me(e,t=""){let n=JSON.stringify([e,t]),r=Ae.get(n);return r||(r=new de(e,t),Ae.set(n,r)),r}function ft(e,t){let n=Me(t.scope,t.revision??"");n.load();let r="",o="",i=!1,a=document.createElement("div");a.className="as-pk-review-bar",a.style.cssText="display:flex;flex-direction:column;gap:6px;padding:8px 10px;border:1px solid rgba(255,255,255,0.12);border-radius:8px;background:rgba(255,255,255,0.03);font-size:12px;",e.innerHTML="",e.appendChild(a);let l=()=>{let p=n.get(t.assetId);i||(o=p?.note??"",i=!0);let d=p?.rating??"",s=!!p?.marked,g=!!p?.stale,u=p?.previousRating??"";a.innerHTML="";let b=document.createElement("div");b.style.cssText="display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap;";let k=document.createElement("strong");if(k.textContent=t.heading||`Review (${t.assetId})`,b.appendChild(k),g){let h=document.createElement("span");h.textContent=u?`Needs re-review (was ${u})`:"Needs re-review",h.style.cssText="font-size:10.5px;padding:1px 7px;border-radius:999px;background:rgba(240,164,59,0.18);color:#f0a43b;border:1px solid rgba(240,164,59,0.4);",b.appendChild(h)}a.appendChild(b);let x=document.createElement("div");x.style.cssText="display:flex;align-items:center;gap:5px;flex-wrap:wrap;";let f=(h,S,D,U)=>{let C=document.createElement("button");return C.type="button",C.textContent=h,C.disabled=!!t.readOnly,U!==void 0&&(C.dataset.rating=U),C.setAttribute("aria-pressed",S?"true":"false"),C.style.cssText=`padding:3px 8px;border-radius:6px;font-size:11.5px;cursor:pointer;border:1px solid ${S?"rgba(228,169,76,0.65)":"rgba(255,255,255,0.16)"};background:${S?"rgba(228,169,76,0.2)":"rgba(255,255,255,0.05)"};color:${S?"#e4a94c":"inherit"};`,C.addEventListener("click",D),C},m=async h=>{r="Saving\u2026",l();try{let S=await n.save(t.assetId,{rating:d===h?"":h});r="Saved",t.onSaved?.(S.rating)}catch(S){r=S instanceof Error?S.message:String(S)}l()};x.appendChild(f("\u2713 Good",d==="good",()=>void m("good"),"good")),x.appendChild(f("? Maybe",d==="maybe",()=>void m("maybe"),"maybe")),x.appendChild(f("! Bad",d==="bad",()=>void m("bad"),"bad")),d&&x.appendChild(f("Clear",!1,()=>void m(""),"")),x.appendChild(f(s?"\u2605 Marked":"\u2606 Mark",s,async()=>{r="Saving\u2026",l();try{await n.save(t.assetId,{marked:!s}),r="Saved"}catch(h){r=h instanceof Error?h.message:String(h)}l()})),a.appendChild(x);let z=document.createElement("div");z.style.cssText="display:flex;gap:6px;align-items:flex-start;";let y=document.createElement("textarea");y.rows=2,y.value=o,y.disabled=!!t.readOnly,y.placeholder="Review notes\u2026",y.style.cssText="flex:1;min-width:0;padding:5px 7px;border-radius:6px;border:1px solid rgba(255,255,255,0.16);background:rgba(0,0,0,0.25);color:inherit;font-size:12px;resize:vertical;",y.addEventListener("input",()=>{o=y.value});let F=f("Save Note",!1,async()=>{r="Saving\u2026",l();try{await n.save(t.assetId,{note:o}),r="Note saved"}catch(h){r=h instanceof Error?h.message:String(h)}l()});if(z.appendChild(y),z.appendChild(F),a.appendChild(z),r){let h=document.createElement("output");h.textContent=r,h.style.cssText="font-size:10.5px;opacity:0.75;",a.appendChild(h)}};l();let c=n.subscribe(()=>{let p=n.get(t.assetId);p&&!o&&p.note&&(o=p.note),l()});return()=>{c(),e.innerHTML=""}}var mt=typeof HTMLElement<"u"?HTMLElement:class{},X=class extends mt{static get observedAttributes(){return["scope","asset-id","revision","heading","readonly"]}cleanup=null;connectedCallback(){this.remount()}disconnectedCallback(){this.cleanup?.(),this.cleanup=null}attributeChangedCallback(){this.isConnected&&this.remount()}remount(){this.cleanup?.();let t=this.getAttribute("scope")||"",n=this.getAttribute("asset-id")||"";!t||!n||(this.cleanup=ft(this,{scope:t,assetId:n,revision:this.getAttribute("revision")||"",heading:this.getAttribute("heading")||void 0,readOnly:this.hasAttribute("readonly")&&this.getAttribute("readonly")!=="false"}))}};async function Yt(){return $("/freshness")}function _t(e,t,n){if(e.innerHTML="",!t)return()=>{};let r=document.createElement("div");r.className="as-pk-drift-banner";let o=t.stale;r.style.cssText=`display:flex;flex-direction:column;gap:5px;padding:${n?.compact?"6px 10px":"8px 12px"};border-radius:8px;border:1px solid ${o?"rgba(240,164,59,0.45)":"rgba(61,196,171,0.35)"};background:${o?"rgba(240,164,59,0.1)":"rgba(61,196,171,0.08)"};font-size:12px;`;let i=document.createElement("div");i.style.cssText="display:flex;align-items:center;gap:8px;flex-wrap:wrap;";let a=document.createElement("strong");a.textContent=`${o?"\u26A0":"\u2713"} ${t.label}`,i.appendChild(a);let l=(c,p=!1)=>{let d=document.createElement("span");d.textContent=c,d.style.cssText=`font-size:10.5px;font-family:monospace;padding:1px 7px;border-radius:999px;border:1px solid ${p?"rgba(240,164,59,0.5)":"rgba(255,255,255,0.16)"};color:${p?"#f0a43b":"inherit"};`,i.appendChild(d)};if(t.manifestFound?(t.fingerprint&&l(t.fingerprint),t.watchedCommitsSince>0?l(`${t.watchedCommitsSince} generator commit${t.watchedCommitsSince===1?"":"s"} behind`,!0):t.commitsSince>0&&l(`${t.commitsSince} repo commits since export`),t.dirtyNow&&l(`${t.dirtyFiles?.length??1} uncommitted`,!0),t.dirtyAtExport&&l("dirty at export",!0),t.configChanged&&l("config changed",!0)):l("export missing",!0),t.exporterBuilt===!1&&l("exporter not built",!0),r.appendChild(i),o&&t.generatorNote){let c=document.createElement("div");c.textContent=t.generatorNote,c.style.cssText="font-size:11.5px;opacity:0.85;",r.appendChild(c)}if((t.dirtyFiles?.length??0)>0){let c=document.createElement("details"),p=document.createElement("summary");p.textContent=`Uncommitted watched files (${t.dirtyFiles.length})`,p.style.cssText="cursor:pointer;font-size:11px;opacity:0.8;",c.appendChild(p);let d=document.createElement("pre");d.textContent=t.dirtyFiles.join(`
`),d.style.cssText="margin:4px 0 0;font-size:11px;max-height:140px;overflow:auto;opacity:0.85;",c.appendChild(d),r.appendChild(c)}return e.appendChild(r),()=>{e.innerHTML=""}}var xt=typeof HTMLElement<"u"?HTMLElement:class{},ue=class extends xt{report=null;cleanup=null;set data(t){this.report=t,this.render()}get data(){return this.report}connectedCallback(){this.render()}disconnectedCallback(){this.cleanup?.(),this.cleanup=null}render(){this.cleanup?.(),this.cleanup=_t(this,this.report,{compact:this.hasAttribute("compact")})}};function Ie(){typeof customElements>"u"||(customElements.get("as-review-bar")||customElements.define("as-review-bar",X),customElements.get("as-drift-banner")||customElements.define("as-drift-banner",ue))}function Z(){try{if(typeof window<"u"&&window.sessionStorage)return window.sessionStorage}catch{}return null}function Ue(e,t,n=Z()){if(!n)return t;try{let r=n.getItem(e);return r===null?t:JSON.parse(r)}catch{return t}}function ht(e,t,n=Z()){if(n)try{n.setItem(e,JSON.stringify(t))}catch{}}function bt(e,t,n,r=Z()){let o=Ue(e,n,r),i=typeof t=="function"?t(o):t;return ht(e,i,r),i}function nn(e,t){let n=e.endsWith(":")?e:`${e}:`,r=()=>t!==void 0?t:Z();return{get:(o,i)=>Ue(n+o,i,r()),set:(o,i,a)=>bt(n+o,i,a,r()),remove:o=>{try{r()?.removeItem(n+o)}catch{}}}}function on(e){let t=e.target??(typeof window<"u"?window:null);if(!t)return()=>{};let n=e.vertical!==!1,r=o=>{let i=o;if(i.metaKey||i.ctrlKey||i.altKey)return;let a=i.target,l=a?.tagName;if(l==="INPUT"||l==="TEXTAREA"||l==="SELECT"||a?.isContentEditable)return;let c=0;if(i.key==="ArrowRight"||i.key==="j"||n&&i.key==="ArrowDown")c=1;else if(i.key==="ArrowLeft"||i.key==="k"||n&&i.key==="ArrowUp")c=-1;else return;let p=e.getItems();if(p.length<=1)return;let d=p.indexOf(e.getActiveId());if(d<0)return;let s=d+c;e.wrap?s=(s+p.length)%p.length:s=Math.max(0,Math.min(p.length-1,s)),s!==d&&(i.preventDefault(),e.onSelect(p[s]))};return t.addEventListener("keydown",r),()=>t.removeEventListener("keydown",r)}var ne,_,Ne,vt,j,He,je,Fe,De,_e,ge,fe,We,G={},Oe=[],wt=/acit|ex(?:s|g|n|p|$)|rph|grid|ows|mnc|ntw|ine[ch]|zoo|^ord|itera/i,re=Array.isArray;function I(e,t){for(var n in t)e[n]=t[n];return e}function xe(e){e&&e.parentNode&&e.parentNode.removeChild(e)}function yt(e,t,n){var r,o,i,a={};for(i in t)i=="key"?r=t[i]:i=="ref"?o=t[i]:a[i]=t[i];if(arguments.length>2&&(a.children=arguments.length>3?ne.call(arguments,2):n),typeof e=="function"&&e.defaultProps!=null)for(i in e.defaultProps)a[i]===void 0&&(a[i]=e.defaultProps[i]);return Y(e,a,r,o,null)}function Y(e,t,n,r,o){var i={type:e,props:t,key:n,ref:r,__k:null,__:null,__b:0,__e:null,__c:null,constructor:void 0,__v:o??++Ne,__i:-1,__u:0};return o==null&&_.vnode!=null&&_.vnode(i),i}function O(e){return e.children}function ee(e,t){this.props=e,this.context=t}function W(e,t){if(t==null)return e.__?W(e.__,e.__i+1):null;for(var n;t<e.__k.length;t++)if((n=e.__k[t])!=null&&n.__e!=null)return n.__e;return typeof e.type=="function"?W(e):null}function Be(e){var t,n;if((e=e.__)!=null&&e.__c!=null){for(e.__e=e.__c.base=null,t=0;t<e.__k.length;t++)if((n=e.__k[t])!=null&&n.__e!=null){e.__e=e.__c.base=n.__e;break}return Be(e)}}function me(e){(!e.__d&&(e.__d=!0)&&j.push(e)&&!te.__r++||He!==_.debounceRendering)&&((He=_.debounceRendering)||je)(te)}function te(){for(var e,t,n,r,o,i,a,l=1;j.length;)j.length>l&&j.sort(Fe),e=j.shift(),l=j.length,e.__d&&(n=void 0,o=(r=(t=e).__v).__e,i=[],a=[],t.__P&&((n=I({},r)).__v=r.__v+1,_.vnode&&_.vnode(n),he(t.__P,n,r,t.__n,t.__P.namespaceURI,32&r.__u?[o]:null,i,o??W(r),!!(32&r.__u),a),n.__v=r.__v,n.__.__k[n.__i]=n,qe(i,n,a),n.__e!=o&&Be(n)));te.__r=0}function Ve(e,t,n,r,o,i,a,l,c,p,d){var s,g,u,b,k,x,f=r&&r.__k||Oe,m=t.length;for(c=kt(n,t,f,c,m),s=0;s<m;s++)(u=n.__k[s])!=null&&(g=u.__i===-1?G:f[u.__i]||G,u.__i=s,x=he(e,u,g,o,i,a,l,c,p,d),b=u.__e,u.ref&&g.ref!=u.ref&&(g.ref&&be(g.ref,null,u),d.push(u.ref,u.__c||b,u)),k==null&&b!=null&&(k=b),4&u.__u||g.__k===u.__k?c=Ke(u,c,e):typeof u.type=="function"&&x!==void 0?c=x:b&&(c=b.nextSibling),u.__u&=-7);return n.__e=k,c}function kt(e,t,n,r,o){var i,a,l,c,p,d=n.length,s=d,g=0;for(e.__k=new Array(o),i=0;i<o;i++)(a=t[i])!=null&&typeof a!="boolean"&&typeof a!="function"?(c=i+g,(a=e.__k[i]=typeof a=="string"||typeof a=="number"||typeof a=="bigint"||a.constructor==String?Y(null,a,null,null,null):re(a)?Y(O,{children:a},null,null,null):a.constructor===void 0&&a.__b>0?Y(a.type,a.props,a.key,a.ref?a.ref:null,a.__v):a).__=e,a.__b=e.__b+1,l=null,(p=a.__i=St(a,n,c,s))!==-1&&(s--,(l=n[p])&&(l.__u|=2)),l==null||l.__v===null?(p==-1&&(o>d?g--:o<d&&g++),typeof a.type!="function"&&(a.__u|=4)):p!=c&&(p==c-1?g--:p==c+1?g++:(p>c?g--:g++,a.__u|=4))):e.__k[i]=null;if(s)for(i=0;i<d;i++)(l=n[i])!=null&&(2&l.__u)==0&&(l.__e==r&&(r=W(l)),Je(l,l));return r}function Ke(e,t,n){var r,o;if(typeof e.type=="function"){for(r=e.__k,o=0;r&&o<r.length;o++)r[o]&&(r[o].__=e,t=Ke(r[o],t,n));return t}e.__e!=t&&(t&&e.type&&!n.contains(t)&&(t=W(e)),n.insertBefore(e.__e,t||null),t=e.__e);do t=t&&t.nextSibling;while(t!=null&&t.nodeType==8);return t}function St(e,t,n,r){var o,i,a=e.key,l=e.type,c=t[n];if(c===null&&e.key==null||c&&a==c.key&&l===c.type&&(2&c.__u)==0)return n;if(r>(c!=null&&(2&c.__u)==0?1:0))for(o=n-1,i=n+1;o>=0||i<t.length;){if(o>=0){if((c=t[o])&&(2&c.__u)==0&&a==c.key&&l===c.type)return o;o--}if(i<t.length){if((c=t[i])&&(2&c.__u)==0&&a==c.key&&l===c.type)return i;i++}}return-1}function $e(e,t,n){t[0]=="-"?e.setProperty(t,n??""):e[t]=n==null?"":typeof n!="number"||wt.test(t)?n:n+"px"}function Q(e,t,n,r,o){var i;e:if(t=="style")if(typeof n=="string")e.style.cssText=n;else{if(typeof r=="string"&&(e.style.cssText=r=""),r)for(t in r)n&&t in n||$e(e.style,t,"");if(n)for(t in n)r&&n[t]===r[t]||$e(e.style,t,n[t])}else if(t[0]=="o"&&t[1]=="n")i=t!=(t=t.replace(De,"$1")),t=t.toLowerCase()in e||t=="onFocusOut"||t=="onFocusIn"?t.toLowerCase().slice(2):t.slice(2),e.l||(e.l={}),e.l[t+i]=n,n?r?n.t=r.t:(n.t=_e,e.addEventListener(t,i?fe:ge,i)):e.removeEventListener(t,i?fe:ge,i);else{if(o=="http://www.w3.org/2000/svg")t=t.replace(/xlink(H|:h)/,"h").replace(/sName$/,"s");else if(t!="width"&&t!="height"&&t!="href"&&t!="list"&&t!="form"&&t!="tabIndex"&&t!="download"&&t!="rowSpan"&&t!="colSpan"&&t!="role"&&t!="popover"&&t in e)try{e[t]=n??"";break e}catch{}typeof n=="function"||(n==null||n===!1&&t[4]!="-"?e.removeAttribute(t):e.setAttribute(t,t=="popover"&&n==1?"":n))}}function Le(e){return function(t){if(this.l){var n=this.l[t.type+e];if(t.u==null)t.u=_e++;else if(t.u<n.t)return;return n(_.event?_.event(t):t)}}}function he(e,t,n,r,o,i,a,l,c,p){var d,s,g,u,b,k,x,f,m,z,y,F,h,S,D,U,C,A=t.type;if(t.constructor!==void 0)return null;128&n.__u&&(c=!!(32&n.__u),i=[l=t.__e=n.__e]),(d=_.__b)&&d(t);e:if(typeof A=="function")try{if(f=t.props,m="prototype"in A&&A.prototype.render,z=(d=A.contextType)&&r[d.__c],y=d?z?z.props.value:d.__:r,n.__c?x=(s=t.__c=n.__c).__=s.__E:(m?t.__c=s=new A(f,y):(t.__c=s=new ee(f,y),s.constructor=A,s.render=Ct),z&&z.sub(s),s.props=f,s.state||(s.state={}),s.context=y,s.__n=r,g=s.__d=!0,s.__h=[],s._sb=[]),m&&s.__s==null&&(s.__s=s.state),m&&A.getDerivedStateFromProps!=null&&(s.__s==s.state&&(s.__s=I({},s.__s)),I(s.__s,A.getDerivedStateFromProps(f,s.__s))),u=s.props,b=s.state,s.__v=t,g)m&&A.getDerivedStateFromProps==null&&s.componentWillMount!=null&&s.componentWillMount(),m&&s.componentDidMount!=null&&s.__h.push(s.componentDidMount);else{if(m&&A.getDerivedStateFromProps==null&&f!==u&&s.componentWillReceiveProps!=null&&s.componentWillReceiveProps(f,y),!s.__e&&(s.shouldComponentUpdate!=null&&s.shouldComponentUpdate(f,s.__s,y)===!1||t.__v==n.__v)){for(t.__v!=n.__v&&(s.props=f,s.state=s.__s,s.__d=!1),t.__e=n.__e,t.__k=n.__k,t.__k.some(function(V){V&&(V.__=t)}),F=0;F<s._sb.length;F++)s.__h.push(s._sb[F]);s._sb=[],s.__h.length&&a.push(s);break e}s.componentWillUpdate!=null&&s.componentWillUpdate(f,s.__s,y),m&&s.componentDidUpdate!=null&&s.__h.push(function(){s.componentDidUpdate(u,b,k)})}if(s.context=y,s.props=f,s.__P=e,s.__e=!1,h=_.__r,S=0,m){for(s.state=s.__s,s.__d=!1,h&&h(t),d=s.render(s.props,s.state,s.context),D=0;D<s._sb.length;D++)s.__h.push(s._sb[D]);s._sb=[]}else do s.__d=!1,h&&h(t),d=s.render(s.props,s.state,s.context),s.state=s.__s;while(s.__d&&++S<25);s.state=s.__s,s.getChildContext!=null&&(r=I(I({},r),s.getChildContext())),m&&!g&&s.getSnapshotBeforeUpdate!=null&&(k=s.getSnapshotBeforeUpdate(u,b)),U=d,d!=null&&d.type===O&&d.key==null&&(U=Ge(d.props.children)),l=Ve(e,re(U)?U:[U],t,n,r,o,i,a,l,c,p),s.base=t.__e,t.__u&=-161,s.__h.length&&a.push(s),x&&(s.__E=s.__=null)}catch(V){if(t.__v=null,c||i!=null)if(V.then){for(t.__u|=c?160:128;l&&l.nodeType==8&&l.nextSibling;)l=l.nextSibling;i[i.indexOf(l)]=null,t.__e=l}else for(C=i.length;C--;)xe(i[C]);else t.__e=n.__e,t.__k=n.__k;_.__e(V,t,n)}else i==null&&t.__v==n.__v?(t.__k=n.__k,t.__e=n.__e):l=t.__e=Rt(n.__e,t,n,r,o,i,a,c,p);return(d=_.diffed)&&d(t),128&t.__u?void 0:l}function qe(e,t,n){for(var r=0;r<n.length;r++)be(n[r],n[++r],n[++r]);_.__c&&_.__c(t,e),e.some(function(o){try{e=o.__h,o.__h=[],e.some(function(i){i.call(o)})}catch(i){_.__e(i,o.__v)}})}function Ge(e){return typeof e!="object"||e==null?e:re(e)?e.map(Ge):I({},e)}function Rt(e,t,n,r,o,i,a,l,c){var p,d,s,g,u,b,k,x=n.props,f=t.props,m=t.type;if(m=="svg"?o="http://www.w3.org/2000/svg":m=="math"?o="http://www.w3.org/1998/Math/MathML":o||(o="http://www.w3.org/1999/xhtml"),i!=null){for(p=0;p<i.length;p++)if((u=i[p])&&"setAttribute"in u==!!m&&(m?u.localName==m:u.nodeType==3)){e=u,i[p]=null;break}}if(e==null){if(m==null)return document.createTextNode(f);e=document.createElementNS(o,m,f.is&&f),l&&(_.__m&&_.__m(t,i),l=!1),i=null}if(m===null)x===f||l&&e.data===f||(e.data=f);else{if(i=i&&ne.call(e.childNodes),x=n.props||G,!l&&i!=null)for(x={},p=0;p<e.attributes.length;p++)x[(u=e.attributes[p]).name]=u.value;for(p in x)if(u=x[p],p!="children"){if(p=="dangerouslySetInnerHTML")s=u;else if(!(p in f)){if(p=="value"&&"defaultValue"in f||p=="checked"&&"defaultChecked"in f)continue;Q(e,p,null,u,o)}}for(p in f)u=f[p],p=="children"?g=u:p=="dangerouslySetInnerHTML"?d=u:p=="value"?b=u:p=="checked"?k=u:l&&typeof u!="function"||x[p]===u||Q(e,p,u,x[p],o);if(d)l||s&&(d.__html===s.__html||d.__html===e.innerHTML)||(e.innerHTML=d.__html),t.__k=[];else if(s&&(e.innerHTML=""),Ve(t.type==="template"?e.content:e,re(g)?g:[g],t,n,r,m=="foreignObject"?"http://www.w3.org/1999/xhtml":o,i,a,i?i[0]:n.__k&&W(n,0),l,c),i!=null)for(p=i.length;p--;)xe(i[p]);l||(p="value",m=="progress"&&b==null?e.removeAttribute("value"):b!==void 0&&(b!==e[p]||m=="progress"&&!b||m=="option"&&b!==x[p])&&Q(e,p,b,x[p],o),p="checked",k!==void 0&&k!==e[p]&&Q(e,p,k,x[p],o))}return e}function be(e,t,n){try{if(typeof e=="function"){var r=typeof e.__u=="function";r&&e.__u(),r&&t==null||(e.__u=e(t))}else e.current=t}catch(o){_.__e(o,n)}}function Je(e,t,n){var r,o;if(_.unmount&&_.unmount(e),(r=e.ref)&&(r.current&&r.current!==e.__e||be(r,null,t)),(r=e.__c)!=null){if(r.componentWillUnmount)try{r.componentWillUnmount()}catch(i){_.__e(i,t)}r.base=r.__P=null}if(r=e.__k)for(o=0;o<r.length;o++)r[o]&&Je(r[o],t,n||typeof e.type!="function");n||xe(e.__e),e.__c=e.__=e.__e=void 0}function Ct(e,t,n){return this.constructor(e,n)}function ve(e,t,n){var r,o,i,a;t==document&&(t=document.documentElement),_.__&&_.__(e,t),o=(r=typeof n=="function")?null:n&&n.__k||t.__k,i=[],a=[],he(t,e=(!r&&n||t).__k=yt(O,null,[e]),o||G,G,t.namespaceURI,!r&&n?[n]:o?null:t.firstChild?ne.call(t.childNodes):null,i,!r&&n?n:o?o.__e:t.firstChild,r,a),qe(i,e,a)}function mn(e){function t(n){var r,o;return this.getChildContext||(r=new Set,(o={})[t.__c]=this,this.getChildContext=function(){return o},this.componentWillUnmount=function(){r=null},this.shouldComponentUpdate=function(i){this.props.value!==i.value&&r.forEach(function(a){a.__e=!0,me(a)})},this.sub=function(i){r.add(i);var a=i.componentWillUnmount;i.componentWillUnmount=function(){r&&r.delete(i),a&&a.call(i)}}),n.children}return t.__c="__cC"+We++,t.__=e,t.Provider=t.__l=(t.Consumer=function(n,r){return n.children(r)}).contextType=t,t}ne=Oe.slice,_={__e:function(e,t,n,r){for(var o,i,a;t=t.__;)if((o=t.__c)&&!o.__)try{if((i=o.constructor)&&i.getDerivedStateFromError!=null&&(o.setState(i.getDerivedStateFromError(e)),a=o.__d),o.componentDidCatch!=null&&(o.componentDidCatch(e,r||{}),a=o.__d),a)return o.__E=o}catch(l){e=l}throw e}},Ne=0,vt=function(e){return e!=null&&e.constructor==null},ee.prototype.setState=function(e,t){var n;n=this.__s!=null&&this.__s!==this.state?this.__s:this.__s=I({},this.state),typeof e=="function"&&(e=e(I({},n),this.props)),e&&I(n,e),e!=null&&this.__v&&(t&&this._sb.push(t),me(this))},ee.prototype.forceUpdate=function(e){this.__v&&(this.__e=!0,e&&this.__h.push(e),me(this))},ee.prototype.render=O,j=[],je=typeof Promise=="function"?Promise.prototype.then.bind(Promise.resolve()):setTimeout,Fe=function(e,t){return e.__v.__b-t.__v.__b},te.__r=0,De=/(PointerCapture)$|Capture$/i,_e=0,ge=Le(!1),fe=Le(!0),We=0;var Tt="wandering-cms";async function bn(e,t,n,r){let o=Pe(t,n.siblings);await Se(t.extBase,t.apiBase),Ie();let i=document.createElement("style");i.textContent=n.css;let a=document.createElement("div");return a.className=[Tt,n.className].filter(Boolean).join(" "),a.addEventListener("click",ce),e.replaceChildren(i,a),ve(r(),a),()=>{o.dispose(),ve(null,a),a.removeEventListener("click",ce)}}var Et=0;function yn(e,t,n,r,o,i){t||(t={});var a,l,c=t;if("ref"in c)for(l in c={},t)l=="ref"?a=t[l]:c[l]=t[l];var p={type:e,props:c,key:n,ref:a,__k:null,__:null,__b:0,__e:null,__c:null,constructor:void 0,__v:--Et,__i:-1,__u:0,__source:o,__self:i};if(typeof e=="function"&&(a=e.defaultProps))for(l in a)c[l]===void 0&&(c[l]=a[l]);return _.vnode&&_.vnode(p),p}var B,v,we,Xe,oe=0,it=[],w=_,Ze=w.__b,Qe=w.__r,Ye=w.diffed,et=w.__c,tt=w.unmount,nt=w.__;function ae(e,t){w.__h&&w.__h(v,e,oe||t),oe=0;var n=v.__H||(v.__H={__:[],__h:[]});return e>=n.__.length&&n.__.push({}),n.__[e]}function Cn(e){return oe=1,Pt(at,e)}function Pt(e,t,n){var r=ae(B++,2);if(r.t=e,!r.__c&&(r.__=[n?n(t):at(void 0,t),function(l){var c=r.__N?r.__N[0]:r.__[0],p=r.t(c,l);c!==p&&(r.__N=[p,r.__[1]],r.__c.setState({}))}],r.__c=v,!v.__f)){var o=function(l,c,p){if(!r.__c.__H)return!0;var d=r.__c.__H.__.filter(function(g){return!!g.__c});if(d.every(function(g){return!g.__N}))return!i||i.call(this,l,c,p);var s=r.__c.props!==l;return d.forEach(function(g){if(g.__N){var u=g.__[0];g.__=g.__N,g.__N=void 0,u!==g.__[0]&&(s=!0)}}),i&&i.call(this,l,c,p)||s};v.__f=!0;var i=v.shouldComponentUpdate,a=v.componentWillUpdate;v.componentWillUpdate=function(l,c,p){if(this.__e){var d=i;i=void 0,o(l,c,p),i=d}a&&a.call(this,l,c,p)},v.shouldComponentUpdate=o}return r.__N||r.__}function Tn(e,t){var n=ae(B++,3);!w.__s&&ot(n.__H,t)&&(n.__=e,n.u=t,v.__H.__h.push(n))}function En(e){return oe=5,zt(function(){return{current:e}},[])}function zt(e,t){var n=ae(B++,7);return ot(n.__H,t)&&(n.__=e(),n.__H=t,n.__h=e),n.__}function Pn(e){var t=v.context[e.__c],n=ae(B++,9);return n.c=e,t?(n.__==null&&(n.__=!0,t.sub(v)),t.props.value):e.__}function At(){for(var e;e=it.shift();)if(e.__P&&e.__H)try{e.__H.__h.forEach(ie),e.__H.__h.forEach(ye),e.__H.__h=[]}catch(t){e.__H.__h=[],w.__e(t,e.__v)}}w.__b=function(e){v=null,Ze&&Ze(e)},w.__=function(e,t){e&&t.__k&&t.__k.__m&&(e.__m=t.__k.__m),nt&&nt(e,t)},w.__r=function(e){Qe&&Qe(e),B=0;var t=(v=e.__c).__H;t&&(we===v?(t.__h=[],v.__h=[],t.__.forEach(function(n){n.__N&&(n.__=n.__N),n.u=n.__N=void 0})):(t.__h.forEach(ie),t.__h.forEach(ye),t.__h=[],B=0)),we=v},w.diffed=function(e){Ye&&Ye(e);var t=e.__c;t&&t.__H&&(t.__H.__h.length&&(it.push(t)!==1&&Xe===w.requestAnimationFrame||((Xe=w.requestAnimationFrame)||Mt)(At)),t.__H.__.forEach(function(n){n.u&&(n.__H=n.u),n.u=void 0})),we=v=null},w.__c=function(e,t){t.some(function(n){try{n.__h.forEach(ie),n.__h=n.__h.filter(function(r){return!r.__||ye(r)})}catch(r){t.some(function(o){o.__h&&(o.__h=[])}),t=[],w.__e(r,n.__v)}}),et&&et(e,t)},w.unmount=function(e){tt&&tt(e);var t,n=e.__c;n&&n.__H&&(n.__H.__.forEach(function(r){try{ie(r)}catch(o){t=o}}),n.__H=void 0,t&&w.__e(t,n.__v))};var rt=typeof requestAnimationFrame=="function";function Mt(e){var t,n=function(){clearTimeout(r),rt&&cancelAnimationFrame(t),setTimeout(e)},r=setTimeout(n,100);rt&&(t=requestAnimationFrame(n))}function ie(e){var t=v,n=e.__c;typeof n=="function"&&(e.__c=void 0,n()),v=t}function ye(e){var t=v;e.__c=e.__(),v=t}function ot(e,t){return!e||e.length!==t.length||t.some(function(n,r){return n!==e[r]})}function at(e,t){return typeof t=="function"?t(e):t}var R={world:"world",towns:"towns",globe:"globe",culture:"culture-map",people:"people-census",music:"music",inspector:"wandering-inspector"},Mn=Object.values(R);function In(e){switch(e){case"town-blocks":case"golden-towns":return R.towns;case"globe":return R.globe;case"culture":return R.culture;case"people":return R.people;case"music":return R.music;default:return R.world}}var E=e=>encodeURIComponent(e),P=e=>N(R.world,e),Un=e=>P(`/cave/${E(e)}`),Hn=()=>P("/caves"),$n=e=>P(e?`/atlas/${E(e)}`:"/atlas"),Ln=()=>P("/underground"),Nn=e=>P(e?`/traversal/${E(e)}`:"/traversal"),jn=e=>P(e===void 0?"/towers":`/towers/${e}`),Fn=e=>P(e===void 0?"/canyon-structures":`/canyon-structures/${e}`),Dn=e=>N(R.towns,e?`/town-blocks/${E(e)}`:"/town-blocks"),Wn=e=>N(R.towns,e?`/golden-towns/${E(e)}`:"/golden-towns"),On=()=>P("/influences"),Bn=e=>N(R.globe,e?`/globe/${E(e)}`:"/globe"),Vn=e=>N(R.culture,e?`/culture/${E(e)}`:"/culture"),Kn=e=>N(R.people,e?`/people/${E(e)}`:"/people"),qn=e=>P(e?`/wildlife/${E(e)}`:"/wildlife");var Gn=e=>P(e?`/relief/${Math.round(e.x)},${Math.round(e.z)},${Math.round(e.km)}`:"/relief"),Jn=(e,t)=>P(`/system/${E(e)}/${E(t)}`);function Xn(e){let[t,...n]=e.replace(/^[#/]+/,"").split("/"),r=decodeURIComponent(n.join("/"));switch(t){case"atlas":return{page:"atlas",ref:r||void 0};case"caves":return{page:"caves"};case"cave":return{page:"cave",id:r};case"underground":return{page:"underground"};case"traversal":return r?{page:"spot",name:r}:{page:"traversal"};case"influences":return{page:"influences"};case"relief":{let[o,i,a]=r.split(",").map(Number);return{page:"relief",view:[o,i,a].every(Number.isFinite)&&a>0?{x:o,z:i,km:a}:void 0}}case"towers":return r?{page:"tower",index:Number(r)}:{page:"towers"};case"canyon-structures":return r?{page:"canyon-structure",index:Number(r)}:{page:"canyon-structures"};case"town-blocks":return{page:"town-blocks",key:r||void 0};case"golden-towns":return{page:"golden-towns",slug:r||void 0};case"globe":return{page:"globe",folder:r||void 0};case"culture":return{page:"culture",tradition:r||void 0};case"people":return{page:"people",settlement:r||void 0};case"wildlife":return{page:"wildlife",kind:r||void 0};case"music":return{page:"music",bucket:r||void 0};case"system":{let o=decodeURIComponent(n[0]??"fine"),i=decodeURIComponent(n.slice(1).join("/"));return{page:"system",level:o,id:i}}default:return null}}function Zn(e){switch(e.page){case"cave":return"caves";case"system":return"underground";case"spot":return"traversal";case"tower":return"towers";case"canyon-structure":return"canyon-structures";default:return e.page}}export{Ut as a,se as b,Ht as c,Se as d,lt as e,pt as f,$t as g,$ as h,Lt as i,Nt as j,jt as k,Pe as l,Dt as m,Wt as n,Ot as o,ct as p,Bt as q,dt as r,N as s,ut as t,gt as u,ce as v,nn as w,on as x,Yt as y,Ie as z,O as A,ve as B,mn as C,Tt as D,bn as E,yn as F,Cn as G,Tn as H,En as I,zt as J,Pn as K,R as L,Mn as M,In as N,Un as O,Hn as P,$n as Q,Ln as R,Nn as S,jn as T,Fn as U,Dn as V,Wn as W,On as X,Bn as Y,Vn as Z,Kn as _,qn as $,Gn as aa,Jn as ba,Xn as ca,Zn as da};
