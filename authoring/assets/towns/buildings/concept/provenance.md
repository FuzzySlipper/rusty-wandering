# Town building concepts (#11468, stage 1)

Concept sheets for the parametric town buildings, for Patch to pick a direction from (thread den-01M9270JZFYWH1DADH6P3Y4BWY). Each `<name>.png` was made by GPT image through `~/.claude/skills/codex-image-gen/scripts/generate.sh` from `spec-<name>.txt` followed by `style.txt`, with these references:

1. The approved ground-sloth sheet, concept C (`creatures/sloth/concept/option-c.png`), for the rendering treatment only.
2. The approved Alder Ferry town reference (den-wiki `sources/wandering-years/style-town-02-rainy-upriver-2026-11-12`), for architectural vocabulary and mood.
3. For `shopfront` only: the Dragon's Dogma 2 weapon-vendor screenshot Patch posted on the thread (board blob 2dfb8261…), for the serving-window layout.

The images live in the asset store (`authoring/tools/assets-sync.sh pull`).

## Style spread (`spread/`)

After Patch found the first sheets too cartoonish beside the wildlife and ruins, one fixed subject was drawn in five treatments. The subject is a 1700–1770 river-town stone house with a counter shop beside it. Each `spread/<style>.png` comes from `spread/subject.txt` followed by `spread/style-<style>.txt`, through the same generator, with these references:

- **wildlife:** the approved mammoth sheet (den-wiki `sources/wandering-years/crew-wildlife-2026-11-12/mammoth`) and the sloth sheet, concept C.
- **ingame:** the in-game sloth herd frame (`.../sloth-herd`).
- **painted:** the approved Paperback Sanctum painted canyon (`sources/wandering-years/style-paperback-sanctum-canyon-painted-2026-11-12`).
- **townref:** Alder Ferry.
- **oldgame:** none.

`spread/contact.png` sets them beside a crop of the first sheet, `b-fieldstone.png`.

## GPU style spread (`gpu/`)

Patch asked for the spread to be redone on a GPU route, which tends to give a better style than GPT. It follows rusty-dagger's people-concept route (`authoring/tools/people/concept/front.py`):

- the GPU lab's ComfyUI;
- `krea2_turbo_fp8_scaled`, with clip `qwen3vl_4b_fp8_scaled` (type krea2) and the `qwen_image_vae`;
- 1216x832, 8 steps, cfg 1, euler/simple.

Six LoRA stacks (`gpu/styles.json`) wrap the same `gpu/subject.txt`, with two seeds each. Every `gpu/<style>-s<seed>.png` keeps the exact graph it was made with beside it, as `.graph.json`. No reference images are used.

`gpu/contact.png` shows the better seed of each style; `gpu/all-seeds.png` shows all twelve.

## Named colours (`colours/`)

Patch asked for an exploration of named colours to sort through, with the counter drawn to the block design.

- **Text-only base:** `colours/base-text.png` is `colours/subject.txt` with the defaults in `colours/swatches.json` and ox-blood red paint. It comes from krea2-style on the GPU lab: asset-pipeline `tools/lora-training/generate.py`, Krea 2 Turbo, with Mark Ferrari's *Living Worlds* "Mirror Lake" (asset-pipeline `training/wandering-livingworlds-r1/refs/MirrorLake.jpg`) as the style reference.
- **The counter needed an edit:** text alone gave the counter a lean-to roof or no cover; those are in `colours/text-only/`. One qwen-edit (Qwen-Image 2.1, with the Dragon's Dogma 2 vendor counter as its second reference) added the top-hinged counter shutter on two poles. The result is `colours/base.png`.
- **The tiles:** every `colours/<group>-<name>-1.png` is `base.png` after one more qwen-edit, using its group's instruction in `swatches.json`. Each image keeps its exact graph as `.graph.json`. `colours/sheet-<group>.png` sets a group side by side.

## Mill (`mill/`, #11487)

Three ways a mill's wheel meets water, for Patch to pick on the thread:
- **A, bank mill** (`spec-a-bank.txt`): an undershot wheel in the river at the quay.
- **B, village mill** (`spec-b-flume.txt`): an overshot wheel on a flume.
- **C, hamlet mill** (`spec-c-race.txt`): a breast-shot wheel on a race.

**How they were made:**
- krea2-style on the GPU lab: asset-pipeline `tools/lora-training/generate.py --model krea2-style --unet krea2_turbo_fp8_scaled.safetensors`, with *Living Worlds* "Mirror Lake" as the style reference.
- 1216x832, seeds 1 and 2.
- Each image keeps its graph as `.graph.json`.

`sheet.png` sets the better seed of each side by side: a-bank-2, b-flume-2 and c-race-2.
