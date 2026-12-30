# People

## Wardrobe browser

Open [People → Wardrobe](https://asset-studio.dragonden.stream/?p=rusty-wandering&tab=plugin%3Awardrobe)
in the Wandering project in Asset Studio. **Show originals** switches the outfit grid back to the
MPFB2 references. Open a card to compare both sides, see the corresponding fitted recipes and
follow the links to in-game captures for that pass. Copy the browser URL to share the card.
In **Fabrics & dyes** a panel keeps one mesh, fabric and wearer fixed. The **Shared cut**
filter shows prints that use the same geometry. **Wearer** switches the face. Pick a dye for
the full three-part recipe. The conversion plan links to each pass at `/fabrics/<pass>`.

The **Rebuild** menu runs project tools registered in `asset-studio.json`. All three resample the
resident recipes and share one job lock. **Catalog & sheets** reuses the photographs. **Fitted
previews** also renders the fitted parts and dyes. **Every preview** additionally assembles and
photographs the original outfits, studies and material samples. Reopening the tab follows a running
job. **Reload** rereads the published files. These operations leave the game assets alone.

The Hub supplies `ASSET_STUDIO_ROOT`. The jobs look for Three.js in Studio's Parahuman package,
the Parahuman release CLI in a sibling checkout or on PATH, and Playwright via its Python or
Node installation. To use other paths set `WARDROBE_THREE`, `PARAHUMAN_CLI`,
`WARDROBE_PLAYWRIGHT` (JS entry file) or `WARDROBE_CHROME` in the Hub environment.

From the repository root, run `pnpm wardrobe` with Node 24 and the installed game development
pair. Open `authoring/assets/parahuman-work/wardrobe-index/Wardrobe.html` directly in a browser.
The page works offline. The same folder contains `Outfits.csv`, `Pieces.csv`, `Cuts.csv` and
`Catalog.json`. Restore saved photographs and the earlier character recipes with
`authoring/tools/assets-sync.sh pull` on a new checkout.

The People diagnostic runs the game's recipe builder on a fixed adult mannequin with 256 seeds
per ensemble. The cut list groups observed results by gender, top, neckline, sleeve, hem, bottom,
outer layer, belt, fit and fullness. It measures the sample, so a rare alternate can be absent.
Open an outfit for its full authored choices. Separate earlier studies and display-only wrap
previews do not enter the counts. Job tags are scoring clues. A named wearer's outfit comes from
`people/notables.json`.

`wardrobe/plan.json` supplies the proposed groupings. Each outfit ID maps to its short name,
distinguishing details and an optional starting cut overriding the family default. The starting
cut is a tailoring reference. Optional pass `proofs` pair link text with a path under
`authoring/assets/`. The Hub stores notes and stages in the checkout's
`.asset-studio/wardrobe-progress.json` through the project packs API. The offline page keeps its
own browser copy. Use **Progress & export** to move notes between them. Import fills empty records.
**Save list** writes the filtered table. The exported PDF uses the catalog defaults. Printing
from the offline copy includes its local stages.

Normal builds reuse the photographs. After changing a cut, asset, dye or example selection, run
the full rebuild with the Parahuman release CLI, the Three.js package from Studio, and Playwright
with its installed Chromium. Supply the package paths on the machine doing the render.

```sh
pnpm wardrobe --render --print \
  --cli /path/to/rusty-parahuman/target/release/parahuman \
  --three /path/to/asset-studio/packages/parahuman/node_modules/three \
  --driver /path/to/playwright/index.mjs
```

`--fitted` in place of `--render` skips the original meshes and needs no CLI.
`--print` can run alone with the driver to refresh the PNG overview and PDF. `--chrome` selects
a local browser executable. `--out` selects a different output folder. The native CLI assembles
MPFB2 samples at medium detail. The fitted photographs use the town head and outfit with their
recipe dyes. Both use an idle pose under inspection lights. Check the walk and dialogue in game
before marking a conversion checked.

## Fitted wardrobe

Restore the authoring sources with `authoring/tools/assets-sync.sh pull`. Use Node 24, ffmpeg and ffprobe
with an Asset Studio checkout whose Parahuman dependencies are installed. From the Wandering root run

```sh
node authoring/tools/people/fitted.mjs /absolute/path/to/asset-studio \
  authoring/assets/parahuman-work/metahuman-tailoring/fitted-eight/prepared \
  content/game/people/fitted
```

The input `frame.json` names a set of painted Studio MetaHuman fits sharing one frame, UV layout and
motion pack. The collar reference is the fit with the most exposed throat. Keep the vertex order of
the uncompressed Studio body. Supply a face ID to make the town and portrait heads, a cut ID to
make a clothing set, or both. The head includes the eyes, mouth and brows. Hair and facial hair
are separate skinned pieces. The clothing carries the skin exposed by that cut, including hands
and forearms. The skin material takes a linear multiplier from the selected face.

### Publishing bodies

Use **Wardrobe → Bodies** (`/bodies`) to compare the same clothes at a
common scale. Switch to the mannequin for the underlying shape. Open a
card to inspect the six native views or download its Body Library entry.
The height control scales the card preview only. The project root's
`parahuman-bodies.json` owns the approved custom bodies. Save changes in
Studio's **Body Library** and keep each fit on its specified medium frame.

After saving changes in **Body Library**, select **Wardrobe → Publish bodies
to game → Rebuild**. This also refreshes the six views per build. For a
game-only build run `python3 authoring/tools/people/publish_bodies.py /absolute/asset-studio`
from the game root with NumPy, SciPy and the prepared Studio body data.
Commit the Studio project file and generated changes under
`content/game/people/fitted/` together. The game reads the staged
`bodies.json` and mesh targets when a world loads. It does not contact
Studio. Run the same step after replacing any neutral cuts or gear.

`wardrobe/plan.json` pairs the keys by build. New keys need a row here.
The publisher compares the exported vertices of each approved key with
its neutral Studio frame. A shared displacement field moves exposed skin,
settled clothes, straps and neckwear together, preserving paint, seams and
the walk rig. It transfers an existing drape without a fresh cloth solve.
Inspect large edits and refit the source cut if needed. Hands, clothes and
gear use the same named morph in town and in dialogue.

Ports and towns use the urban weights, farmsteads, hamlets and villages
use rural weights, and other settlements use the mixed column. The
game draws build and height independently per resident. Apply one scale
`(centreCm + offsetCm) / (100 * statureM)` to the entire dressed figure
about the soles. The denominator comes from the Studio export index.
Never apply a height offset to individual bones. Portraits frame each
build at its native eye height so taller residents stay in the crop.
Use `craft.people.fit hugh/flannel/madder@green~m-stout:175 butcher` to
preview a specific approved build and height. Without the suffix the
wearer keeps the seeded choices for that frame.

### Age study

Use the comparison links in **Wardrobe → Bodies**. The child frames
are separate from the approved adult builds. The inputs
live in `parahuman-work/metahuman-tailoring/age-study` under the authoring
asset root. `study.json` lists the keys. Each folder pairs the Studio
character and outfit with a separate `proportions.json`.

The Character Study export alone does not read that third file.
`age-study/fit.mjs` passes the joined surface and bind joints through
Parahuman's existing external body kernel before hair, cloth and paint.
The transform includes the eye and dental points. Set `lowerFace` to
zero to leave out the additional eye-to-chin adjustment. The numbers are
art controls for these examples, not population measurements.

After restoring the authoring assets, extract the study's `Preparation.zip`
into an empty working directory and run
`bash prepare.sh /absolute/game /absolute/asset-studio try-f-6-8`.
Omit the last argument to bake all entries. Use Studio's prepared MetaHuman
data and a WebGPU host with the Wardrobe Playwright driver. The worker uses
the scene export and brush pass from the tailoring studies. Run it through
the supplied launcher so bundled tools stay in library mode.

The resulting clothed GLBs contain idle, walk and conversation clips.
`age-study/ground.mjs` adjusts the walk's pelvis translation using the
skinned boot soles. The cycle timing stays the same across builds for
comparison. Use the dressed GLBs for inspection and as input to the split
below. Keep them out of the shipping content.

#### Fitted town children

After restoring the authoring assets, run
`node authoring/tools/people/age-study/wardrobe.mjs /absolute/path/to/asset-studio`.
This takes the original 6–8 entries from `skull-study/Models.zip`, the
older entries from `age-study/Models.zip` and the additional fittings
listed in `child-variety/study.json`. It writes the two head detail levels,
hair, clothing and matching reaction clips under `people/fitted`. Append
one or more piece names such as `child-9-12-tuya-frock` to rebuild only
those fittings. A primary cut ends in `-clothes` and exports both head
levels. Each extra cut supplies a second outfit and another hairstyle.

To change an additional fitting, extract `child-variety/Preparation.zip`
in a clean directory and edit its three JSON files under `recipes`.
Run `bash bake.sh /absolute/game /absolute/asset-studio child-9-12-tuya-other`
using the key in `cast.json`. Copy the result from `ready/` to the matching
file in `child-variety/` before running the split. Rebuild all cuts sharing
a head when changing its geometry. Keep their bind poses, collar, skin paint
and walk aligned. A hairstyle can be worn with either cut on its own frame.

In the corresponding gender's `children` rows in `wardrobe.json`, keep
`source` identical across ages of one face, even though the fitted IDs
differ. The town assigns distinct sources before repeating one. Set `eyes`
from the printed head row. List the base design first in `cuts`, then
the suffix of each extra mesh. The names in `hair` are the grooming file
suffixes. Use the same name for the same style across heads so the town
can spread it among the residents.

Use `craft.people.live all` and `craft.people.fit status town` to match
the person to the fitted pieces. With a town conversation open, run
`craft.people.fit portrait <resident-id>` to preview the selected resident
in the portrait camera. This leaves the keeper, text and trade unchanged.
Use `craft.people.fit portrait off` or close the conversation to clear it.

#### Winter fittings

In a standing town use `craft.people.fit winter town` or
`craft.people.fit winter <child-id>`. The preview keeps the assigned
head, eyes, hairstyle and height. It swaps the clothes, presses a copy
of the hair under the cap and adds a scarf. The same pieces appear in the
portrait. Use `craft.people.fit seed town` to restore the seeded wardrobe.
This is a manual trial, independent of weather and shelter schedules.

The additional outfits live under `child-winter` in the same tailoring
folder. Extract its `Preparation.zip` to a clean directory and run
`bash bake.sh /absolute/game /absolute/asset-studio child-6-8-sunita-winter`
to settle and paint one recipe. Copy the dressed GLB from `ready/` into
`child-winter/`. From the project root, run

```sh
node authoring/tools/people/age-study/winter.mjs /absolute/asset-studio /absolute/output child-6-8-sunita
```

Omit the last argument to split every fitting. The exporter reads the
child's existing portrait, town walk and both hair meshes. Copy the coat,
`gear/` and `groom/` pieces from the output into `content/game/people/fitted/`
after inspecting the cuffs, hem, boots, scarf and both hat fits. The
`winter` entry in each child row of `wardrobe.json` uses the style, swatch,
hat and scarf in `child-winter/study.json`. The swatch names a painted
colourway. No additional dye is applied to the patterned coat.

#### Ages 6–8

The four `skull-study` recipes use the optional `youngFace` pass after the
lower-face adjustment. It shapes the cheeks and chin and softens the
planes around the mouth. The neck cut is reserved before fitting to
height. Its transition ends at the jaw so the eyes and crown move by
the same amount. Texture settings and matching iris paint are independent
of this shape pass.

Use the same extraction procedure with `skull-study/Preparation.zip`
and a key such as `trey`. The new `Walk` is editable in Studio Motion
Builder as `young.motion.json`. After changing just the motion, rebake
against each original clothed GLB from the preparation folder. For example,
with `tools` set to the absolute `authoring/tools/people/age-study` path
and `study` set to the absolute `skull-study` path, run

```sh
node "$tools/bake-walk.mjs" "$studio" "$study/young.motion.json" models trey
node "$tools/ground.mjs" "$studio" models new-trey
```

Keep the original in `models/trey.glb` for comparison. The second file,
`models/new-trey.glb`, retains idle and conversation. Compare at the same
playback speed. The forward ankle separation in the study is measured
on an in-place cycle, so it does not prescribe world travel speed.

To remake the fixed-scale pairs after baking all four, use the archived
models for the previous pass. Rebuilding the old recipes with this fitter
would also apply the corrected neck cut. From the preparation folder with
`game` and `studio` set to the absolute checkout paths, run

```sh
unzip -o "$study/../young-study/Models.zip" -d previous
export w="$PWD" wb="$game/authoring/tools/people/wardrobe"
export ph="$game/content/game/people/parahuman" p="$studio/packages/parahuman"
node compare.mjs trey mateo vivian aera
node spreads.mjs
```

### Named characters

**Wardrobe → Notables** (`/notables`) pairs each signature outfit with its
wearer. Use the notable ID as a preview recipe, for example
`craft.people.fit explorer-helen-kestrel inn`. Restore the normal keeper
with `craft.people.fit seed inn`. A preview only borrows that person's
appearance, including the eye colour for that world.

Keep the stable ID and ensemble in `content/game/people/notables.json`.
In the corresponding frame of `fitted/wardrobe.json`, the `notables`
list pairs that ID with a private head, hair, facial hair, cut, dye, kit,
build and height. Keep these heads out of the general face list. Only the
selected hat, glasses and neckwear need fitting. Rebuild the private heads
in a fresh directory using `Preparation.zip` in
`parahuman-work/metahuman-tailoring/named-cast`. Run
`bash prepare.sh /absolute/game /absolute/asset-studio` and inspect the
output before copying the pieces. Publish bodies again after changing
neckwear. **Fitted previews** renders the named views with their exact kit.

Run `node authoring/tools/people/fitted-motion.mjs /absolute/asset-studio`
after changing a reference skeleton or the source townsfolk reaction clips.
It writes one skeleton-only reaction pack per frame by transferring the
existing world-space rotations onto its rest pose. The game samples the
same fall phase on the head, garments and accessories, reversing it to rise.

### Faces and hair

In Studio open **Wardrobe → Faces & hair** (`/faces`). Filter by style or beard to compare
the same choice across compatible faces. **Show headwear** adds each face's example kit.
Use the **Hat** filter to compare one brim across faces. The headwear buttons inside a
portrait change hats on the example kit, keeping its glasses, scarf and bag together.
Open a portrait to switch styles, drag through twelve angles, or select a front-facing blink
or mouth pose. The turntable uses the portrait head and fitted game pieces in inspection
lighting. Rebuild **Fitted previews** after changing a fit. The offline page uses the same views.

Use **Face view** to compare skin paint, clay fronts or clay profiles. These
use the same portrait meshes, scale and lighting without separate hair, beards
or clothes. Open a card and expand **Face recipe** to inspect the authored
adjustments and download the Studio character or its source outfit and paint.
The source outfit belongs to the head bake. The clothing selected for the
turntable and game is specified separately in `wardrobe.json`.

**Town reference** filters the contact sheet by casting pool. The shares in
**Town mix** come from `townFacePools` in `content/game/people/fitted/wardrobe.json`.
The game filters by frame and age, then draws a pool by weight and a preferred
face within that pool. When seeding a town it matches the roster together,
moving a resident to another eligible face in the same pool if that frees a
head for someone with fewer choices. Once the pool runs out, repeats go to
the least used eligible faces. Pool membership is independent of name, trade and faction.
List a face once for regular town use. Omit it from every pool for explicit
selection only. Use a named recipe to preview such a character.

For new town studies, save a Studio character and run
`node authoring/tools/people/town-faces.mjs input.character.json > town.character.json`.
Keep the input and output paths separate. This copies the body and restricts
the shape edits, retaining the preset cranium and limiting the combined
effect of related sliders. Check the resulting clay front and profile against
the unedited preset. Use the same character file with both hair recipes.
The `face-variety` preparation script applies these limits in its working
folder as well. The curated heads in `fitted-faces` have their own source fits.

For example, `craft.people.fit walter+side-parted+whiskers/woodsman/oat/trapline butcher`
selects a face, hair, facial hair, clothing, dye and accessories. A plain face ID uses the first
hair and beard entries in its catalog row. `none` removes the beard. The `bare` kit removes
accessories and keeps hair and facial hair. `craft.people.fit seed town` picks age-compatible
identities and uses separate seeded choices for hair and beard. Children
draw from their own household slots, fits and dyes.

**Eye colour** changes the close-up and the game command. The turntable
keeps its reference eyes. Append a colour to the recipe, for example
`craft.people.fit hugh/tartan/hearth@blue butcher`. Omit the suffix to
use the resident's own colour. Both eyes share one material and one uniform
draw from `eyeColours` in `content/game/people/looks.json`, keyed to the
resident independently of culture, face and grooming. The fitted head export
writes shared paints under `people/fitted/eyes/` for both detail levels.

To rebuild heads and grooming from the saved Studio fits, restore the authoring assets and run

```sh
studio=/absolute/path/to/asset-studio
src=authoring/assets/parahuman-work/metahuman-tailoring/fitted-faces
parts=content/game/people/fitted
for batch in "$src" "$src/../face-variety"; do
  for group in men women; do
    node authoring/tools/people/fitted.mjs "$studio" "$batch/$group" "$parts"
  done
done
node authoring/tools/people/gear/build.mjs "$studio" "$src/gear.json" "$parts" "$parts/gear"
node authoring/tools/people/gear/build.mjs "$studio" "$src/../fitted-hats/gear.json" "$parts" "$parts/gear"
```

The `grooming` rows in `gear.json` name Studio sources and lock maps relative to that file.
The optional `wrap` fit clears bulky neckwear on a style named in `wrapHair`.
The `beards` array on each face or notable in `wardrobe.json` sets its cuts. The first entry
is the default for recipes that omit grooming. Include `none` for a clean-shaven option.
The `facial` entry in `gear.json` supplies the joined head, dry brush, colour and seed.
The fitter samples the face half of the Studio UV atlas for each root's position, normal
and speech motion. Keep the head's morph target names and order on the beard.

The `bushy` and `long` cuts append a `beard_drape` shape to the speech channels.
Set `beardDrape` on an outfit kit to lift the lower locks over neckwear. Zero leaves
them hanging freely and one fits the high kerchief. Check the side view as well as
the front when tuning a kit.

For very short growth, `stubble` adds individual bristles and `shadow` applies brushwork
to the head's skin without adding a mesh. Rebuild grooming after changing the head
or its skin. The shadow exporter matches jaw vertices to the joined head and paints
the town and portrait atlases separately because each has its own UV layout. It reads
the fitted heads in the output directory first, then the game copies.

To rebuild only facial hair with the paths above, run

```sh
for batch in "$src" "$src/../named-cast"; do
  node authoring/tools/people/gear/build.mjs "$studio" "$batch/gear.json" "$parts" "$parts/gear" --beards
done
node --test authoring/tools/people/wardrobe/*.test.mjs
```

Append face IDs after `--beards` to narrow a batch. The tests sample the mouth opening
from the front at rest and in speech poses. Inspect noses, lips and sideburns in profile
and watch the beard move in conversation before refreshing the Wardrobe photos.

To rebuild from the character recipes, unpack `Preparation.zip` into
an empty folder and run `bash prepare.sh /absolute/path/to/rusty-wandering /absolute/path/to/asset-studio`.
Use the archive in the same batch as the source. For `face-variety`, the
preparation command reads the two Studio recipes per hairstyle and writes to
the working folder. Compare the heads before replacing the batch inputs. Keep
the collar references in the batch's own frame files. Each new face needs its
own row in `wardrobe.json`, a grooming entry and the corresponding spectacle
and scarf fits in `fitted-faces/gear.json`. The first brush directory provides
both source files for the Face recipe panel. Preserve the character settings
across hair changes and keep the frame fixed across clothing changes.

To refit the men's outfits, unpack `fitted-eight/Preparation.zip` into an empty directory and run
`bash prepare-sources.sh /absolute/path/to/rusty-wandering /absolute/path/to/asset-studio` there.
Use Studio with shared trouser seam weights and the light-copy option `keepCovered`. The script settles and paints
both recipes from scratch, keeps the approved skin, eyes and hair, and writes only the clothing
parts to `parts/`. Keep the original face IDs in the authoring copy of `prepared/frame.json`.

The exporter checks the outer trousers before reducing any outfit. Welding the UV seams should
leave three openings, one at the waist and one at each hem. If a fourth appears, check the cut and
settle it again. The light-copy builder drops the lining and simplifies the outer trousers within
the usual triangle budget. It keeps fabric behind the coat because the legs move into view during
a stride. The exporter checks the same three openings on the reduced legs before writing the cut.

For the Botanist, use `fitted-botanist/prepared` in the conversion command. To start from her
patterns, extract `fitted-botanist/Preparation.zip` into an empty directory and run
`bash prepare.sh /absolute/path/to/rusty-wandering /absolute/path/to/asset-studio` there.
Use the dress as the collar reference because its neckline exposes more skin.

### Town and field jackets

Run the exporter for the two frames before fitting accessories. From the project root use

```sh
studio=/absolute/path/to/asset-studio
src=authoring/assets/parahuman-work/metahuman-tailoring/fitted-jackets
parts=content/game/people/fitted
node authoring/tools/people/fitted.mjs "$studio" "$src/men" "$parts"
node authoring/tools/people/fitted.mjs "$studio" "$src/women" "$parts"
node authoring/tools/people/gear/build.mjs "$studio" "$src/gear.json" "$parts" "$parts/gear"
```

For a fresh settle and paint, extract `fitted-jackets/Preparation.zip` into an empty directory
and run `bash prepare-jackets.sh /absolute/path/to/rusty-wandering /absolute/path/to/asset-studio`.
The `jacket` settings in the source outfit specify the drop below the waist in metres, the
hem width relative to the waist and the front opening relative to Studio's coat pattern.

`gear/build.mjs` takes optional piece IDs after the destination. It reuses models from the
Parahuman wardrobe overlay. Headwear sizes and offsets are in metres relative to the face's
rest eye anchor, with rotations in degrees. A hat or pair of glasses is fitted separately
for each listed face. A bag is fitted once per coat. Rebuild its straps whenever the coat
or town motion changes. The harness follows the reduced coat's torso weights. The ring ends
and satchel use an extra joint whose `swing` specifies peak and half-width in fractions of
the Walk cycle and travel in bind-space metres. Inspect the rear, both shoulders and the
passing wrist. Check the brim, crown and lens height in conversation.

The optional `kits` on a wardrobe entry list compatible combinations of `hat`, `glasses`,
`neck` and `carry` IDs. An explicit three-part command uses the first combination. Append a fourth
field for another set, such as `craft.people.fit victor/surveyor/moss/pack inn`, or use
`/bare` to see the same coat without equipment. The town generator rolls the kit independently
of the dye and identity. In **Fabrics & dyes**, each set gets a separate row.

### Brimmed hats

A frame in `wardrobe.json` lists `blockedHats` fitted to the head and `bonnets`
fitted to each hairstyle. Add `+hat-id` to a kit to try another hat. For example,
`craft.people.fit isaiah/greatcoat/bottle/road+mariner-cap butcher` keeps the
spectacles. Try `craft.people.fit zuri+low-bun+none/stroll/lake/reading+poke-bonnet inn`
and swap `low-bun` for `two-braids` to compare the gathered backs. Use
`bare+bowler-felt` to wear just that hat with the clothing.

After exporting the faces, run the hat build from the game root. This reads the
high-detail painted heads and dry brush maps under `fitted-faces` and uses the
Studio hatter and formed-cloth painter. See `docs/parahuman/hats.md` in Asset Studio
for block dimensions. On a full brim, `crown` and `brim` scale the chosen block.
For Wandering's peaked caps and bonnets, `gear/millinery.js` builds panels in
bind space. Here `brim` measures the forward projection in metres on a reference
head and `drop` lowers the cap peak. `cloth` and `band` are the starting colours.
The optional `print` applies to the main fabric.

```sh
studio=/absolute/path/to/asset-studio
src=authoring/assets/parahuman-work/metahuman-tailoring/fitted-hats
parts=content/game/people/fitted
node authoring/tools/people/gear/build.mjs "$studio" "$src/gear.json" "$parts" "$parts/gear"
```

The build accepts optional hat or face IDs. For blocked hats each hairstyle gets a single `-hat`
copy fitted to the closest band on its frame, including a `-wrap-hat` copy when
braids need extra room over neckwear. A bonnet uses the unpressed hair and a
`<face>-<bonnet>-<hair>.glb` shell measured around it. The normal and wrapped
braids share the same bonnet. Rebuild the affected faces when a hat or hairstyle
changes. Leave these hat IDs out of the scaled accessory lists in
the other `gear.json` files. Check each hairstyle from the side and back, then
refresh **Fitted previews** for the portable page and Hub.

**Uniforms** reuse a settled cut. After changing its shape or paint, regenerate
the uniform fabric and matching equipment together from the repository root.
Pass a cut ID at the end to limit the rebuild.

```sh
node authoring/tools/people/gear/build.mjs "$studio" \
  authoring/assets/parahuman-work/metahuman-tailoring/colours/gear.json \
  "$parts" "$parts/gear"
```

Copy the fabric PNGs and `gear/*-kit.glb` to the corresponding paths under
`content/game/people/fitted`. Each kit takes the carry slot. Its weights and
build shapes come from the coat or shirt. Fit the service hats separately with
the hat build above. The frame's `issuedHats` share pressed hair with other
blocked hats while staying out of the civilian hairstyle gallery. In
`wardrobe.json`, set `service` to group the cut in **Uniforms** and leave
`profiles` empty for recipe-only use. Refresh **Fitted previews** after copying.

The hat build also grows the cuts defined in `fitted-faces/gear.json` on the heads
that list them in `wardrobe.json`. Each uses the wearer's dry brush and
Studio scalp measurements. Adjust `recede` for the temples, `crown` for the
opening at the back or `fringe` for hair remaining around the sides and nape.
Include cuts that expose skin in the frame's `scalpCuts` list. Their town and
portrait paints replace the cropped hair underneath the locks. A painted shaving
shadow also uses this texture slot, so use the separate bristle mesh on these heads.

For pinned hair, start with Studio's `low-bun` cut. Its `dressing` in the project
recipe selects the coil, roll, crown, knot or loops in `gear/pinned-hair.js`.
The fitter redirects gathered locks around the measured head, adds the pinned
lengths, then measures both bonnets before pressing the hair for other hats.
The high coil gets extra depth at the top of the back panel.

For loose hair, `pitch` sets the distance between curls, `bend` their radius and
`sway` the travel of the tip joint in the walk clip, all in metres. Studio lays
the locks over the day dress and the surfaces in `hairLays`. The fitter follows
each lock by distance from its root so the length stays consistent as the
shoulders change. It exports one skinned mesh with separate shapes for the
body and clothing. The kit's `hairFit` takes precedence over the outfit's.
An outfit with neither uses the day-dress fit. Inspect both a large and a
small build in motion when changing the lay or swing.

To regenerate just these hairpieces, their pressed copies, fitted bonnets and
matching scalp paints, append `--hairlines` to the hat build above, optionally followed by face IDs.
Use `--loose` to narrow the rebuild to loose waves and curls. Build the
clothes and neckwear first. Refit after changing a head, paint or supporting garment.

The watch cap, fur cap and coonskin cap share the peaked caps' band fit.
`gear/winter.js` shapes each crown and cuff, then adds the knit or fur strokes
on the painted panels. The coonskin tail uses the cuff's second UV island.
Its root follows the head. The extra joint in `swing` moves the tip by
`travel` metres on either side of rest during Walk, with maximum displacement
at `peak` as a fraction of the cycle. Check the tail over the collar and the
loaded pack with `craft.people.fit walter/capote/fjord/pack+coonskin-cap butcher`.

### Weather and travel

Use the same export sequence with `src=authoring/assets/parahuman-work/metahuman-tailoring/fitted-weather`.
To start from the patterns, extract its `Preparation.zip` in an empty directory and run
`bash prepare-weather.sh /absolute/path/to/rusty-wandering /absolute/path/to/asset-studio`.

The body layers settle together. For a back cloak, `cape.mjs` seats the Studio sector on
the shoulders before the brush pass. Its `cape` settings give the length, shoulder width
per side, depth of the back, edge return and any extra depth over a load in metres. Match
that depth to the rucksack. A `covered` harness follows the shirt underneath the cloak.
Other harnesses follow the outer coat. Their `centre` is the pair of vertical and forward
coordinates in the bind pose and `scale` sizes the roll and moves the two strap ends with it.

For a long outer layer, `outerFit` applies to the actual reduced garment. `coat.mjs`
allows `room` around the garment below, with additional `knee` clearance. `trail`
gives a long back panel a continuous weight transition between the two legs. A pelisse
shares the skirt's gait. `tuck` draws in both layers near the wrists by a fraction of
their width. `shorten` raises the fall of a mantle in metres. On a skirt, use
`hemClearance` to move a deep fold out of the path of the moving calf, positive
toward the front or negative toward the back. `hemLift` raises the bottom edge.
Both specify distances in metres. The two heights in `hemBlend` fade the adjustment
out below a long coat so the skirt stays inside its hem. Check the side, front
opening, boot heels and trailing calf through a full stride after changing these values.

For a scarf, kerchief, cravat or shoulder layer set the kit's `neck` field to an entry
in `gear.json` under `neckwear`. These pieces are fitted per face. After rotation and
sizing, `belowEyes` places the upper fold, `z` places its centre relative to the eye
anchor and `fall` offsets the loose ends toward the front. An optional `capelet`
adds a separate outer panel with an open throat. Compare the hat crown, scarf and mouth
in live dialogue, for example `craft.people.fit victor/capote/fjord/pack inn` and
`craft.people.fit victor/capote/fjord/bare inn`.

### Fabric variants

For everyday clothing, pass `fitted-everyday/men` and `fitted-everyday/women` separately
instead of `fitted-eight/prepared`. To settle and paint from the patterns, unpack
`fitted-everyday/Preparation.zip` in an empty folder and run
`bash prepare-everyday.sh /absolute/path/to/rusty-wandering /absolute/path/to/asset-studio`.
When reusing heads, set the frame's `collar` to the original reference used to export those
heads. The exporter leaves any additional exposed neck triangles with the outfit.

Each fit can list `fabrics`. Each one supplies an `id` and a `maps` object from Studio garment
mesh names to replacement PNGs relative to the frame file. Keep the same garment patterns,
settle and map dimensions. The exporter repacks those brush passes against the original
panels, checks the resulting UV coordinates and emits a separate `<id>.png`. It writes
the base mesh once. In `wardrobe.json`, give each finish an ID, the same `mesh`, and its own
`dyes`. Set `fabric` to the PNG path for alternate finishes. The first finish uses embedded
paint. The selector chooses among all compatible finishes for the resident's ensemble and
then chooses a colour. For example, `vivian/day/poppy` and `vivian/silk/spruce` share the
day dress, while `vivian/silk/river` dyes that same silk.

For aprons, pass `fitted-aprons/men` and `fitted-aprons/women` separately in place of
`fitted-eight/prepared`. To start from the patterns, extract `fitted-aprons/Preparation.zip`
into an empty directory and run `bash prepare-aprons.sh /absolute/path/to/rusty-wandering
/absolute/path/to/asset-studio` there. The apron takes the outer slot. The shirt or dress takes
the shirt slot. Use legs for trousers, skirt or boots. Keep the Studio apron UV islands intact.
The exporter fits the ties over the upper garment and the front panel over the lower layers.
Frame-level `apron` values are defaults, overridden per fit. `ease` sets clearance and `lift`
bridges the knees. Follow the underlying `skirt` weights or supply `swing` over trousers.
Check the neck loop in dialogue and the ties and hem through a full stride.

An ankle-length cut can opt into the `skirt` settings in its fit. The exporter hides the enclosed
thighs and fits the reduced panels to the existing walk rig. Distances are bind-space metres.
`startY` and `hipBlend` fade out the original weights below the bodice. `kneeY` and `kneeBlend`
control the transition to the calves. `crossWidth` is the distance on either side of the centre
that blends the two legs. `follow` sets their share of the motion, with the rest on the pelvis.
`flareX` and `flareZ` add fractional width and depth over `flareLength` around `centreZ`.
`beltEase` gives the belt a little extra room over moving folds. Check a full stride from both
sides when changing these values, especially at the back of the knee.

The Studio light-copy builder handles reduction, atlas gathering and eyelid cleanup. The garment
material slots are details, outer, shirt, legs and skin, in order. A fit's `dyeParts` can assign different
garments to the three cloth slots. The Botanist's belt takes the outer dye. Her blouse and skirt
dye separately, while her dress takes one dye and her boots take the third. Leave the soles and
hardware in details. Update `wardrobe.json` with the frame's gender, part paths, eye
heights in metres, eligible look profiles and linear RGB multipliers for each dye.
The two levels of head detail use the same garment set. Motion names and timing must agree across parts.
An optional `ensemble` links a cut to the original outfit in both the catalog and the town generator.
With `seed`, matching frame, profile and ensemble take priority. Only cuts without an ensemble
can act as shared profile defaults. An explicit recipe such as `craft.people.fit victor/forge/work
inn` previews the chosen outfit directly.

In a standing town use `craft.people.fit seed town` to restore the default cast, or
`craft.people.fit vivian/skirt/field inn` or `craft.people.fit vivian/dress/field inn` to compare
the Botanist's outfits on one keeper. The target can also be a resident
name or ID. Each of the three fields accepts `seed` separately. A conversation uses the keeper's
selected recipe. `craft.people.fit status town` lists assignments and `craft.people.fit off town`
clears them. Preview assignments last until the active roster changes and never change the save.

## Earlier 2D parts workflow

The town's people are detailed pixel art in the manner of 1990s PC role-playing games (atlas Towns page, "How
people are shown"). Each person is generated once and rigged as 2D parts with rig-c. The Engine poses both rigs at
runtime (its parts rigs, `IEngineContext.PartsRigs`): the figure at their door and the bust in the dialogue. Nothing
is baked. Den #10027 holds the decisions. The evidence, and the scripts that made Mara and Orrin (generation,
parts, idle, bust and packaging: `rig/`, `rig/idle/`, `rig/provbust/`, `runtime/package*.py`), are archived at
`/data/rusty-craftsurvive-old/docs/evidence/human-look/`; bring the scripts into this folder when the next person is made
(#10742).

### The route

1. **Figure.** Krea 2 turbo with the pixel-art card (`provenance.json` holds the exact prompts): the person drawn
   in a stance parts can be cut from (arms clear of the body, feet apart, legs straight), 832x1216. Colour comes
   from the person's description, not the card. Krea's "pixel art" has texels of about 5 to 6 px, not on one
   exact grid.
2. **Portrait.** Krea image-to-image at denoise 0.65 over the figure's head and shoulders, enlarged to 1024, so it is
   the same person; Krea draws it on an 8 px grid (127 texels square).
3. **Parts.** rig-c/parts ("parts rig", as in Rusty Dagger's `authoring/docs/people-animation.md`): BiRefNet matte,
   RTMW keypoints, See-through layers for the body. Pixel faces are cut from the painting itself (See-through repaints
   faces softly and fails on some portraits). Mouth shapes and a closed-eye blink are Qwen-Image edits confined to the
   mouth or eyes, swapped in as part sets.
4. **Motion.** Door figures: an idle clip from Pika H3 FL2VA started and ended on the rig's own frame, read with
   RTMW and retargeted onto the rig. Portraits: breathing and sway, a blink, and the mouth sets switched in a speech
   rhythm.
5. **Pixels.** Busts: the Engine samples the pages nearest on the rig's texel grid (its texel snap), so a bust is
   drawn as whole texels. Krea's 1024 portrait grid is 8 px from the painting's edges, which is the rig's origin, so
   the bust's texels are the painting's. Door figures: a texel grid lives in each part's space and turns and scales
   with its bone, and in the town view a texel is smaller than a screen pixel, so snapped figures read as noise.
   They are drawn smooth instead and the Engine cuts the lit figure into blocks of whole screen pixels on one grid
   anchored at its feet, the same at every distance.

## In the game

Busts are rig-c builds copied into `content/game/towns/people/<name>/portrait/` with a ground slot added first: a
lamp-warm glow a little larger than the frame, so the window never shows the town behind. Each part's matte leaves
a ring of light pixels (the painting's grey ground); ring pixels much lighter than the part just inside take that
inside colour, or they would outline the bust on the dark ground. A keeper's `portrait` in
`people.json` names the model, its resting clip, the clip it plays while a new line is said, the texel (8 rig units)
and the frame: the square of the rig's plane the window shows, 127 texels from whole texels off its origin. The
dialogue leaves a clear window in its portrait frame and anchors it; the Engine draws the bust there, unlit, at the
largest whole number of screen pixels a texel (3 in the 381-pixel window).

Door figures are rig-c builds copied into `content/game/towns/people/<name>/door/`: `skeleton.model.json`
(`rigc-compiled/3`) with each page it names beside it under its own file name. A keeper's `figure` in `people.json`
names the model, the looping clip, metres per rig unit, the pixel grid (screen pixels a block: 2; 3 is too coarse for
a figure about 320 pixels tall in the inn's close view) and the pose rate (8 poses a second, as the baked figures
played, so fewer blocks change a frame); a kit piece's `keeper` spot is where they stand. The Engine draws them
upright, turned to the eye, sampled linearly with mipmaps and lit by the scene on a flat normal, then cuts them into
blocks, each the average of the figure under it, drawn where she covers half of it. A figure may also name a palette
file; `palette.py` designs one from the figure's pages: per material a ramp from near black to near white, each shade a
fixed ratio lighter, and with `--lit` the ramps again under lamp and moon light. Mara and Orrin use 6 materials of
12 shades, lit (`palette.py <door> palette.json 6 12 --lit`): it keeps some stepped light on the cloth with little
flicker. Ten materials of 8 shades was too noisy (the bright blocks flickered, lamp-lit faces at night went to pale
blocks) and 5 of 16 was close to no palette (/data/rusty-craftsurvive-old/docs/evidence/human-look/screen-pixel/palette).
