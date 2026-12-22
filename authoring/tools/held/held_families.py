"""Which held weapons share a family of first-person arm clips. The first of each plays the plain clips; every other
weapon has its own copies, `<clip>@<weapon>`. FirstPersonHeldView.ProfileForWeapon makes the same grouping."""

FAMILIES: dict[str, list[str]] = {
    "sword": ["cavalry_sabre_1840", "naval_cutlass_1841", "officer_spadroon", "sword_bayonet"],
    "knife": ["bowie_knife", "sailors_dirk"],
    "hatchet": ["camp_hatchet", "woodsman_billhook", "geologists_rock_pick", "blacksmith_hammer",
                "carpenters_handsaw", "iron_crowbar"],
    "heavy_tool": ["miners_pickaxe", "felling_axe", "trench_mattock", "trench_spade", "wood_maul"],
    "spear": ["boar_spear", "alpenstock", "harbour_gaff"],
    "pistol": ["flintlock_pistol", "percussion_pistol", "dueling_pistol", "percussion_revolver",
               "dragoon_revolver", "pepperbox_revolver", "pocket_derringer"],
}
# The long guns share one solved grip, so they share its clips, but each has its own aimed ones, which put its front
# sight on the view's centre. The Dragoon with its shoulder stock plays its own
# copies of them.
LONG_GUNS = ["flintlock_musket", "rifled_musket", "double_barrel_fowler", "coach_gun", "brass_blunderbuss",
             "military_rifle", "percussion_rifle", "kentucky_rifle", "cavalry_carbine", "breech_carbine",
             "revolving_rifle"]
STOCKED = "dragoon_revolver"
STOCKED_CLIPS = ("FPS_Rifle_Idle", "FPS_Rifle_Fire", "FPS_Rifle_Ads", "FPS_Rifle_Ads_Fire", "FPS_Firearm_Equip")
