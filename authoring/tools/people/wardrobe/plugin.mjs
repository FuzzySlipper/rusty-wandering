import { mountWardrobe } from "./view.js";
import { faceBook } from "./faces.js";

// Studio supplies the current project's API and module roots, including worktrees.
const asset = (name) => new URL(name, import.meta.url);
const files = [
  "Wardrobe.html",
  "Conversion.pdf",
  "Outfits.png",
  "Outfits.csv",
  "Pieces.csv",
  "Cuts.csv",
  "Catalog.json",
];
const running = (job) => job.status === "queued" || job.status === "running";

async function load(path, options = {}) {
  const response = await fetch(path, { cache: "no-cache", ...options });
  if (!response.ok) {
    const details = await response.json().catch(() => ({}));
    // A failed read cannot be treated as an empty progress file on a later save.
    throw Object.assign(new Error(details.error || response.statusText), { status: response.status, ...details });
  }
  return response;
}

function progressBook(path, notify) {
  let baseline = {},
    unsaved,
    timer,
    pending = Promise.resolve();
  async function read() {
    try {
      return (await (await load(path)).json()).data?.records ?? {};
    } catch (error) {
      if (error.status === 404) return {};
      throw error;
    }
  }
  // Only change the cards edited here so another author's unrelated notes survive.
  const flush = (next) => {
    pending = pending
      .then(async () => {
        unsaved = null;
        const keys = new Set([...Object.keys(baseline), ...Object.keys(next)]);
        const changed = [...keys].filter((k) => JSON.stringify(baseline[k]) !== JSON.stringify(next[k]));
        if (!changed.length) return;
        const records = await read();
        for (const k of changed) {
          if (next[k]) records[k] = next[k];
          else delete records[k];
        }
        await load(path, {
          method: "PUT",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ records }),
        });
        baseline = next;
        notify("Saved to this project.");
      })
      .catch((e) => {
        // Keep the edits visible and exportable if a rebuild completes during a failed save.
        unsaved = next;
        notify("Project save failed. Export your notes. " + e.message, true);
      });
    return pending;
  };
  let edits;
  return {
    async get() {
      await pending;
      if (unsaved) return structuredClone(unsaved);
      baseline = await read();
      return structuredClone(baseline);
    },
    save(records) {
      edits = structuredClone(records);
      clearTimeout(timer);
      timer = setTimeout(() => {
        flush(edits);
        edits = null;
      }, 450);
    },
    finish() {
      clearTimeout(timer);
      if (edits || unsaved) {
        const snapshot = edits || unsaved;
        edits = null;
        return flush(snapshot);
      }
      return pending;
    },
  };
}

