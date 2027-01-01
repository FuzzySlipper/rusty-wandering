// Wandering Years: the first-person tab in Asset Studio. It shows the Traveler's own arms as the game draws them, with every held
// item in the hold of its weapon rig, and edits the weapon keys of the clips they play. Save runs
// `authoring/tools/held/fps_clips.py save`, which writes the spec and bakes the arms the game loads.

const SPECS = 'authoring/motion/fps';
const RIGS = 'content/game/held/rigs';
// The Traveler's wrist range is the game's own.
const ARMS_RIG = 'content/game/held/parahuman-traveler.rig.json';
// Bare hands are moved by a grip across the right knuckles.
const FISTS = { id: 'fists', label: 'Bare fists', glb: null, defaultAnimation: 'FPS_Fists_Idle' };

function item(id, label, glbStem, opts) {
  return {
    id,
    label,
    glb: `content/game/held/${glbStem}.glb`,
    weaponRig: `content/game/held/rigs/${glbStem}.weapon-rig.json`,
    muzzleAxis: '+Y',
    // The hold is the game's own, so nothing is fitted again.
    autoGrip: false,
    ...opts,
  };
}

const MELEE_AND_TOOLS = [
  // Blades
  item('blade', '1840 Cavalry Sabre', 'cavalry_sabre_1840', { recipe: 'sword', defaultAnimation: 'FPS_Sword_Idle', default: true }),
  item('cutlass', '1841 Naval Cutlass', 'naval_cutlass_1841', { recipe: 'sword', defaultAnimation: 'FPS_Sword_Idle' }),
  item('spadroon', "Officer's Spadroon", 'officer_spadroon', { recipe: 'sword', defaultAnimation: 'FPS_Sword_Idle' }),
  item('sword_bayonet', 'Yataghan Sword Bayonet', 'sword_bayonet', { recipe: 'sword', defaultAnimation: 'FPS_Sword_Idle' }),
  item('bowie', 'Bowie Knife', 'bowie_knife', { recipe: 'dagger', defaultAnimation: 'FPS_Knife_Idle' }),
  item('dirk', "Sailor's Dirk", 'sailors_dirk', { recipe: 'dagger', defaultAnimation: 'FPS_Knife_Idle' }),

  // Axes & Chopping Tools
  item('hatchet', 'Camp Hatchet', 'camp_hatchet', { recipe: 'axe', defaultAnimation: 'FPS_Hatchet_Idle' }),
  item('felling_axe', 'Felling Axe (2H)', 'felling_axe', { recipe: 'axe', defaultAnimation: 'FPS_Pickaxe_Idle' }),
  item('billhook', "Woodsman's Billhook", 'woodsman_billhook', { recipe: 'axe', defaultAnimation: 'FPS_Hatchet_Idle' }),
  item('wood_maul', 'Splitting Maul (2H)', 'wood_maul', { recipe: 'axe', defaultAnimation: 'FPS_Pickaxe_Idle' }),

  // Mining, Digging & Trade Tools
  item('pickaxe', "Miner's Pickaxe (2H)", 'miners_pickaxe', { recipe: 'axe', defaultAnimation: 'FPS_Pickaxe_Idle' }),
  item('rock_pick', "Geologist's Rock Pick", 'geologists_rock_pick', { recipe: 'axe', defaultAnimation: 'FPS_Hatchet_Idle' }),
  item('blacksmith_hammer', 'Blacksmith Hammer', 'blacksmith_hammer', { recipe: 'axe', defaultAnimation: 'FPS_Hatchet_Idle' }),
  item('handsaw', "Carpenter's Handsaw", 'carpenters_handsaw', { recipe: 'sword', defaultAnimation: 'FPS_Hatchet_Idle' }),
  item('mattock', 'Trench Mattock (2H)', 'trench_mattock', { recipe: 'axe', defaultAnimation: 'FPS_Pickaxe_Idle' }),
  item('spade', 'Trench Spade (2H)', 'trench_spade', { recipe: 'staff', defaultAnimation: 'FPS_Pickaxe_Idle' }),
  item('crowbar', 'Iron Crowbar', 'iron_crowbar', { recipe: 'sword', defaultAnimation: 'FPS_Hatchet_Idle' }),

  // Polearms & Expedition Staffs
  item('spear', 'Boar Spear (2H)', 'boar_spear', { recipe: 'staff', defaultAnimation: 'FPS_Spear_Idle' }),
  item('alpenstock', 'Alpenstock (2H)', 'alpenstock', { recipe: 'staff', defaultAnimation: 'FPS_Spear_Idle' }),
  item('harbour_gaff', 'Harbour Gaff (2H)', 'harbour_gaff', { recipe: 'staff', defaultAnimation: 'FPS_Spear_Idle' }),
];

