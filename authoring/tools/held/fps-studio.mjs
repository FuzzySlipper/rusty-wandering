// Wandering Years — Dedicated FPS Animation Studio Plugin for Asset Studio Hub.
//
// Uses Asset Studio's prefab `ctx.mountMotionWorkspace(container, config)` to provide a
// focused first-person viewmodel & animation workspace pre-wired with:
//   - Our headless 57-joint Parahuman FP arms (`content/game/held/parahuman-traveler.glb`)
//     and full Traveler Parahuman recipe (`authoring/assets/held/parahuman-traveler.json`)
//   - All canonical 19th-century melee weapons, field tools, firearms, and off-hand utilities
//     (`content/game/held/*.glb`, canonical +Y business end / +Z cutting edge or top)
//   - Tracked FPS motion specs under `authoring/motion/fps/*.motion.json`
//   - Game-matched 70° FOV / 1.55 m eye-height FPS lens

const MELEE_AND_TOOLS = [
  // Blades
  { id: 'blade', label: '1840 Cavalry Sabre', glb: 'content/game/held/cavalry_sabre_1840.glb', muzzleAxis: '+Y', recipe: 'sword', defaultAnimation: 'FPS_Sword_Idle', default: true },
  { id: 'cutlass', label: '1841 Naval Cutlass', glb: 'content/game/held/naval_cutlass_1841.glb', muzzleAxis: '+Y', recipe: 'sword', defaultAnimation: 'FPS_Sword_Idle' },
  { id: 'spadroon', label: "Officer's Spadroon", glb: 'content/game/held/officer_spadroon.glb', muzzleAxis: '+Y', recipe: 'sword', defaultAnimation: 'FPS_Sword_Idle' },
  { id: 'sword_bayonet', label: 'Yataghan Sword Bayonet', glb: 'content/game/held/sword_bayonet.glb', muzzleAxis: '+Y', recipe: 'sword', defaultAnimation: 'FPS_Sword_Idle' },
  { id: 'bowie', label: 'Bowie Knife', glb: 'content/game/held/bowie_knife.glb', muzzleAxis: '+Y', recipe: 'dagger', defaultAnimation: 'FPS_Knife_Idle' },
  { id: 'dirk', label: "Sailor's Dirk", glb: 'content/game/held/sailors_dirk.glb', muzzleAxis: '+Y', recipe: 'dagger', defaultAnimation: 'FPS_Knife_Idle' },

  // Axes & Chopping Tools
  { id: 'hatchet', label: 'Camp Hatchet', glb: 'content/game/held/camp_hatchet.glb', muzzleAxis: '+Y', recipe: 'axe', defaultAnimation: 'FPS_Hatchet_Idle' },
  { id: 'felling_axe', label: 'Felling Axe', glb: 'content/game/held/felling_axe.glb', muzzleAxis: '+Y', recipe: 'axe', defaultAnimation: 'FPS_Hatchet_Idle' },
  { id: 'billhook', label: "Woodsman's Billhook", glb: 'content/game/held/woodsman_billhook.glb', muzzleAxis: '+Y', recipe: 'axe', defaultAnimation: 'FPS_Hatchet_Idle' },
  { id: 'wood_maul', label: 'Splitting Maul', glb: 'content/game/held/wood_maul.glb', muzzleAxis: '+Y', recipe: 'axe', defaultAnimation: 'FPS_Pickaxe_Idle' },

  // Mining, Digging & Trade Tools
  { id: 'pickaxe', label: "Miner's Pickaxe", glb: 'content/game/held/miners_pickaxe.glb', muzzleAxis: '+Y', recipe: 'axe', defaultAnimation: 'FPS_Pickaxe_Idle' },
  { id: 'rock_pick', label: "Geologist's Rock Pick", glb: 'content/game/held/geologists_rock_pick.glb', muzzleAxis: '+Y', recipe: 'axe', defaultAnimation: 'FPS_Hatchet_Idle' },
  { id: 'blacksmith_hammer', label: 'Blacksmith Hammer', glb: 'content/game/held/blacksmith_hammer.glb', muzzleAxis: '+Y', recipe: 'axe', defaultAnimation: 'FPS_Hatchet_Idle' },
  { id: 'handsaw', label: "Carpenter's Handsaw", glb: 'content/game/held/carpenters_handsaw.glb', muzzleAxis: '+Y', recipe: 'sword', defaultAnimation: 'FPS_Hatchet_Idle' },
  { id: 'mattock', label: 'Trench Mattock', glb: 'content/game/held/trench_mattock.glb', muzzleAxis: '+Y', recipe: 'axe', defaultAnimation: 'FPS_Pickaxe_Idle' },
  { id: 'spade', label: 'Trench Spade', glb: 'content/game/held/trench_spade.glb', muzzleAxis: '+Y', recipe: 'staff', defaultAnimation: 'FPS_Pickaxe_Idle' },
  { id: 'crowbar', label: 'Iron Crowbar', glb: 'content/game/held/iron_crowbar.glb', muzzleAxis: '+Y', recipe: 'sword', defaultAnimation: 'FPS_Hatchet_Idle' },

  // Polearms & Expedition Staffs
  { id: 'spear', label: 'Boar Spear', glb: 'content/game/held/boar_spear.glb', muzzleAxis: '+Y', recipe: 'staff', defaultAnimation: 'FPS_Spear_Idle' },
  { id: 'alpenstock', label: 'Alpenstock', glb: 'content/game/held/alpenstock.glb', muzzleAxis: '+Y', recipe: 'staff', defaultAnimation: 'FPS_Spear_Idle' },
  { id: 'harbour_gaff', label: 'Harbour Gaff', glb: 'content/game/held/harbour_gaff.glb', muzzleAxis: '+Y', recipe: 'staff', defaultAnimation: 'FPS_Spear_Idle' },
];

