# Markov Corpus-Blending Name Generator

An offline authoring tool for **Wandering Years** (`authoring/tools/namegen/`). It trains an order-2/3 character Markov chain on curated lists of real-world regional place names—optionally blending multiple Earth source corpora with weights—and filters/ranks candidates so you can cherry-pick the best-sounding mutations into settled JSON data (`wandering-globe.names.json`, `content/game/settlements/names.json`, `content/game/people/cultures.json`) and lore pages.

Runtime game code never runs this generator: finished names stay curated, deterministic, and readable.

## Usage

```bash
# List available regional blend recipes
python3 authoring/tools/namegen/namegen.py --list

# Generate 25 candidates for one recipe
python3 authoring/tools/namegen/namegen.py --recipe beryl_isles_blend --count 25 --seed 11

# Generate a batch for every recipe
python3 authoring/tools/namegen/namegen.py --all --count 20 --seed 11

# Tune Markov order (2 = fresher mutations, 3 = closer to source syllables)
python3 authoring/tools/namegen/namegen.py --recipe halden_east_lead --order 3 --count 30 --seed 42

# Try an ad-hoc corpus blend without editing recipes.json
python3 authoring/tools/namegen/namegen.py --corpora han_imperial_places:0.7,khmer_se_asia_places:0.3 --count 20

# Emit machine-readable JSON
python3 authoring/tools/namegen/namegen.py --recipe sluicers --count 20 --json
```

## Layout

- `corpora/*.txt` — one seed name per line (`#` comments ignored).
- `recipes.json` — named Wandering Years regional blends: corpus weights, Markov order, and length bounds.
- `namegen.py` — zero-dependency Python 3 generator with exact-copy rejection, pronounceability checks, and n-gram plausibility ranking.
- `test_namegen.py` — determinism and recipe validation tests (`python3 -m unittest discover -s authoring/tools/namegen`).
