// The same contact sheets feed Studio and the portable wardrobe. Every
// selection names actual meshes, a game recipe, and a set of rendered views.
export function faceBook({ escape, human, pic, join, photos, fitName }) {
  const titles = {
    none: "Clean shaven",
    whiskers: "Sideburns",
    full: "Full beard",
    trim: "Trimmed beard",
    young: "Young adult",
    elder: "Older adult",
    "one-braid": "Single braid",
    "two-braids": "Twin braids",
    "side-parted": "Side part",
    bare: "Uncovered",
    "slouch-felt": "Slouch",
    "stovepipe-hat": "Stovepipe",
    "bowler-felt": "Bowler",
    "wide-brim-preacher": "Wide brim",
    "ladies-riding-hat": "Riding hat",
    "straw-sunhat": "Straw sunhat",
    "knit-watchcap": "Watch cap",
    "fur-cap": "Fur cap",
    "coonskin-cap": "Coonskin cap",
    "mariner-cap": "Mariner’s cap",
    "forage-kepi": "Forage kepi",
    "poke-bonnet": "Poke bonnet",
    "sun-bonnet": "Sunbonnet",
  };
  const label = (key) => escape(titles[key] ?? human(key));
  const choose = (face, state) =>
    face.variants.find(
      (v) => v.hair === state.hair && v.beard === state.beard && (v.hat ?? "bare") === state.hat
    );
  const initial = (face, filters, dressed) => ({
    hair: filters.hairstyle || face.hair[0],
    beard: filters.whiskers || face.beards[0],
    hat: dressed ? filters.hat || face.kit.hat : "bare",
  });
  function card(face, filters, dressed) {
    const v = choose(face, initial(face, filters, dressed));
    const details = [v.hair, face.beards.length > 1 ? v.beard : null, v.hat].filter(Boolean);
    return `<button class="card identity" data-key="${escape(face.key)}">
      <span class="tile">${pic(v.photo, face.name)}</span>
      <span class="cardInfo"><span class="identityName">${escape(face.name)}
        <small>${label(face.age)}</small></span>
        <span class="identityCaption">${details.map(label).join(" · ")}</span>
      </span></button>`;
  }
  const poses = { rest: "Rest", blink: "Blink", open: "Open mouth", round: "Round lips" };
  function details(face) {
    const group = (id, name, choices) =>
      `<fieldset><legend>${name}</legend><div class="choices">${join(
        choices,
        (key) => `<button data-part="${id}" data-choice="${escape(key)}">${poses[key] ?? label(key)}</button>`
      )}</div></fieldset>`;
    return `<div class="faceDetail">
      <div>
        <div id="portrait" class="portrait"></div>
        <div class="turn"><button data-turn="-1" aria-label="Turn left">←</button>
          <input aria-label="Portrait angle" id="angle" type="range" min="0" max="11" step="1" value="0">
          <button data-turn="1" aria-label="Turn right">→</button></div>
        <div class="choices views">${join(
          [
            ["Front", 0],
            ["Profile", 3],
            ["Back", 6],
          ],
          ([title, id]) => `<button data-angle="${id}">${title}</button>`
        )}</div>
      </div>
      <div class="styling">
        <div class="over">${label(face.age)} &nbsp; / &nbsp; ${escape(face.frame)}</div>
        <h2>${escape(face.name)}</h2>
        ${group("hair", "Hair", face.hair)}
        ${face.beards.length > 1 ? group("beard", "Facial hair", face.beards) : ""}
        ${group("hat", "Headwear", ["bare", ...face.hats])}
        <p id="kitText"></p>
        ${group("pose", "Expression · front view", Object.keys(poses))}
        <div class="gameKey"><div class="over">Try in game</div><code id="fitKey"></code>
        <button id="copyFit">Copy command</button></div>
      </div>
    </div>
    <div class="linkbox">
      <button data-section="fits" data-wearer="${escape(face.id)}">All outfits on ${escape(face.name)} →</button>
      <button data-key="fits/${escape(face.id + "/" + face.preview)}">${escape(fitName(face.cut))} recipe →</button>
    </div>`;
  }

  function mount(article, face, filters, dressed) {
    const panel = article.querySelector(".faceDetail");
    const get = (id) => panel.querySelector("#" + id);
    const portrait = get("portrait"),
      slider = get("angle");
    const state = { ...initial(face, filters, dressed), pose: "rest", angle: 0 };
    const pieces = [face.kit.glasses, face.kit.neck, face.kit.carry].filter(Boolean).map(human);
    function draw() {
      const v = choose(face, state);
      const suffix = state.pose !== "rest" ? "-" + state.pose : state.angle ? "-" + state.angle : "";
      const src = photos[v.photo + suffix];
      if (src) {
        const img = portrait.firstElementChild ?? document.createElement("img");
        img.alt = face.name + " · " + state.angle * 30 + "° · " + poses[state.pose];
        img.draggable = false;
        img.src = src;
        if (!img.parentElement) portrait.replaceChildren(img);
      } else portrait.textContent = "Use Rebuild → Fitted previews to render this view.";
      slider.value = state.angle;
      slider.setAttribute("aria-valuetext", state.angle * 30 + " degrees");
      for (const button of panel.querySelectorAll("[data-choice]")) {
        const { part, choice } = button.dataset;
        button.setAttribute("aria-pressed", state[part] === choice);
      }
      for (const button of panel.querySelectorAll("[data-angle]"))
        button.setAttribute("aria-pressed", Number(button.dataset.angle) === state.angle);
      get("kitText").textContent = v.dressed ? [fitName(face.cut), ...pieces].join(" · ") : fitName(face.cut);
      get("fitKey").textContent =
        "craft.people.fit " + v.recipe + (face.gender === "male" ? " butcher" : " inn");
      get("copyFit").textContent = "Copy command";
    }
    function turn(angle) {
      state.angle = ((angle % 12) + 12) % 12;
      state.pose = "rest";
      draw();
    }
    panel.onclick = (e) => {
      const button = e.target.closest("button");
      if (!button) return;
      const { part, choice, angle, turn: step } = button.dataset;
      if (step) return turn(state.angle + Number(step));
      if (angle != null) return turn(Number(angle));
      if (!part) return;
      state[part] = choice;
      if (part === "pose") state.angle = 0;
      draw();
    };
    get("copyFit").onclick = async (e) => {
      const button = e.currentTarget;
      try {
        await navigator.clipboard.writeText(get("fitKey").textContent);
        button.textContent = "Copied";
      } catch {
        window.getSelection().selectAllChildren(get("fitKey"));
        button.textContent = "Selected for copying";
      }
    };
    slider.oninput = () => turn(Number(slider.value));
    let drag;
    portrait.onpointerdown = (e) => {
      drag = { x: e.clientX, angle: state.angle };
      portrait.setPointerCapture(e.pointerId);
    };
    portrait.onpointermove = (e) => {
      if (!drag || !portrait.hasPointerCapture(e.pointerId)) return;
      const next = drag.angle + Math.round(((e.clientX - drag.x) * 9) / portrait.clientWidth);
      if (next !== state.angle) turn(next);
    };
    portrait.onlostpointercapture = () => {
      drag = null;
    };
    draw();
  }
  return { card, details, mount, label };
}
