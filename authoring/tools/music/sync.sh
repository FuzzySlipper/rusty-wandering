#!/usr/bin/env bash
# Push or pull the packed music container (local/data/music.rpak) to/from the den NAS ship store.
# Loose source masters live in authoring/assets/music/masters/ and are backed up by authoring/tools/assets-sync.sh.
#
#   authoring/tools/music/sync.sh push
#   authoring/tools/music/sync.sh pull
#   CRAFT_MUSIC_SHIP=/path authoring/tools/music/sync.sh pull
set -euo pipefail

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)
local_rpak=$root/local/data/music.rpak
ship_dir=${CRAFT_MUSIC_SHIP:-/mnt/den-nas-backup/data/rusty-craftsurvive/ship}
remote_rpak=$ship_dir/music.rpak

direction=${1:-}
case $direction in
  push)
    [[ -f $local_rpak ]] || { echo "music sync: $local_rpak does not exist (run authoring/tools/music/music-tool.mjs pack first)" >&2; exit 1; }
    mkdir -p "$ship_dir"
    rsync -t --info=stats1 "$local_rpak" "$remote_rpak"
    ;;
  pull)
    [[ -f $remote_rpak ]] || { echo "music sync: $remote_rpak does not exist" >&2; exit 1; }
    mkdir -p "$(dirname "$local_rpak")"
    rsync -t --info=stats1 "$remote_rpak" "$local_rpak"
    ;;
  *)
    echo "usage: authoring/tools/music/sync.sh push|pull" >&2
    exit 2
    ;;
esac
