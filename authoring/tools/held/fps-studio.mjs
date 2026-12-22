// Wandering Years — Dedicated FPS Animation Studio Plugin for Asset Studio Hub.
//
// Uses Asset Studio's prefab `ctx.mountMotionWorkspace(container, config)` to provide a
// focused first-person viewmodel & animation workspace pre-wired with:
//   - Our headless 57-joint Parahuman FP arms (`content/game/held/parahuman-traveler.glb`)
//     and full Traveler Parahuman recipe (`authoring/assets/held/parahuman-traveler.json`)
//   - Project FPS context (`authoring/motion/fps-context.json`)
//   - All 58 canonical 19th-century melee weapons, field tools, firearms, off-hand utilities,
//     and fieldcraft items with solved `asset-studio.weapon-rig/1` metadata sidecars
//     (`content/game/held/rigs/<id>.weapon-rig.json`)
//   - Tracked `weaponIk` FPS motion specs & shared ready poses under `authoring/motion/fps/`
//   - Game-matched 70° FOV / 1.66 m eye-height FPS lens

function item(id, label, glbStem, opts) {
  return {
    id,
    label,
    glb: `content/game/held/${glbStem}.glb`,
    weaponRig: `content/game/held/rigs/${glbStem}.weapon-rig.json`,
    muzzleAxis: '+Y',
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

export async function mount(container, ctx) {
  const baseCfg = ctx.config || {};
  const characters = Array.isArray(baseCfg.characters) && baseCfg.characters.length > 0
    ? baseCfg.characters
    : [
        {
          id: 'traveler-fp-arms',
          label: 'Traveler FP Arms (57-joint)',
          glb: 'content/game/held/parahuman-traveler.glb',
          camera: {
            fovDeg: 70,
            eyeAnchorM: [-0.003, 1.66, 0.075],
            fpsOffset: [0, 0, 0],
          },
          default: true,
        },
        {
          id: 'traveler-parahuman',
          label: 'Traveler Full Parahuman',
          recipe: 'authoring/assets/held/parahuman-traveler.json',
          camera: {
            fovDeg: 70,
            eyeAnchorM: [-0.003, 1.66, 0.075],
            fpsOffset: [0, 0, 0],
          },
        },
      ];

  const weapons = Array.isArray(baseCfg.weapons) && baseCfg.weapons.length > 0
    ? baseCfg.weapons
    : [...MELEE_AND_TOOLS, ...FIREARMS, ...OFFHAND_UTILITIES];

  return ctx.mountMotionWorkspace(container, {
    title: 'Wandering Years FPS Studio',
    defaultTab: 'fps',
    viewportMode: 'split',
    fpsContext: 'authoring/motion/fps-context.json',
    camera: {
      fovDeg: 70,
      nearM: 0.05,
      aspect: 16 / 9,
      eyeAnchorM: [-0.003, 1.66, 0.075],
      fpsOffset: [0, 0, 0],
      crosshair: true,
      safeZone: true,
    },
    animations: {
      specDir: 'authoring/motion/fps',
      includeEmbedded: true,
      embeddedPrefix: 'FPS_',
      default: 'FPS_Sword_Idle',
    },
    ...baseCfg,
    characters,
    weapons,
  });
}
