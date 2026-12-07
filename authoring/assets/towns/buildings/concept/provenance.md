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
