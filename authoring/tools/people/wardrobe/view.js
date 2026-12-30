// Shared by the Studio tab and the self-contained HTML export.
export function mountWardrobe(root, db, photos, host = {}) {
  const $ = (id) => root.getElementById(id);
  const escape = (value) =>
    String(value ?? "")
      .replaceAll("&", "&amp;")
      .replaceAll("<", "&lt;")
      .replaceAll(">", "&gt;")
      .replaceAll('"', "&quot;")
      .replaceAll("'", "&#39;");
  const human = (text) =>
    String(text ?? "")
      .replaceAll(/[-_]/g, " ")
      .replace(/^./, (s) => s.toUpperCase());
  const unique = (items) => [...new Set(items.filter(Boolean))];
  const groups = db.plan.families;
  const group = (id) => groups.find((g) => g.id === id);
  const selected = (a, b) => (a === b ? " selected" : "");
  const join = (rows, fn) => rows.map(fn).join("");
  const label = (text, cls = "") => `<span class="tag ${cls}">${escape(text)}</span>`;
  const swatches = (colors) =>
    `<span class="swatches">${join(
      unique(colors).filter((c) => /^#[0-9a-f]{6}$/i.test(c)),
      (c) => `<i style="background:${c}" title="${c}"></i>`
    )}</span>`;
  const capitalize = (name) => human(name).replace(/^Wy /, "");
  const STAGES = ["Planned", "Pattern", "Fitted", "Painted", "In game", "Checked", "Parked"];
  const storageKey = host.storageKey ?? "wandering-years-wardrobe-v1";
  let records = {},
    local = true;
  try {
    records = host.records ?? JSON.parse(localStorage.getItem(storageKey) || "{}");
  } catch {
    local = false;
  }
  const initialStage = (row) => (row.fitted?.length || row.section === "faces" ? "In game" : STAGES[0]);
  const stage = (row) => records[row.key]?.stage ?? initialStage(row);
  function persist() {
    host.save?.(records);
    try {
      localStorage.setItem(storageKey, JSON.stringify(records));
    } catch {
      local = false;
    }
  }
  const fitName = (id) => db.plan.startingFits[id]?.label ?? db.fits.find(f => f.id === id)?.label ?? human(id);
  const byId = new Map();
  const lists = {};
  function add(id, name, rows, description) {
    lists[id] = { name, rows, description };
    rows.forEach((row, i) => {
      row.section = id;
      row.number = i + 1;
      row.key = id + "/" + row.id;
      byId.set(row.key, row);
    });
  }
  const primary = db.outfits
    .slice()
    .sort(
      (a, b) =>
        (a.pass ?? 99) - (b.pass ?? 99) ||
        groups.indexOf(group(a.group)) - groups.indexOf(group(b.group)) ||
        a.name.localeCompare(b.name)
    );
  const isHair = (p) => ["hair", "beard"].includes(p.slot);
  add(
    "outfits",
    "Outfits",
    primary,
    "Select an outfit to compare the original, its fitted version and the layers still to make."
  );
  if (host.faceBook && db.faces?.length)
    add(
      "faces",
      "Faces & hair",
      db.faces,
      "Open a portrait to turn the head, change hair and whiskers, try headwear or check a speaking pose."
    );
  if (db.bodies?.length)
    add("bodies", "Bodies", db.bodies,
      "Compare builds at one scale. Choose a height to scale the whole figure. Open a build for side views and the Studio recipe.");
  if (db.notables?.length)
    add("notables", "Notables", db.notables,
      "Signature outfits travel with their wearers. Open a card for the portrait, body and in-game preview command.");
  const cutCount = unique(db.fits.map((f) => f.mesh)).length;
  const fabrics = db.fits.map((f) => {
    const source = primary.find((o) => o.id === f.ensemble);
    return { ...f, name: fitName(f.id), group: source?.group, pass: source?.pass };
  });
  add(
    "fabrics",
    "Fabrics & dyes",
    fabrics,
    "Select a dye to open its recipe. Choose a shared cut to compare different prints on the same wearer."
  );
  const uniforms = fabrics.filter((f) => f.service).map((f) => ({ ...f }));
  if (uniforms.length)
    add(
      "uniforms",
      "Uniforms",
      uniforms,
      "Choose a wearer to compare the same person across land and sea. Open any kit for its game recipe."
    );
  add(
    "plan",
    "Conversion plan",
    groups,
    "Proposed build order. Reuse patterns and paint, then settle each distinct stack of clothes on its intended body."
  );
  add(
    "cloth",
    "Clothes",
    db.cloth,
    "One view per texture. Held and unused wraps appear on preview shapes only. Open a piece to see its original map."
  );
  add(
    "gear",
    "Accessories",
    db.gear.filter((t) => !isHair(t)),
    "Separate models for footwear, headwear, tools and other worn pieces. Select one to find every outfit that can use it."
  );
  add(
    "hair",
    "Original hair",
    db.gear.filter(isHair),
    "Identity choices shared by the old archetypes. Keep these with the face when changing clothes."
  );
  add(
    "cuts",
    "Cuts",
    db.cuts.map((c, i) => ({
      ...c,
      number: i + 1,
      name: "Cut " + String(i + 1).padStart(2, "0"),
      photo: c.examples[0].photo,
    })),
    "Observed combinations of frame, garment shapes and fit settings. A change of dye, material or accessory does not make a new cut."
  );
  add(
    "fits",
    "Fitted",
    db.fits.flatMap((f) =>
      f.looks.map((l) => ({
        ...l,
        id: l.recipe,
        name: fitName(f.id),
        cut: f.id,
        gender: f.gender,
        frame: f.frame,
        mesh: f.mesh,
        fabric: f.fabric,
        profiles: f.profiles,
        service: f.service,
        ensemble: f.ensemble,
        factors: f.dyes[l.dye],
      }))
    ),
    "MetaHuman trial recipes. The town and dialogue heads share the same outfit. Turn them around or copy a command for the game."
  );
  add(
    "studies",
    "Studies",
    db.studies,
    "Earlier standalone character recipes from authoring assets. These are reference looks, separate from the selectable town outfits."
  );
  const tracked = ["outfits", "cloth", "gear", "hair", "faces"].flatMap((s) => lists[s]?.rows ?? []);
  const outfit = (id) => byId.get("outfits/" + id);
  const part = (id) => byId.get("cloth/" + id) ?? byId.get("gear/" + id) ?? byId.get("hair/" + id);
  const fit = (id) =>
    lists.fits.rows.find((l) => l.recipe === db.plan.startingFits[id]?.recipe) ??
    lists.fits.rows.find((l) => l.cut === id);
  const title = (row) =>
    row.section === "fits" ? row.recipe : row.section === "cuts" ? row.name : capitalize(row.name);
  const display = (row) =>
    row.section === "cuts"
      ? row.examples.map((s) => outfit(s.outfit))
      : row.used
        ? unique([...row.used, ...row.omitted]).map(outfit)
        : [row];
  const pinned = (r) => display(r).some((o) => o?.pins?.length);
  const preview = (row) => row.views?.front ?? (photos[row.photo] ? row.photo : "map-" + row.id);
  const itemTags = (r) => [
    r.label,
    r.name,
    r.age,
    r.hair,
    r.beards,
    r.id,
    r.archetype,
    r.kind,
    r.slot,
    r.frame,
    r.mesh,
    r.ensemble,
    r.kit && Object.values(r.kit),
    r.looks?.map((l) => [l.recipe, l.gear]),
    r.brief,
    r.tags,
    r.profiles,
    r.cloth,
    r.gear,
    r.colors?.map((c) => [c.id, c.label]),
    r.pins?.map((p) => [p.name, p.role]),
    group(r.group)?.name,
    records[r.key]?.note,
  ];
  const matchText = (r) =>
    [
      itemTags(r),
      display(r).map(itemTags),
      Object.values(r.dimensions ?? {}),
      r.section === "plan" ? [r.make, ...db.outfits.filter((o) => o.group === r.id).map(itemTags)] : [],
    ]
      .flat(Infinity)
      .join(" ")
      .toLowerCase();
  const pic = (id, alt) =>
    photos[id]
      ? `<img loading="lazy" alt="${escape(alt)}" data-photo="${escape(id)}">`
      : '<span class="tag">No preview</span>';
  function installPictures(node) {
    for (const image of node.querySelectorAll("img[data-photo]")) image.src = photos[image.dataset.photo];
  }
  const portraits = host.faceBook?.({ escape, human, pic, join, photos, fitName, download, eyeColours: db.eyeColours });
  const mini = (row) =>
    row
      ? `<button class="mini" data-key="${escape(row.key)}">${pic(preview(row), "")}<span>${escape(title(row))}</span></button>`
      : "";
  const related = (heading, rows) =>
    rows.filter(Boolean).length
      ? `<h3>${escape(heading)} · ${rows.filter(Boolean).length}</h3><div class="inline">${join(rows.filter(Boolean), mini)}</div>`
      : "";
  const person = (gender) => (gender === "female" ? "Women" : "Men");
  const stageTag = (r) =>
    label(
      stage(r),
      ["Checked", "In game"].includes(stage(r)) ? "green" : stage(r) === "Planned" ? "" : "red"
    );
  const dims = (c) =>
    ["top", "bottom", "cloak"]
      .map((k) => c.dimensions[k])
      .filter((k) => k !== "none")
      .map(human)
      .join(" · ");
  const command = (l) => "craft.people.fit " + l.recipe + " inn";
  const link = (s, text, family = "") =>
    `<button class="link" data-section="${s}" data-group="${family}">${escape(text)}</button>`;
  const rowTags = (row, f) => unique(display(row).flatMap((o) => o[f] ?? []));
  const reference = (id) => db.plan.portraits.references?.[id] ?? human(id);
  function townMix() {
    const pools = db.townFacePools ?? [];
    const total = pools.reduce((sum, pool) => sum + pool.weight, 0);
    if (!total) return "";
    return `<h4>Town mix</h4>
      <div class="mixKey">${join(pools, ({ id, weight }) =>
        `<div><span>${escape(reference(id))}</span><b>${Number(((100 * weight) / total).toFixed(1))}%</b></div>`
      )}</div>
      <p>Target shares for town faces. Names and trades are chosen separately.</p>`;
  }
  const projection = {
    gender: ["Frame", (r) => rowTags(r, "gender").concat(r.gender ?? []), person],
    group: ["Pattern family", (r) => rowTags(r, "group"), (id) => group(id)?.name],
    profile: ["Resident profile", (r) => rowTags(r, "profiles"), human],
    pass: ["Pass", (r) => rowTags(r, "pass").map(String), (n) => n + " · " + db.plan.passes[n - 1].name],
    kind: ["Type", (r) => [r.kind], human],
    status: ["Source use", (r) => [r.status], (s) => s],
    pin: ["Named wearers", (r) => (pinned(r) ? ["Named look"] : ["Other outfits"]), (s) => s],
    stage: ["Progress", (r) => [stage(r)], (s) => s],
    cloak: ["Outer layer", (r) => [r.dimensions?.cloak], human],
    service: ["Service", (r) => [r.service], (name) => name],
    cut: ["Fabric", (r) => [r.cut], fitName],
    mesh: ["Shared cut", (r) => [r.mesh], (name) => human(name.replace(".glb", ""))],
    face: ["Wearer", (r) => unique(r.looks?.map((l) => l.face) ?? [r.face]), human],
    age: ["Age", (r) => [r.age], portraits?.label],
    townPool: ["Town reference", (r) => [r.townPool ?? "custom"], reference],
    hairstyle: ["Hairstyle", (r) => r.hair, portraits?.label],
    whiskers: ["Facial hair", (r) => r.beards, portraits?.label],
    hat: ["Hat", (r) => r.hats, portraits?.label],
  };
  const controls = {
    outfits: ["group", "pass", "gender", "profile", "pin", "stage"],
    faces: ["gender", "age", "townPool", "hairstyle", "whiskers", "hat", "stage"],
    bodies: ["gender", "kind"],
    notables: ["gender", "kind"],
    uniforms: ["service", "face"],
    fabrics: ["pass", "group", "mesh", "face", "profile"],
    cloth: ["kind", "status", "group", "stage"],
    gear: ["kind", "group", "stage"],
    hair: ["kind", "stage"],
    studies: ["gender", "group"],
    fits: ["cut", "face", "gender", "profile"],
    cuts: ["gender", "group", "cloak", "pin"],
    plan: [],
  };
  let section = "outfits",
    originals = false,
    filters = {},
    back = false,
    query = "",
    historyStack = [],
    opened,
    currentRows = [];
  const matches = (r) =>
    (!query ||
      query
        .toLowerCase()
        .split(/\s+/)
        .every((term) => matchText(r).includes(term))) &&
    Object.entries(filters).every(([key, value]) => !value || projection[key][1](r).includes(value));
  const progress = () => db.outfits.filter((o) => stage(o) === "Checked").length;
  let dressed = false;
  let faceView = "";
  function selectSection(id, family = "") {
    section = id;
    filters = family ? { group: family } : {};
    query = "";
    back = false;
    dressed = false;
    faceView = "";
    $("search").value = "";
    $("tabs").innerHTML = join(
      Object.entries(lists),
      ([s, v]) =>
        `<button data-section="${s}" aria-current="${s === id}">${v.name}<small>${v.rows.length}</small></button>`
    );
    $("tabs").querySelector("[aria-current=true]").scrollIntoView({ block: "nearest", inline: "nearest" });
    controlsForSection();
    paint();
    (host.scroller ?? window).scrollTo(0, 0);
  }
  function controlsForSection() {
    $("filters").innerHTML = join(controls[section], (key) => {
      const [name, values, fmt] = projection[key];
      let choices = unique(lists[section].rows.flatMap(values));
      if (key === "stage") choices = STAGES;
      else choices.sort((a, b) => String(fmt(a)).localeCompare(String(fmt(b))));
      return `<label>${name}<select data-filter="${key}"><option value="">All</option>${join(
        choices,
        (c) => `<option value="${escape(c)}"${selected(filters[key], c)}>${escape(fmt(c))}</option>`
      )}</select></label>`;
    });
  }
  const bodyViews = { front: "Dressed", turn: "Three-quarter", side: "Side", back: "Back", form: "Mannequin", profile: "Mannequin side" };
  const bodyMixes = ["urban", "mixed", "rural"];
  let bodyView = "front", bodyMix = "mixed", heightOffset = 0;
  const buildFor = (row) => db.plan.bodies.builds.find((b) => b.id === row.kind);
  function bodyActions() {
    const options = (id, name, choices, value) =>
      `<select id="${id}" aria-label="${name}">${join(choices, ([k, text]) =>
        `<option value="${k}"${selected(value, k)}>${text}</option>`)}</select>`;
    return options("bodyView", "Body view", Object.entries(bodyViews), bodyView) +
      options("bodyMix", "Casting mix", bodyMixes.map((m) => [m, human(m)]), bodyMix) +
      options("bodyHeight", "Height offset", db.plan.bodies.heights.map(({offsetCm: cm}) =>
        [cm, cm === 0 ? "Middle height" : (cm > 0 ? "+" : "") + cm + " cm"]), heightOffset);
  }
  function bodyCard(row) {
    const cm = row.centreCm + heightOffset;
    const scale = cm / (100 * row.statureM);
    return `<button class="card" data-key="${escape(row.key)}">
      <span class="tile bodyTile" style="--stature:${scale}">${pic(row.views[bodyView], row.name)}</span>
      <span class="cardInfo"><h4>${escape(row.name)}</h4>
      <span>${cm} cm · ${buildFor(row)[bodyMix]}% ${bodyMix}</span></span></button>`;
  }
  function bodySummary() {
    const heights = db.plan.bodies.heights;
    const chosen = heights.find((h) => h.offsetCm === heightOffset);
    return `<h4>${human(bodyMix)} casting</h4>
      <p>Each card shows the share of that build within its frame. Height is drawn separately.</p>
      <p>${chosen[bodyMix]}% at this height. Every build can appear at all ${heights.length} heights.</p>
      <p>After saving edits in Body Library, rebuild “Publish bodies to game” before committing the fitted meshes and body list.</p>
      ${proofLinks(db.plan.bodies)}`;
  }
  function card(row) {
    if (section === "bodies") return bodyCard(row);
    if (section === "notables")
      return `<button class="card" data-key="${escape(row.key)}">
        <span class="tile">${pic(row.photo + (back ? "-back" : ""), row.name)}</span>
        <span class="cardInfo"><h4>${escape(row.name)}</h4><span>${escape(human(row.ensemble))}</span></span></button>`;
    if (section === "faces") return portraits.card(row, filters, dressed, faceView);
    const asset = ["cloth", "gear", "hair"].includes(section);
    const linked = !originals && row.fitted?.length ? fit(row.fitted[0]) : null;
    const front = linked && photos[linked.photo] ? linked.photo : preview(row);
    const image = back && photos[front + "-back"] ? front + "-back" : front;
    const subtitle = asset
      ? human(row.kind) + " · " + row.used.length + " outfits"
      : section === "cuts"
        ? dims(row)
        : section === "fits"
          ? [row.face, row.dye, row.kit?.id].filter(Boolean).map(human).join(" · ")
          : section === "studies"
            ? group(row.group)?.name
            : (group(row.group)?.name ?? "Unassigned");
    const badge =
      section === "outfits"
        ? stageTag(row) + swatches(row.colors.map((c) => c.slots.cloak ?? c.slots.top))
        : asset
          ? stageTag(row) +
            (row.status === "Sampled"
              ? row.tintable
                ? label("Dyeable", "green")
                : ""
              : label(row.status, "red"))
          : section === "fits"
            ? label("In game", "green")
            : section === "studies"
              ? label("Study")
              : label(row.examples.length + " outfits");
    return `<button class="card ${asset ? "sq" : ""}" data-key="${escape(row.key)}">
    <span class="tile">${pic(image, title(row))}<span class="serial">${String(row.number).padStart(2, "0")}</span>
    ${pinned(row) ? '<span class="star" title="Named look">★</span>' : ""}</span>
    <span class="cardInfo"><h4>${escape(section === "fits" ? row.name : title(row))}</h4><p>${escape(subtitle)}</p>
    <span class="token">${badge}</span></span></button>`;
  }
  function uniformCard(row) {
    const look = row.looks.find((l) => l.face === filters.face) ?? row.looks[0];
    return `<button class="card" data-key="fits/${escape(look.recipe)}">
      <span class="tile">${pic(look.photo + (back ? "-back" : ""), row.name)}</span>
      <span class="cardInfo"><h4>${escape(row.name)}</h4><p>${escape(row.service)} · ${escape(human(look.face))}</p>
      <span class="token">${escape(human(look.dye))}</span></span></button>`;
  }
  function fabricRow(row) {
    const face = filters.face || row.looks[0].face;
    const colours = row.looks.filter((l) => l.face === face);
    const kits = row.kits ?? [null];
    return `<section class="clothRow">
      <div><h4>${escape(row.name)}</h4><small>${escape(human(face))} · ${escape(human(row.mesh.replace(".glb", "")))} cut</small></div>
      ${join(
        kits,
        (kit) => `
      ${kit ? `<div class="kit">${escape([kit.hat, kit.glasses, kit.neck, kit.carry].filter(Boolean).map(human).join(" · "))}</div>` : ""}
      <div class="colours">${join(
        colours.filter((l) => l.kit?.id === kit?.id),
        (l) =>
          `<button data-key="fits/${escape(l.recipe)}" title="${escape(l.recipe)}">
          <span class="tile">${pic(l.photo + (back ? "-back" : ""), l.recipe)}</span>${escape(human(l.dye))}
        </button>`
      )}</div>`
      )}
    </section>`;
  }
  function proofLinks(pass) {
    if (!host.assets || !pass?.proofs?.length) return "";
    return `<div class="proofs">Compare ${join(
      pass.proofs,
      ([name, path]) => `<a href="${escape(host.assets + path)}" target="_blank">${escape(name)} ↗</a>`
    )}</div>`;
  }
  function planView(rows) {
    const coverage = db.profiles.filter((p) => p.fits.length);
    return (
      `<section class="block"><h3>What a conversion keeps</h3>
    <p>Keep each ensemble’s purpose, colour choices and named wearers. Build a reusable pattern for each distinct silhouette. Settle the overlapping layers together for each compatible frame. Share the result across faces and dyes.</p>
    <p>Separate hat, hair and glasses checks from the clothing fit. Check wrists, straps, boot clearance and hems on a full walk. Check the collar and hairline in the same wearer’s live portrait.</p>
    <div class="rule">${cutCount} fitted cuts · ${fabrics.length} fabrics · ${lists.fits.rows.length} trial combinations · ${progress()} of ${db.outfits.length} source outfits marked checked</div>
    <p>The town trial looks for a matching ensemble on the resident’s frame and profile first. Otherwise it tries a shared cut for that profile. Named people and children keep their own clothes.</p>
    <p>Protect the signature details of the named looks. Apply Firmer to skin and cloth and Dry brush to hair and whiskers. Check collars, hats and mouth movement in Faces &amp; hair.</p>
    <details><summary>Profile coverage · ${coverage.length} of ${db.profiles.length} have a trial fit</summary>
    <div class="coverage">${join(
      db.profiles,
      (p) => `<button data-profile="${escape(p.id)}">${escape(human(p.id))}
      <small>${escape(p.fits.join(", ") || "Needs a fit")} · ${p.outfits.length} original outfits</small></button>`
    )}</div></details>
    <details><summary>Sampling and scope</summary><p>${db.sampleCount.toLocaleString()} deterministic adult recipes from the C# builder, one pool per ensemble. Counts of cuts describe observed combinations. Material, hair, dye and accessory changes do not multiply the cut count.</p>
    <p>MPFB2 views are native medium previews in the idle pose. The fitted views use the town meshes under matching inspection light. Earlier authoring studies are listed separately. A star marks a specific named look.</p></details></section>` +
      join(db.plan.passes, (pass, i) => {
        const families = rows.filter((g) => g.pass === i + 1);
        if (!families.length) return "";
        const outfits = primary.filter((o) => families.some((g) => g.id === o.group));
        return `<section class="block"><div class="over">Pass ${i + 1} &nbsp; / &nbsp; ${outfits.length} outfits</div>
        <h2>${escape(pass.name)}</h2><p>${escape(pass.goal)}</p>${outfits.some((o) => o.fitted.length) ? `<button class="link" data-section="fabrics" data-pass="${i + 1}">Compare fabrics and dyes →</button>` : ""}${proofLinks(pass)}${join(
          families,
          (g) => {
            const members = outfits.filter((o) => o.group === g.id);
            return `<div class="family"><h4>${escape(g.name)} ${label(members.filter((o) => stage(o) === "Checked").length + " / " + members.length + " checked")}</h4>
            <p>${escape(g.make)}</p><div class="inline">${join(members, mini)}</div>
            <div class="linkbox">${link("outfits", "View family →", g.id)}</div></div>`;
          }
        )}</section>`;
      })
    );
  }
  function paint() {
    const tab = lists[section],
      rows = tab.rows.filter(matches);
    currentRows = rows;
    $("heading").textContent =
      tab.name + " · " + rows.length + (rows.length !== tab.rows.length ? " of " + tab.rows.length : "");
    $("desc").textContent = section === "faces" && faceView
      ? "Compare heads at one scale, without hair or clothing. Open a face to see it dressed."
      : tab.description;
    $("actions").innerHTML =
      (section === "bodies" ? bodyActions() : "") +
      (section === "faces"
        ? `<select aria-label="Face view" id="faceView">${join(
            [["", "Portraits"], ["skin", "Skin paint"], ["sculpt", "Clay front"], ["profile", "Clay profile"]],
            ([id, name]) => `<option value="${id}"${selected(faceView, id)}>${name}</option>`
          )}</select>
          <button id="headwear" aria-pressed="${dressed && !faceView}">${dressed && !faceView ? "Remove headwear" : "Show headwear"}</button>`
        : "") +
      (section === "outfits"
        ? `<button id="source" aria-pressed="${originals}">${originals ? "Show fitted" : "Show originals"}</button>`
        : "") +
      (["outfits", "fits", "fabrics", "notables", "uniforms"].includes(section)
        ? `<button id="rotate" aria-pressed="${back}">${back ? "Front view" : "Rear view"}</button>`
        : "") +
      (section === "plan"
        ? `<button id="print">${host.plan ? "Plan PDF" : "Print plan"}</button>`
        : '<button id="export">Save list</button>');
    $("sidebar").innerHTML =
      section === "bodies" ? bodySummary() : section === "uniforms"
        ? `<h4>Port Lee</h4><p>These kits can be selected by recipe. Ordinary residents keep their civilian wardrobe.</p>${proofLinks(db.plan.uniforms)}`
        : section === "faces"
        ? `${townMix()}${proofLinks(db.plan.portraits)}<p>${link("hair", "Original hair & beards →")}</p>`
        : proofLinks(db.plan.passes[filters.pass - 1]) +
          `<h4>Conversion</h4><p>${db.outfits.filter((r) => r.fitted?.length).length} of ${db.outfits.length} outfits linked to in-game fits · ${progress()} marked checked.</p>
    <p>${link("plan", "Open conversion plan →")}</p><p>★ &nbsp; Named look or ingredient</p>
    <p>${host.save ? "Notes and stages save with this Hub project." : "Progress is kept in this browser. Export a copy to move your notes."}</p>`;
    $("items").className =
      section === "plan"
        ? "list"
        : section === "fabrics"
          ? "clothBook"
          : section === "faces"
            ? "identities"
            : "grid";
    $("items").innerHTML =
      section === "plan"
        ? planView(rows)
        : rows.length
          ? join(rows, section === "fabrics" ? fabricRow : section === "uniforms" ? uniformCard : card)
          : '<div class="empty">No matches. <button class="link" data-section="' +
            section +
            '">Reset filters</button></div>';
    installPictures($("items"));
  }
  const dialog = $("detail"),
    article = dialog.querySelector("article");
  const figure = (id, caption, square = false) =>
    `<figure><div class="tile ${square ? "sq" : ""}">${pic(id, caption)}</div><figcaption>${escape(caption)}</figcaption></figure>`;
  const profileButtons = (ids) =>
    `<div class="linkbox">${join(ids, (id) => `<button data-profile="${escape(id)}">${escape(human(id))}</button>`)}</div>`;
  const recipePanel = (recipe) => `<details><summary>Example recipe</summary>
  <button id="recipe">Download recipe</button><pre>${escape(JSON.stringify(recipe, null, 2))}</pre></details>`;
  function track(row) {
    const state = records[row.key] ?? {};
    return `<div class="track">
    <label>Conversion stage<select id="stage">${join(STAGES, (s) => `<option${selected(s, stage(row))}>${s}</option>`)}</select></label>
    <label>Notes or proof path<textarea id="note" placeholder="What still needs a fit?">${escape(state.note)}</textarea></label>
    <p id="saveNote">${host.save ? "Notes and stages save with this Hub project." : local ? "Changes save in this browser. Export progress for a portable copy." : "Browser storage unavailable. Export progress before closing."}</p></div>`;
  }
  function drawDetails(row) {
    if (row.section === "notables") {
      const target = row.gender === "female" ? "inn" : "butcher";
      return `<div class="over">${escape(human(row.kind))} · ${escape(row.id)}</div>
        <h2>${escape(row.name)}</h2><p>${escape(row.label)}</p>
        <div class="compare">${figure(row.photo, "Front")}${figure(row.photo + "-back", "Back")}
        ${figure(row.photo + "-portrait", "Portrait", true)}</div>
        <div class="gameKey">Preview at a counter<code>craft.people.fit ${escape(row.id)} ${target}</code>
        Restore with <code>craft.people.fit seed ${target}</code></div>
        ${related("Signature outfit", [outfit(row.ensemble)])}
        ${related("Body · " + row.heightCm + " cm", [byId.get("bodies/" + row.build)])}`;
    }
    if (row.section === "bodies") {
      const cm = row.centreCm + heightOffset;
      return `<div class="over">Body Library · ${escape(row.id)}</div>
        <h2>${escape(row.name)}</h2><p>${escape(row.label)}</p>
        <p>${join(bodyMixes, (m) => label(human(m) + " " + buildFor(row)[m] + "%"))}</p>
        <p>At ${cm} cm, multiply the complete ${escape(row.frame)} figure by ${(cm / (100 * row.statureM)).toFixed(4)}.
        The views below show the original fit.</p>
        <div class="compare bodyAngles">${join(Object.entries(row.views), ([pose, id]) => figure(id, bodyViews[pose]))}</div>
        ${recipePanel(row.body)}${proofLinks(db.plan.bodies)}`;
    }
    if (row.section === "faces") return portraits.details(row) + proofLinks(db.plan.portraits) + track(row);
    const ref = fit(row.base),
      groupInfo = group(row.group);
    const heading = `<div class="over">${escape(lists[row.section].name)} &nbsp; / &nbsp; ${escape(row.archetype || row.frame || row.kind || row.gender)}</div>
    <h2>${escape(title(row))}</h2><p>${escape(row.label)}</p>`;
    const materials = () =>
      related("Clothes", row.cloth.map(part)) +
      related(
        "Accessories",
        row.gear.map(part).filter((p) => p && !isHair(p))
      ) +
      related(
        "Hair and beards",
        row.gear.map(part).filter((p) => p && isHair(p))
      );
    if (row.section === "outfits") {
      const cutRows = row.cuts.map((c) => byId.get("cuts/" + c.cut));
      const sample = cutRows[0]?.examples.find((e) => e.outfit === row.id)?.recipe;
      const converted = fit(row.fitted?.[0]);
      return (
        heading +
        `<div class="compare">${figure(row.photo, "MPFB2 · example")}${figure(row.photo + "-back", "Same recipe · rear")}
      ${converted ? figure(converted.photo, "Fitted · front") + figure(converted.photo + "-back", "Fitted · rear") : ref ? figure(ref.photo, "Starting fit · " + fitName(ref.cut)) : ""}</div>
      ${proofLinks(db.plan.passes[row.pass - 1])}
      ${converted ? `<button class="link" data-section="fabrics" data-mesh="${escape(converted.mesh)}">Compare fabrics and dyes on this cut →</button>` : ""}
      ${related(
        "In-game recipes",
        lists.fits.rows.filter((f) => f.ensemble === row.id)
      )}
      ${related("Signature wearers", row.pins.map((n) => byId.get("notables/" + n.id)))}
      <div class="trail"><h3>${escape(groupInfo?.name || "Needs a family")}</h3>${ref ? mini(ref) : ""}</div>
      <p>${escape(groupInfo?.make)}</p><strong>${escape(row.brief)}</strong>
      ${track(row)}
      <h4>Resident profiles</h4>${profileButtons(row.profiles)}
      <p>${escape(row.tags?.join(" · "))}</p>
      <details><summary>Job and wealth clues</summary>
      <p>The town scores profiles using shared clothing tags and wealth. A shared tag increases the chance of a match. Some jobs explicitly request a profile.</p>
      ${join(
        db.profiles.filter((p) => row.profiles.includes(p.id)),
        (p) => `<h4>${escape(human(p.id))}</h4>
        <p>${escape([...p.wealths, ...p.tags].join(" · "))}</p>
        <ul>${join(p.roles, (r) => `<li>${escape(human(r.role))} · ${escape(r.explicit ? "Explicit preference" : r.shared.join(", "))}</li>`)}</ul>`
      )}
      </details>
      <h4>Colourways</h4>${join(row.colors, (c) => `<p>${swatches(Object.values(c.slots))} &nbsp; ${escape(c.label)}</p>`)}
      ${related("Cut variations", cutRows)}
      ${materials()}
      ${related("Held or unsampled", unique(row.omitted.map((c) => c.texture)).map(part))}
      <details><summary>Original choices and weights</summary><pre>${escape(JSON.stringify({ layers: row.offered, accessories: row.options }, null, 2))}</pre></details>
      ${sample ? recipePanel(sample) : ""}
      <p><code>people/parahuman/overlay/archetypes/${escape(row.archetype)}.json · ${escape(row.id)}</code></p>`
      );
    }
    if (row.section === "fits") {
      const siblings = lists.fits.rows.filter((f) => f.cut === row.cut && f !== row);
      return (
        heading +
        `<div class="compare">${figure(row.photo, "Town model · front")}${figure(row.photo + "-back", "Town model · rear")}</div>
      ${proofLinks(row.service ? db.plan.uniforms : db.plan.passes[outfit(row.ensemble)?.pass - 1])}
      <h3>${escape(row.recipe)}</h3><p>Try this on a service keeper with a town loaded. Use the same keeper in conversation.</p>
      <pre>${escape(command(row))}</pre>
      ${lists.faces ? `<button class="link" data-key="faces/${escape(row.face)}">View ${escape(human(row.face))} in Faces &amp; hair →</button>` : ""}
      <p>Town head &nbsp; <code>${escape(row.town)}</code></p><p>Portrait head &nbsp; <code>${escape(row.portrait)}</code></p>
      <p>Shared clothes &nbsp; <code>${escape(row.mesh)}</code></p>
      <p>Fabric &nbsp; ${escape(row.name)} · ${escape(human(row.dye))} · ${escape(row.fabric ?? "Original paint")}</p>
      ${
        row.kit
          ? `<h4>Worn accessories</h4><p>${escape([row.kit.hat, row.kit.glasses, row.kit.neck, row.kit.carry].filter(Boolean).map(human).join(" · "))}</p>
      <p>Try the same coat without accessories</p><pre>${escape(command({ ...row, recipe: row.recipe.split("/").slice(0, 3).join("/") + "/bare" }))}</pre>`
          : ""
      }
      ${row.service
        ? `<button class="link" data-section="uniforms" data-wearer="${escape(row.face)}">Compare uniforms on ${escape(human(row.face))} →</button>`
        : `<button class="link" data-section="fabrics" data-mesh="${escape(row.mesh)}" data-face="${escape(row.face)}">Compare on ${escape(human(row.face))} →</button>`}
      <details><summary>Material multipliers</summary><pre>${escape(JSON.stringify(row.factors, null, 2))}</pre></details>
      ${row.service && !row.profiles.length
        ? `<h4>${escape(row.service)}</h4><p>By recipe only. No civilian profiles assigned.</p>`
        : `<h4>Eligible profiles</h4>${profileButtons(row.profiles)}`}
      ${related("Original ensemble", [outfit(row.ensemble)])}
      ${related("Other recipes in this fabric", siblings)}
      ${related(
        "Proposed starting point for",
        primary.filter((o) => o.base === row.cut)
      )}`
      );
    }
    if (row.section === "cuts") {
      return (
        heading +
        `<p>${escape(dims(row))}</p><div class="compare">${join(row.examples, (e) => figure(e.photo, title(outfit(e.outfit))))}</div>
      <h4>Shape settings</h4><div class="linkbox">${join(Object.entries(row.dimensions), ([key, value]) => label(key + " " + value))}</div>
      ${related("Shared by", display(row))}${recipePanel(row.examples[0].recipe)}`
      );
    }
    if (row.section === "studies") {
      const matched = Object.entries(db.plan.startingFits)
        .filter(([, v]) => v.study === row.id)
        .map(([k]) => fit(k))
        .filter(Boolean);
      return (
        heading +
        `<div class="compare">${figure(row.photo, "Earlier standalone recipe")}
      ${join(matched, (m) => figure(m.photo, fitName(m.cut)))}</div>
      ${related("Fitted versions", matched)}
      ${groupInfo ? link("outfits", "Explore " + groupInfo.name + " →", row.group) : ""}
      ${materials()}${recipePanel(row.recipe)}<p><code>authoring/assets/characters/${escape(row.id)}/parahuman.json</code></p>`
      );
    }
    return (
      heading +
      `<div class="compare">${photos[row.photo] ? figure(row.photo, row.source ? "Isolated from the sample" : "Preview only", true) : ""}
      ${photos["map-" + row.id] ? figure("map-" + row.id, "Source texture", true) : ""}
      ${row.source ? figure(row.sample, "As worn · " + title(outfit(row.source))) : ""}</div>
    <div class="inline">${label(row.status)}${label(row.slot)}${label(row.tintable ? "Dyeable" : "Fixed finish")}${row.tint ? swatches([row.tint]) : ""}</div>
    ${row.status === "Held back" ? "<p>The game omits ponchos when choosing a cloak. Keep this fabric for the wrap decision.</p>" : ""}
    ${row.status === "Outside ensembles" ? "<p>Available in the overlay but absent from the current ensemble choices.</p>" : ""}
    ${track(row)}
    ${related("Used by", row.used.map(outfit))}
    ${related("Offered but unsampled", row.omitted.map(outfit))}
    ${related(
      "Earlier studies",
      row.related.map((id) => byId.get("studies/" + id))
    )}
    <p><code>people/parahuman/overlay/${row.section === "cloth" ? "garments" : "wardrobe"}/${escape(row.file)}</code></p>`
    );
  }
  function open(row, fromHistory = false) {
    if (!row) return;
    if (opened && !fromHistory) historyStack.push([opened, dialog.scrollTop]);
    opened = row;
    if (!navigating) host.navigate?.("/" + row.key);
    $("previous").style.visibility = historyStack.length ? "visible" : "hidden";
    article.innerHTML = drawDetails(row);
    if (row.section === "faces") portraits.mount(article, row, filters, dressed);
    installPictures(article);
    if (!dialog.open) dialog.showModal();
    dialog.scrollTop = 0;
    if ($("stage")) {
      const update = () => {
        records[row.key] = { stage: $("stage").value, note: $("note").value };
        if (records[row.key].stage === initialStage(row) && !records[row.key].note) delete records[row.key];
        persist();
        $("saveNote").textContent = host.save
          ? "Saving project progress…"
          : local
            ? "Saved in this browser."
            : "Use Progress & export before closing.";
      };
      $("stage").onchange = update;
      $("note").oninput = update;
    }
    if ($("recipe"))
      $("recipe").onclick = () => {
        const data = JSON.parse(article.querySelector("details:last-of-type pre").textContent);
        const name = row.section === "bodies" ? row.id + ".body" : "wardrobe-" + row.number;
        download(name + ".json", JSON.stringify(data, null, 2));
      };
  }
  function download(file, text, type = "application/json") {
    const link = document.createElement("a");
    link.href = URL.createObjectURL(new Blob([text], { type }));
    link.download = file;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 3000);
  }
  function saveList(rows, name) {
    const entries = [
      ["Section", "ID", "Name", "Group", "Progress", "Notes", "Source", "References"],
      ...rows.map((row) => [
        row.section,
        row.id,
        title(row),
        group(row.group)?.name,
        tracked.includes(row) ? stage(row) : "",
        records[row.key]?.note,
        row.file ?? row.mesh ?? row.archetype ?? "",
        display(row)
          .map((o) => o.id)
          .join(" | "),
      ]),
    ];
    const csv = entries
      .map((row) => row.map((cell) => '"' + String(cell ?? "").replaceAll('"', '""') + '"').join(","))
      .join("\r\n");
    download(name + ".csv", csv + "\r\n", "text/csv;charset=utf-8");
  }
  function progressBook() {
    $("previous").style.visibility = "hidden";
    article.innerHTML = `<div class="over">Authoring</div><h2>Progress &amp; export</h2>
    <p>Open an outfit or individual item to set a stage and record the next change or a proof path. Checking one ingredient does not check its whole outfit.</p>
    <div class="rule">${progress()} of ${db.outfits.length} outfits checked. ${Object.keys(records).length} saved entries across all sections.</div>
    <p>Use Checked after testing the fit, painted details, full walk and live portrait, including any named wearer. The catalog does not change the game.</p>
    <h3>Keep a copy</h3><p>${host.save ? "This Hub project shares progress across browsers. Export for a portable copy." : local ? "This browser remembers progress for this file. Export before moving it, sharing it or clearing browser data." : "This browser cannot save locally. Export before closing."}</p>
    <div class="inline"><button class="primary" id="backup">Export progress</button><button id="table">Save progress CSV</button></div>
    <h3>Import a saved copy</h3><p>Import fills empty records only. If you already have notes for an item, it keeps them.</p>
    <input id="restore" type="file" accept=".json"><p id="message" role="status"></p>
    <h3>Current work</h3><div class="inline">${
      join(
        tracked.filter((r) => records[r.key]),
        mini
      ) || "No entries yet."
    }</div>`;
    dialog.showModal();
    installPictures(article);
    $("backup").onclick = () => download("wardrobe-progress.json", JSON.stringify({ records }, null, 2));
    $("table").onclick = () => saveList(tracked, "wardrobe-progress");
    $("restore").onchange = async (e) => {
      const file = e.target.files[0];
      if (!file) return;
      try {
        const incoming = JSON.parse(await file.text()).records;
        let added = 0;
        for (const r of tracked) {
          const v = incoming[r.key];
          if (records[r.key] || !v || !STAGES.includes(v.stage) || typeof v.note !== "string") continue;
          records[r.key] = { stage: v.stage, note: v.note };
          added++;
        }
        persist();
        $("message").textContent =
          `Imported ${added} entries. Existing notes kept. Close to see the updated list.`;
      } catch {
        $("message").textContent = "Choose a progress JSON exported from the wardrobe.";
      }
    };
  }
  $("summary").innerHTML = join(
    [
      [db.outfits.length, "Outfits"],
      [db.cloth.length, "Textures"],
      [db.gear.length, "Wearables"],
      [cutCount, "Fitted cuts"],
    ],
    ([n, name]) => `<div><span class="amount">${n}</span>${name}</div>`
  );
  $("warnings").textContent = db.warnings.join(" · ");
  $("search").oninput = (e) => {
    query = e.target.value.trim();
    paint();
  };
  $("actions").onchange = (e) => {
    if (section === "bodies") {
      const id = e.target.id;
      if (id === "bodyView") bodyView = e.target.value;
      if (id === "bodyMix") bodyMix = e.target.value;
      if (id === "bodyHeight") heightOffset = Number(e.target.value);
      paint();
      $(id).focus();
      return;
    }
    if (e.target.id !== "faceView") return;
    faceView = e.target.value;
    paint();
    $("faceView").focus();
  };
  $("filters").onchange = (e) => {
    filters[e.target.dataset.filter] = e.target.value;
    if (section === "faces" && e.target.dataset.filter === "hat") dressed = !!filters.hat;
    if (["hat", "hairstyle", "whiskers"].includes(e.target.dataset.filter)) faceView = "";
    if (section === "fabrics" && e.target.dataset.filter === "pass")
      host.navigate?.("/fabrics" + (filters.pass ? "/" + filters.pass : ""), { replace: true });
    paint();
  };
  $("clear").onclick = () => {
    selectSection(section);
    host.navigate?.("/" + section, { replace: true });
  };
  $("tracking").onclick = progressBook;
  $("previous").onclick = () => {
    const [row, scroll] = historyStack.pop();
    open(row, true);
    dialog.scrollTop = scroll;
  };
  $("close").onclick = () => dialog.close();
  dialog.onclose = () => {
    historyStack = [];
    if (opened && !navigating)
      host.navigate?.("/" + section + (section === "fabrics" && filters.pass ? "/" + filters.pass : ""), {
        replace: true,
      });
    opened = null;
    paint();
  };
  root.addEventListener("click", (e) => {
    const button = e.target.closest("button");
    if (!button) return;
    const { key, section: dest, group, profile, mesh, face, pass } = button.dataset;
    if (key) return open(byId.get(key));
    if (button.id === "headwear") {
      dressed = !!faceView || !dressed;
      faceView = "";
      paint();
    }
    if (dest || profile) {
      if (dialog.open) dialog.close();
      selectSection(dest ?? "outfits", group);
      host.navigate?.("/" + section + (pass ? "/" + pass : ""));
      if (dest === "fabrics") {
        filters = { mesh, face, pass };
        controlsForSection();
        paint();
      }
      if (button.dataset.wearer) {
        filters.face = button.dataset.wearer;
        controlsForSection();
        paint();
      }
      if (profile) {
        filters.profile = profile;
        controlsForSection();
        paint();
      }
    }
    if (button.id === "rotate") {
      back = !back;
      paint();
    }
    if (button.id === "source") {
      originals = !originals;
      paint();
    }
    if (button.id === "export") saveList(currentRows, "wardrobe-" + section);
    if (button.id === "print") {
      if (host.plan) host.plan();
      else window.buildPaper().then(() => window.print());
    }
  });

  let navigating = false;
  function goTo(path) {
    const key = (path || "/outfits").replace(/^\//, "");
    const nextSection = key.split("/")[0];
    navigating = true;
    historyStack = [];
    if (lists[nextSection] && nextSection !== section) selectSection(nextSection);
    if (nextSection === "fabrics" && key.includes("/")) {
      filters = { pass: key.split("/")[1] };
      controlsForSection();
      paint();
    }
    if (byId.has(key) && nextSection !== "plan") open(byId.get(key), true);
    else if (dialog.open) {
      opened = null;
      dialog.close();
    }
    navigating = false;
  }
  const restore = host.restore;
  selectSection(lists[restore?.section] ? restore.section : "outfits");
  if (restore) {
    ({ filters, originals, back, query, dressed = false, faceView = "" } = restore);
    $("search").value = query;
    controlsForSection();
    paint();
    host.scroller.scrollTop = restore.scroll;
  }
  goTo(host.route);
  return {
    goTo,
    position: () => ({ section, filters, originals, back, query, dressed, faceView, scroll: host.scroller?.scrollTop }),
    paper: {
      db,
      primary,
      groups,
      pic,
      escape,
      join,
      unique,
      fit,
      fitName,
      human,
      stage,
      title,
      installPictures,
    },
  };
}
