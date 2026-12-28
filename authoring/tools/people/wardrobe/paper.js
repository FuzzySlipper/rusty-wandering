function buildPaper({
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
}) {
  const paper = document.createElement("div");
  document.querySelector("#paper")?.remove();
  paper.id = "paper";
  const gaps = db.profiles.filter((p) => !p.fits.length);
  const named = primary.flatMap((o) => o.pins.map((p) => ({ name: p.name, look: o.name })));
  const pageHead = (i, title) =>
    `<div class="over">Wandering Years &nbsp; / &nbsp; Proposed wardrobe conversion &nbsp; · &nbsp; ${i}</div><h1>${title}</h1>`;
  const figureOnPaper = (id, caption) =>
    `<figure><div class="tile">${pic(id, caption)}</div><figcaption>${escape(caption)}</figcaption></figure>`;
  paper.innerHTML =
    `<section>
    ${pageHead("Overview", "From outfits to reusable fits")}
    <p>${primary.length} MPFB2 outfits in ${db.archetypes.length} archetypes give us ${db.cuts.length} sampled cuts. Keep the recognizable silhouettes and the reasons for wearing them. Use dye, print and wear for variety before adding another cut.</p>
    <div class="lineup">${join(
      db.fits.filter((f) => !f.ensemble),
      (f) => figureOnPaper(fit(f.id)?.photo, fitName(f.id))
    )}</div>
    <h3>Start with the fitted cuts above</h3>
    <p>Use the same frame for compatible faces, hair and clothing. Settle each stack of garments together. Share the finished mesh between the town and the portrait. Let prints cross seams, use Firmer paint and keep Dry brush hair.</p>
    <p>The trial links ${primary.filter((o) => o.fitted.length).length} outfits to their original ensembles and reaches ${db.profiles.length - gaps.length} of ${db.profiles.length} profiles overall. Keep the original outfit where coverage is missing. Protect named looks until individually checked.</p>
    <div class="rule"><strong>Profiles still needing a trial fit</strong><br>${escape(gaps.map((p) => human(p.id)).join(" · "))}</div>
    <h3>Check the named looks separately</h3>
    <div class="named">${join(named, (n) => `<span><b>${escape(n.name)}</b> · ${escape(n.look)}</span>`)}</div>
    <h3>Build order</h3>
    ${join(db.plan.passes, (p, i) => `<div class="pc"><b>${i + 1}. ${escape(p.name)}</b><span>${primary.filter((o) => o.pass === i + 1).length} outfits</span></div>`)}
    <p class="fine">Compare the walk from the front, side and back. Check the same person talking. The following pages show linked fits where available and original MPFB2 examples elsewhere.</p>
    </section>` +
    join(db.plan.passes, (pass, index) => {
      const members = primary.filter((o) => o.pass === index + 1);
      return `<section class="${members.length > 8 ? "dense" : members.length < 7 ? "roomy" : ""}">${pageHead("Pass " + (index + 1), escape(pass.name))}
      <p>${escape(pass.goal)}</p>
      <div class="rule">${members.length} outfits &nbsp; · &nbsp; ${members.filter((r) => stage(r) === "Checked").length} checked &nbsp; · &nbsp; ${escape(unique(members.map((m) => fitName(m.base))).join(" / "))}</div>
      ${join(
        groups.filter((g) => g.pass === index + 1),
        (g) => `<div class="paperGroup"><h3>${escape(g.name)}</h3><p>${escape(g.make)}</p>
      ${join(
        members.filter((o) => o.group === g.id),
        (
          o
        ) => `<div class="entry">${pic(fit(o.fitted[0])?.photo ?? o.photo, title(o))}<span><strong>${escape(title(o))}</strong>
      <small>${escape(fit(o.fitted[0])?.recipe ?? fitName(o.base))}</small><small>${escape(stage(o))}</small></span>
      <div>${escape(o.brief)}${o.pins.length ? `<small>★ ${escape(o.pins.map((p) => p.name).join(", "))}</small>` : ""}</div></div>`
      )}</div>`
      )}
      </section>`;
    });
  document.body.append(paper);
  for (const image of paper.querySelectorAll("img")) image.loading = "eager";
  installPictures(paper);
  return Promise.all([...paper.querySelectorAll("img")].map((i) => i.decode()));
}
