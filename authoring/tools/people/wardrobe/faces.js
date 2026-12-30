// The same contact sheets feed Studio and the portable wardrobe. Every
// selection names actual meshes, a game recipe, and a set of rendered views.
export function faceBook({ escape, human, pic, join, photos, fitName, download, eyeColours = {} }) {
  const titles = {
    none: "Clean shaven",
    whiskers: "Sideburns",
    full: "Full beard",
    long: "Long beard",
    bushy: "Bushy beard",
    shadow: "Shaving shadow",
    stubble: "Short stubble",
    trim: "Trimmed beard",
    "chin-curtain": "Chin curtain",
    "mutton-chops": "Mutton chops",
    "van-dyke": "Van Dyke",
    swept: "Swept moustache",
    young: "Young adult",
    elder: "Older adult",
    "one-braid": "Single braid",
    "two-braids": "Twin braids",
    "high-bun": "High bun",
    chignon: "Rolled chignon",
    "crown-braid": "Crown braid",
    "braided-bun": "Braided knot",
    "looped-braids": "Pinned loops",
    "soft-waves": "Shoulder waves",
    "long-waves": "Long waves",
    "short-curls": "Short curls",
    ringlets: "Ringlets",
    "side-parted": "Side part",
    "combed-back": "Brushed back",
    waves: "Loose waves",
    receding: "Receding temples",
    thinning: "Thinning crown",
    balding: "Balding",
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
  function card(face, filters, dressed, study) {
    const v = choose(face, initial(face, filters, dressed));
    const details = study
      ? [escape(face.baseFace) + " base", study === "skin" && escape(face.skinTone ?? "")].filter(Boolean)
      : [v.hair, face.beards.length > 1 ? v.beard : null, v.hat].filter(Boolean).map(label);
    const photo = study ? `study-${face.id}-${study}` : v.photo;
    return `<button class="card identity" data-key="${escape(face.key)}">
      <span class="tile">${pic(photo, face.name)}</span>
      <span class="cardInfo"><span class="identityName">${escape(face.name)}
        <small>${label(face.age)}</small></span>
        <span class="identityCaption">${details.join(" · ")}</span>
      </span></button>`;
  }
  const poses = { rest: "Rest", blink: "Blink", open: "Open mouth", round: "Round lips" };
  function recipe(face) {
    if (!face.study) return "";
    const { character, outfit } = face.study;
    const changed = Object.entries(character.recipe).filter(
      ([key, value]) => value && !character.automatic.includes(key)
    );
    const amounts = (rows) => join(rows, ([key, value]) => {
      const name = human(key.replace(/[A-Z]/g, (c) => " " + c.toLowerCase()));
      return `<div><dt>${escape(name)}</dt><dd>${escape(value)}</dd></div>`;
    });
    const units = ([key, value]) => {
      if (key === "drape") return [key, Math.round(value * 100) + "%"];
      if (["eyeTilt", "earFlare", "tipAngle"].includes(key)) return [key, value + "°"];
      if (["eyeSize", "earSize", "upperLip", "lowerLip"].includes(key)) return [key, value + "%"];
      const pad = ["malar", "buccal", "jowl", "temple", "underEye", "browPad", "masseter", "submental", "neckPad"];
      return [key, value + (pad.includes(key) ? " mL" : " mm")];
    };
    const dials = Object.entries(outfit.paint?.dials ?? {}).filter(([k]) =>
      ["age", "flush", "freckles", "brows", "stubble", "contrast"].includes(k)
    );
    return `<details class="faceRecipe">
      <summary>Face recipe · ${escape(face.baseFace)} base</summary>
      <div class="faceStudies">${join(["sculpt", "profile", "skin"], (key) => pic(`study-${face.id}-${key}`, key))}</div>
      <h4>Shape adjustments</h4><dl>${amounts(changed.map(units))}</dl>
      <h4>Skin paint · ${escape(face.skinTone)}</h4><dl>${amounts(dials)}</dl>
      <div class="choices"><button data-recipe="character">Save Studio character</button>
      <button data-recipe="outfit">Save source outfit &amp; paint</button></div>
    </details>`;
  }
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
        <div class="eyeStudy">
          <label>Eye colour
            <select id="eyeColour"><option value="">Resident’s own</option>${join(
              Object.keys(eyeColours), (key) => `<option value="${escape(key)}">${label(key)}</option>`
            )}</select>
          </label>
          <div id="eyeSample"></div>
        </div>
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
    ${recipe(face)}
    <div class="linkbox">
      <button data-section="fits" data-wearer="${escape(face.id)}">All outfits on ${escape(face.name)} →</button>
      <button data-key="fits/${escape(face.id + "/" + face.preview)}">${escape(fitName(face.cut))} recipe →</button>
    </div>`;
  }

  function mount(article, face, filters, dressed) {
    for (const button of article.querySelectorAll("[data-recipe]")) {
      const key = button.dataset.recipe;
      button.onclick = () => download(`${face.id}.${key}.json`, JSON.stringify(face.study[key], null, 2));
    }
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
      const eyes = get("eyeColour").value;
      const sample = photos[`iris-${face.id}-${eyes}`];
      get("eyeSample").innerHTML = !eyes
        ? "Choose a colour to see it close up and try it in game. The turntable keeps its reference eyes."
        : sample
          ? `<img src="${sample}" alt="${label(eyes)} eyes on ${escape(face.name)}">`
          : "Rebuild fitted previews to see the close-up.";
      get("fitKey").textContent =
        "craft.people.fit " + v.recipe + (eyes ? "@" + eyes : "") + (face.gender === "male" ? " butcher" : " inn");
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
    get("eyeColour").onchange = draw;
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
