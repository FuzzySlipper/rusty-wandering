# Music Assets

Loose source audio and cached Vorbis encodes live here outside git (`authoring/assets/` is gitignored; only `*.md`, `*.json`, and `*.txt` stay in git).

## Layout

- `masters/` — Finished source renders (`.wav`, `.flac`, `.mp3`, `.ogg`, `.opus`). Subfolders matching bucket names (for example `masters/region/canyon/sunny/track.wav` or `masters/settlement/port/harbour.flac`) are auto-assigned to that bucket when scanned.
- `encoded/` — Cached Ogg Vorbis (`-q:a 6`, untouched loudness, stripped metadata) encoded from `masters/` by `authoring/tools/music/music-tool.mjs pack`.

## Workflow

1. Drop finished renders into `authoring/assets/music/masters/` (or a bucket subfolder).
2. Run **Scan Masters** in Asset Studio's **Music** tab (or `node authoring/tools/music/music-tool.mjs scan`) to register tracks and durations in `content/game/music/catalog.json`.
3. Assign tracks to buckets and tune pacing/gaps in Asset Studio's **Music** tab.
4. Run **Pack `music.rpak`** in Asset Studio (or `node authoring/tools/music/music-tool.mjs pack`) to encode `.ogg`s and write `local/data/music.rpak`.
5. Back up loose masters with `authoring/tools/assets-sync.sh push` and ship the packed container with `authoring/tools/music/sync.sh push`.