const FIREARMS = [
  { id: 'flintlock_pistol', label: 'Flintlock Pistol', glb: 'content/game/held/flintlock_pistol.glb', muzzleAxis: '+Y', recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' },
  { id: 'percussion_pistol', label: 'Percussion Pistol', glb: 'content/game/held/percussion_pistol.glb', muzzleAxis: '+Y', recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' },
  { id: 'dueling_pistol', label: 'Dueling Pistol', glb: 'content/game/held/dueling_pistol.glb', muzzleAxis: '+Y', recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' },
  { id: 'percussion_revolver', label: '1851 Navy Revolver', glb: 'content/game/held/percussion_revolver.glb', muzzleAxis: '+Y', recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' },
  { id: 'dragoon_revolver', label: '1848 Dragoon Revolver', glb: 'content/game/held/dragoon_revolver.glb', muzzleAxis: '+Y', recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' },
  { id: 'pepperbox_revolver', label: 'Pepperbox Revolver', glb: 'content/game/held/pepperbox_revolver.glb', muzzleAxis: '+Y', recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' },
  { id: 'pocket_derringer', label: 'Pocket Derringer', glb: 'content/game/held/pocket_derringer.glb', muzzleAxis: '+Y', recipe: 'pistol', defaultAnimation: 'FPS_Pistol_Idle' },
  { id: 'flintlock_musket', label: 'Flintlock Musket', glb: 'content/game/held/flintlock_musket.glb', muzzleAxis: '+Y', recipe: 'longarm', defaultAnimation: 'FPS_Rifle_Idle' },
  { id: 'rifled_musket', label: 'Rifled Musket', glb: 'content/game/held/rifled_musket.glb', muzzleAxis: '+Y', recipe: 'longarm', defaultAnimation: 'FPS_Rifle_Idle' },
  { id: 'military_rifle', label: 'Military Rifle', glb: 'content/game/held/military_rifle.glb', muzzleAxis: '+Y', recipe: 'rifle', defaultAnimation: 'FPS_Rifle_Idle' },
  { id: 'percussion_rifle', label: 'Percussion Rifle', glb: 'content/game/held/percussion_rifle.glb', muzzleAxis: '+Y', recipe: 'rifle', defaultAnimation: 'FPS_Rifle_Idle' },
  { id: 'kentucky_rifle', label: 'Kentucky Long Rifle', glb: 'content/game/held/kentucky_rifle.glb', muzzleAxis: '+Y', recipe: 'longarm', defaultAnimation: 'FPS_Rifle_Idle' },
  { id: 'cavalry_carbine', label: 'Cavalry Carbine', glb: 'content/game/held/cavalry_carbine.glb', muzzleAxis: '+Y', recipe: 'rifle', defaultAnimation: 'FPS_Rifle_Idle' },
  { id: 'breech_carbine', label: 'Breech Carbine', glb: 'content/game/held/breech_carbine.glb', muzzleAxis: '+Y', recipe: 'rifle', defaultAnimation: 'FPS_Rifle_Idle' },
  { id: 'revolving_rifle', label: 'Revolving Rifle', glb: 'content/game/held/revolving_rifle.glb', muzzleAxis: '+Y', recipe: 'rifle', defaultAnimation: 'FPS_Rifle_Idle' },
  { id: 'double_barrel_fowler', label: 'Double-Barrel Fowler', glb: 'content/game/held/double_barrel_fowler.glb', muzzleAxis: '+Y', recipe: 'longarm', defaultAnimation: 'FPS_Rifle_Idle' },
  { id: 'coach_gun', label: 'Coach Gun', glb: 'content/game/held/coach_gun.glb', muzzleAxis: '+Y', recipe: 'longarm', defaultAnimation: 'FPS_Rifle_Idle' },
  { id: 'brass_blunderbuss', label: 'Brass Blunderbuss', glb: 'content/game/held/brass_blunderbuss.glb', muzzleAxis: '+Y', recipe: 'longarm', defaultAnimation: 'FPS_Rifle_Idle' },
];

const OFFHAND_UTILITIES = [
  { id: 'lantern', label: 'Bullseye Lantern (Off)', glb: 'content/game/held/bullseye_lantern.glb', side: 'L', muzzleAxis: '+Z', recipe: 'torch' },
  { id: 'pitch_torch', label: 'Pitch Torch (Off)', glb: 'content/game/held/pitch_torch.glb', side: 'L', muzzleAxis: '+Y', recipe: 'torch' },
  { id: 'spyglass', label: 'Brass Spyglass (Off)', glb: 'content/game/held/brass_spyglass.glb', side: 'L', muzzleAxis: '+Y', recipe: 'torch' },
  { id: 'compass', label: 'Pocket Compass (Off)', glb: 'content/game/held/pocket_compass.glb', side: 'L', muzzleAxis: '+Z', recipe: 'relaxed' },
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
            eyeHeightM: 1.66,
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
            eyeHeightM: 1.66,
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
    camera: {
      fovDeg: 70,
      nearM: 0.05,
      aspect: 16 / 9,
      eyeHeightM: 1.66,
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
