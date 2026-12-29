---
id: wandering-years-lore
title: Wandering Years — Lore & Setting Wiki
type: overview
status: active
topic: world
aliases: [Lore Wiki, Setting Bible, Wandering Years]
tags: [canon, naming]
summary: In-repo lore hub for Wandering Years — globe geography, peoples, visual references, naming rules, institutions, and cultural texture.
related: [globe-overview, leeward-march, peoples-overview, institutions-overview]
pinned: true
updated: 2026-12-28
---

# Wandering Years — Lore & Setting Wiki

This is the in-repo lore reference for **Wandering Years**, built for Asset Studio browsing, art/character prompt hooks (`studio imggen`), and cross-session authoring. High-level settled design also lives on `den-wiki` (`wiki/wandering-years`); granular world fiction, country briefs, and people visual references live here.

## Core pillars & register

- **Colonial English front, multi-culture back (Graydon Saunders clarity):** People in [[leeward-march|the Leeward March]] speak plain, practical 19th-century frontier English rather than carrying a fantasy glossary. Foreign phonetics enter peninsula speech naturally—the way *portage*, *arroyo*, or *almanac* sit inside North American English—without random faux-important capitalization of ordinary nouns.
- **Historical anchor (`1820–1865`, pre-rail North America / early-19th Canada):** Without railroads, slavery, or the American Civil War. Trousers, slouch hats, wool coats, percussion-cap rifles, cast-iron stoves, newspapers, almanacs, and river-frontier trade—paired with a musical palette of **cello, guitar, and banjo** alongside **erhu and shakuhachi** (*Crouching Tiger* crossed with a 19th-century Western).
- **Tone — tired optimism, weather not villains:** The frontier is dangerous, full of ruins and beasts, yet human society has very little cartoon villainy. Bad things happen mostly like weather; people know the stakes are high and mostly want to get along, trade, and survive the season.
- **The frontier threat triad:** Three blunt one-syllable words separate the peninsula's uncanny hazards without overlap — **Prime** ([[primaries|the Primaries]]), **Foul** (ocean [[globe-overview|Foul Belt]] and underground cave foul-sumps), and **Wrack** ([[outer-lands|the Great Wrack]] and unnatural wanderers from beyond the Divide). See [[frontier-threats-and-cultivation]].

## Topic map

- **[[globe-overview|The Globe & Crossings]]** — Macro-geography, oceans, sea lanes, and settled gazetteer.
  - **[[halden|Halden (the Old Crowns)]]** — Fractured China-scale empire in European/HRE electoral trappings: **Brugheim**, **Heilsruck**, the surging eastern electorates (**Calder** / **Breck**, **Verres**, **Tolivera**), and **Lifswick**.
  - **[[beryl-isles|The Beryl Isles]]** — Human Khmer-architecture / Old Imperial Han maritime Treasure Fleet hegemon: **Liujing**, **Hefenzhou**, **Shangzhong**, **Taibinzhou**, and outer strait polities.
  - **[[sun-main|The Sun Main]]** — Arid southern continent of disconnected, prosperous, stable coastal city-states along the trade lanes around **Cape Clear**.
  - **[[outer-lands|Outer Lands & Straits]]** — **The Great Wrack**, **The Divide**, **The Breakaways**, **The Cinder Chain**, **Redreach**, and **Fernland**.
- **[[leeward-march|The Leeward March (the Lee)]]** — **Port Lee** *(working)*, **the Keld**, settlement naming gradient, and frontier technology boundaries.
- **[[peoples-overview|Peoples & Visual References]]** — Cultural, physical, dress, and architectural briefs for character art:
  - [[leeward-settlers|Leeward Settlers (Calder/Breck, Verres & Tolivera shadings)]]
  - [[beryl-envoys|People of the Beryl Isles (Leeward Contingent & Treasure Fleets)]]
  - [[sun-main-peoples|People of the Sun Main (Coastal City-States)]]
  - [[sazur-sluicers|The Sazur (Sluicers)]]
  - [[primaries|The Primaries (Prime)]]
- **[[institutions-overview|Institutions, Religion & Cultivation]]** — [[reckoning-house|The Reckoning House]], [[religion-and-folkways|Religion, Folkways & Procedural Culture]], and [[frontier-threats-and-cultivation|Frontier Threats & Mesmeric Cultivation Lexicon]].

## Authoring tools

- **Markov place-name generator:** `authoring/tools/namegen/namegen.py` generates weighted regional mutations from curated Earth corpora (`authoring/tools/namegen/recipes.json`) for cherry-picking settled names.
- **Globe map labels:** `authoring/tools/WorldSketch/designs/wandering-globe.names.json` maps settled globe names onto the WorldSketch map.