const FIREARMS = [
  item('flintlock_pistol', 'Flintlock Pistol', 'flintlock_pistol', { recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' }),
  item('percussion_pistol', 'Percussion Pistol', 'percussion_pistol', { recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' }),
  item('dueling_pistol', 'Dueling Pistol', 'dueling_pistol', { recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' }),
  item('percussion_revolver', '1851 Navy Revolver', 'percussion_revolver', { recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' }),
  item('dragoon_revolver', '1848 Dragoon Revolver', 'dragoon_revolver', { recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' }),
  item('pepperbox_revolver', 'Pepperbox Revolver', 'pepperbox_revolver', { recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' }),
  item('pocket_derringer', 'Pocket Derringer', 'pocket_derringer', { recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' }),
  item('flintlock_musket', 'Flintlock Musket', 'flintlock_musket', { recipe: 'longarm', defaultAnimation: 'FPS_Rifle_Idle' }),
  item('rifled_musket', 'Rifled Musket', 'rifled_musket', { recipe: 'longarm', defaultAnimation: 'FPS_Rifle_Idle' }),
  item('military_rifle', 'Military Rifle', 'military_rifle', { recipe: 'rifle', defaultAnimation: 'FPS_Rifle_Idle' }),
  item('percussion_rifle', 'Percussion Rifle', 'percussion_rifle', { recipe: 'rifle', defaultAnimation: 'FPS_Rifle_Idle' }),
  item('kentucky_rifle', 'Kentucky Long Rifle', 'kentucky_rifle', { recipe: 'longarm', defaultAnimation: 'FPS_Rifle_Idle' }),
  item('cavalry_carbine', 'Cavalry Carbine', 'cavalry_carbine', { recipe: 'rifle', defaultAnimation: 'FPS_Rifle_Idle' }),
  item('breech_carbine', 'Breech Carbine', 'breech_carbine', { recipe: 'rifle', defaultAnimation: 'FPS_Rifle_Idle' }),
  item('revolving_rifle', 'Revolving Rifle', 'revolving_rifle', { recipe: 'rifle', defaultAnimation: 'FPS_Rifle_Idle' }),
  item('double_barrel_fowler', 'Double-Barrel Fowler', 'double_barrel_fowler', { recipe: 'longarm', defaultAnimation: 'FPS_Rifle_Idle' }),
  item('coach_gun', 'Coach Gun', 'coach_gun', { recipe: 'longarm', defaultAnimation: 'FPS_Rifle_Idle' }),
  item('brass_blunderbuss', 'Brass Blunderbuss', 'brass_blunderbuss', { recipe: 'longarm', defaultAnimation: 'FPS_Rifle_Idle' }),
];

const OFFHAND_UTILITIES = [
  item('lantern', 'Bullseye Lantern (Off)', 'bullseye_lantern', { side: 'L', recipe: 'torch' }),
  item('pitch_torch', 'Pitch Torch (Off)', 'pitch_torch', { side: 'L', recipe: 'torch' }),
  item('spyglass', 'Brass Spyglass (Off)', 'brass_spyglass', { side: 'L', recipe: 'torch' }),
  item('compass', 'Pocket Compass (Off)', 'pocket_compass', { side: 'L', recipe: 'relaxed' }),
  item('powder_horn', 'Powder Horn (Off)', 'powder_horn', { side: 'L', recipe: 'relaxed' }),
  item('powder_flask', 'Powder Flask (Off)', 'powder_flask', { side: 'L', recipe: 'relaxed' }),
  item('cartridge_box', 'Cartridge Box (Off)', 'cartridge_box', { side: 'L', recipe: 'relaxed' }),
  item('cap_pouch', 'Cap Pouch (Off)', 'cap_pouch', { side: 'L', recipe: 'relaxed' }),
  item('bullet_mold', 'Bullet Mold (Off)', 'bullet_mold', { side: 'L', recipe: 'relaxed' }),
  item('brass_oil_flask', 'Brass Oil Flask (Off)', 'brass_oil_flask', { side: 'L', recipe: 'relaxed' }),
  item('tin_canteen', 'Tin Canteen (Off)', 'tin_canteen', { side: 'L', recipe: 'relaxed' }),
  item('fishing_creel', 'Fishing Creel (Off)', 'fishing_creel', { side: 'L', recipe: 'relaxed' }),
  item('tinderbox', 'Tinderbox (Off)', 'tinderbox', { side: 'L', recipe: 'relaxed' }),
  item('map_case', 'Map Case (Off)', 'map_case', { side: 'L', recipe: 'torch' }),
  item('pocket_watch', 'Pocket Watch (Off)', 'pocket_watch', { side: 'L', recipe: 'relaxed' }),
  item('tin_coffee_pot', 'Tin Coffee Pot (Off)', 'tin_coffee_pot', { side: 'L', recipe: 'relaxed' }),
  item('ration_pack', 'Ration Pack (Off)', 'ration_pack', { side: 'L', recipe: 'relaxed' }),
  item('medical_roll', 'Medical Roll (Off)', 'medical_roll', { side: 'L', recipe: 'relaxed' }),
  item('apothecary_bottle', 'Apothecary Bottle (Off)', 'apothecary_bottle', { side: 'L', recipe: 'torch' }),
  item('straight_razor', 'Straight Razor (Off)', 'straight_razor', { side: 'L', recipe: 'dagger' }),
];

const stem = (weapon) => weapon.glb?.split('/').pop().replace('.glb', '');

export async function mount(container, ctx) {
  const file = async (path) => {
    const got = await fetch(`${ctx.apiBase}/plugin-assets/${encodeURIComponent(ctx.pluginId)}/${path}`, { cache: 'no-store' });
    if (!got.ok) throw new Error(`HTTP ${got.status} reading ${path}`);
    return got.text();
  };
  const ask = async (path, body) => {
    const got = await fetch(`${ctx.apiBase}/${path}`, body && { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    const said = await got.json().catch(() => ({}));
    if (!got.ok) throw new Error(said.error ?? `HTTP ${got.status}`);
    return said;
  };

  const weapons = [...MELEE_AND_TOOLS, ...FIREARMS, FISTS, ...OFFHAND_UTILITIES];
  const { wrist } = JSON.parse(await file(ARMS_RIG));
  const files = (await ask(`motions?dir=${encodeURIComponent(SPECS)}`)).motions.map((m) => m.id);
  const specs = await Promise.all(files.map(async (id) => ({ path: `${SPECS}/${id}.motion.json`, spec: JSON.parse(await file(`${SPECS}/${id}.motion.json`)) })));
  const pathOf = new Map(specs.map(({ path, spec }) => [spec.name, path]));
  const family = (clip) => clip.split('@')[0];

  // A weapon plays its own copy of a clip, `<clip>@<weapon>`, or else the plain one. Names the arms do not have are never listed.
  const items = specs.flatMap(({ spec }) => {
    const rig = (weapon) => (weapon === 'right_fist' ? `${SPECS}/source` : RIGS) + `/${weapon}.weapon-rig.json`;
    const entry = (name, weapon, ids) => ({ id: name, kind: 'embedded', clipName: name, weaponId: ids[0], sharedWith: ids, edit: { weaponRig: rig(weapon), wrist } });
    const made = weapons.find((w) => stem(w) === spec.weapon) ?? FISTS;
    const plays = made.defaultAnimation === 'FPS_Rifle_Idle' ? FIREARMS.filter((w) => w.defaultAnimation === made.defaultAnimation) : [made];
    return [entry(spec.name, spec.weapon, [made.id, ...plays.map((w) => w.id)]),
      ...weapons.filter((w) => w.glb).map((w) => entry(`${spec.name}@${stem(w)}`, stem(w), [w.id]))];
  });

  /** What each open clip's file said, to notice when somebody else changes it. */
  const opened = new Map();
  const clipSpecs = {
    async open({ id }) {
      const text = await file(pathOf.get(family(id)));
      opened.set(id, text);
      return JSON.parse(text);
    },
    async save({ id }, spec) {
      const clip = family(id);
      if ((await file(pathOf.get(clip))) !== opened.get(id)) throw new Error(`the spec of ${clip} has changed on disk since you opened it. Reload the page to start from it.`);
      let { job } = await ask('tools/fps-clip-save/run', { args: { clip, spec: JSON.stringify(spec) } });
      while (job.status === 'queued' || job.status === 'running') {
        await new Promise((r) => setTimeout(r, 400));
        ({ job } = await ask(`jobs/${job.id}`));
      }
      if (job.status !== 'done') throw new Error(job.error || job.status);
      opened.set(id, await file(pathOf.get(clip)));
    },
  };
  const camera = { fovDeg: 70, nearM: 0.05, aspect: 16 / 9, eyeAnchorM: [0, 0, 0], fpsOffset: [0, 0, 0], crosshair: true, safeZone: true };
  return ctx.mountMotionWorkspace(container, {
    title: 'Wandering Years FPS Studio',
    defaultTab: 'fps',
    viewportMode: 'split',
    ...ctx.config,
    fpsContext: 'authoring/motion/fps-context.json',
    camera,
    characters: [{ id: 'traveler-fp-arms', label: 'Traveler', glb: 'content/game/held/parahuman-traveler.glb', camera, default: true }],
    weapons,
    animations: { includeEmbedded: true, embeddedPrefix: 'FPS_', default: 'FPS_Sword_Idle@cavalry_sabre_1840', items, clipSpecs },
  });
}