export async function mount(container, ctx) {
  const host = document.createElement("div");
  const root = host.attachShadow({ mode: "open" });
  const $ = (id) => root.getElementById(id);
  const api = ctx.apiBase;
  const dir = api + "/plugin-assets/" + ctx.pluginId + "/";
  const folder = dir + ctx.config.folder + "/";
  const progressPath = api + "/packs?path=" + encodeURIComponent(ctx.config.progress);
  const text = async (file) => (await load(asset(file))).text();
  const [markup, styles, overrides] = await Promise.all(["wardrobe.html", "style.css", "plugin.css"].map(text));
  const template = new DOMParser().parseFromString(markup, "text/html");
  const style = document.createElement("style");
  style.textContent = styles + overrides;
  root.append(style);
  const tools = document.createElement("div");
  tools.className = "jobbar";
  tools.innerHTML = `<div class="commands">
      <select aria-label="Rebuild scope" id="scope">
        <option value="index">Catalog &amp; sheets</option>
        <option value="bodies">Publish bodies to game</option>
        <option value="fitted">Fitted previews</option>
        <option value="all">Every preview</option>
      </select><button class="primary" id="run">Rebuild</button>
      <button id="sync" title="Read the latest catalog and progress from the Hub">Reload</button>
    </div><span role="status" id="notice">Opening catalog…</span><details id="files"><summary>Downloads</summary><div></div></details>`;
  const scroller = document.createElement("div");
  scroller.className = "scroll";
  root.append(tools, scroller);
  container.replaceChildren(host);
  const note = (message, error = false) => {
    $("notice").textContent = message;
    $("notice").title = message;
    $("notice").classList.toggle("failure", error);
  };
  for (const name of files) {
    const a = document.createElement("a");
    a.href = folder + name;
    a.download = name;
    a.textContent = name;
    a.onclick = () => {
      $("files").open = false;
    };
    $("files").querySelector("div").append(a);
  }
  const book = progressBook(progressPath, (message, error) => {
    const status = scroller.querySelector(".catalog")?.shadowRoot?.getElementById("saveNote");
    if (status) status.textContent = message;
    if (error) note(message, true);
  });
  let page,
    disposed = false,
    route = ctx.route,
    timer,
    lastJob;
  const navigate = (value, options) => {
    route = value;
    ctx.navigate(value, options);
  };
  const unsubscribe = ctx.onRouteChange((value) => {
    route = value;
    page?.goTo(value);
  });
  const localKey = "wardrobe." + ctx.projectId;
  async function refresh() {
    const result = await (await load(folder + "Catalog.json")).json();
    const pictures = {};
    const stamp = Date.now();
    for (const id of result.previews ?? [])
      pictures[id] = folder + "photos/" + encodeURIComponent(id) + ".webp?v=" + stamp;
    for (const t of result.cloth)
      pictures["map-" + t.id] = dir + "content/game/people/parahuman/overlay/garments/" + t.file;
    await book.finish();
    const records = await book.get();
    if (disposed) return;
    const restore = page?.position();
    const shell = document.createElement("div");
    shell.className = "catalog";
    const content = shell.attachShadow({ mode: "open" });
    content.append(style.cloneNode(true));
    for (const section of ["header", "main", "dialog"])
      content.append(template.querySelector(section).cloneNode(true));
    scroller.replaceChildren(shell);
    page = mountWardrobe(content, result, pictures, {
      faceBook,
      navigate,
      route,
      restore,
      scroller,
      storageKey: localKey,
      records,
      save: book.save,
      assets: dir + "authoring/assets/",
      plan: () => window.open(folder + "Conversion.pdf", "_blank"),
    });
    note(
      `${new Set(result.fits.map((f) => f.mesh)).size} fitted cuts · ${result.fits.length} fabrics · ${result.outfits.filter((o) => o.fitted?.length).length} linked outfits`
    );
  }
  const busy = (value) => {
    $("run").disabled = value;
    $("scope").disabled = value;
    $("sync").disabled = value;
    tools.classList.toggle("working", value);
  };
  const statusError = (e) => {
    note(e.status === 404 ? "Catalog not found. Rebuild it to begin." : e.message, true);
    busy(false);
  };
  async function follow(id) {
    if (disposed) return;
    busy(true);
    lastJob = id;
    try {
      const { job, logs } = await (await load(api + "/jobs/" + encodeURIComponent(id))).json();
      if (disposed) return;
      const tail = logs?.at(-1),
        line = typeof tail === "string" ? tail : tail?.line;
      if (running(job)) {
        note(line || job.label + " · " + job.status);
        timer = setTimeout(() => follow(id), 1500);
        return;
      }
      lastJob = null;
      if (job.status === "done") {
        await refresh();
        note(job.label + " complete");
      } else note(job.error || line || "Job " + job.status, true);
      busy(false);
    } catch (error) {
      statusError(error);
    }
  }
  async function sync() {
    busy(true);
    try {
      const state = await (await load(api + "/tools")).json();
      const active = state.tools.find((t) => t.lockKey === "wardrobe" && t.busy);
      if (active) {
        if (!page) await refresh().catch(() => {});
        return follow(active.activeJobId);
      }
      if (lastJob) return follow(lastJob);
      await refresh();
      busy(false);
    } catch (error) {
      statusError(error);
    }
  }
  $("sync").onclick = sync;
  $("run").onclick = async () => {
    busy(true);
    note("Submitting to Studio…");
    try {
      const body = await (
        await load(api + "/tools/wardrobe-" + $("scope").value + "/run", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ args: {} }),
        })
      ).json();
      await follow(body.job.id);
    } catch (error) {
      if (error.activeJobId) return follow(error.activeJobId);
      statusError(error);
    }
  };
  await sync();
  return () => {
    disposed = true;
    clearTimeout(timer);
    unsubscribe();
    void book.finish();
    host.remove();
  };
}
