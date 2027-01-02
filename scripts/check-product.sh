#!/usr/bin/env bash
# The product's CI check, here or on CI's runner, from a clean checkout of one commit: the Release
# build, `rusty build`, the texture audit, the DOM companion's type check, and
# scripts/ci-serve-product.sh rendering on llvmpipe (Mesa's software Vulkan driver), as a GPU-less
# runner does. The verify workflow runs it with --managed on every push/PR (upgrading to
# --managed --full when worldgen/CI paths change, on workflow_dispatch by default, and nightly).
#
#   scripts/check-product.sh [--ref <commit>] [--managed] [--full] [--jobs <N>] [--propose [<version>]] [--keep]
#
#   --ref       the commit to check (default HEAD); uncommitted work is never included
#   --managed   also run the fast managed lanes in parallel (all fast tests/ lanes, MapLab,
#               town block check, held weapon fit, first-person clips)
#   --full      also run the 3 heavy 400 km continental/worldgen soak lanes (WorldMap, Journeys,
#               golden-seed); implies --managed
#   --jobs <N>  max parallel managed lanes (default 2 or CHECK_PRODUCT_JOBS, clamped to [1, nproc])
#   --propose   first move the checkout's pin with `rusty update` (to <version>, else the newest
#               published pair), to try a pair before the engine-pair workflow does; the pin is never
#               committed here
#   --keep      keep the temporary checkout and its logs
#
# LP_NUM_THREADS (default 4, a GitHub runner's vCPU count) bounds llvmpipe's threads, since the
# machine running this is usually shared. The host is stopped on exit whatever happens.
# Temporary checkouts go under CHECK_PRODUCT_DIR (default ~/.cache/craftsurvive-check-product); a
# failed run keeps its checkout and logs there.
set -euo pipefail

readonly DEFAULT_MANAGED_JOBS=2
ref=HEAD
managed=false
full=false
jobs=${CHECK_PRODUCT_JOBS:-$DEFAULT_MANAGED_JOBS}
propose=false
propose_version=""
keep=false
while (($#)); do
    case $1 in
        --ref)
            [[ $# -ge 2 ]] || { echo "--ref requires a value" >&2; exit 2; }
            ref=$2; shift 2 ;;
        --ref=*) ref=${1#--ref=}; shift ;;
        --managed) managed=true; shift ;;
        --full) managed=true; full=true; shift ;;
        --jobs)
            [[ $# -ge 2 ]] || { echo "--jobs requires a value" >&2; exit 2; }
            jobs=$2; shift 2 ;;
        --jobs=*) jobs=${1#--jobs=}; shift ;;
        --propose)
            propose=true
            if [[ ${2:-} && $2 != --* ]]; then propose_version=$2; shift; fi
            shift ;;
        --keep) keep=true; shift ;;
        -h|--help) sed -n '2,/^set -euo pipefail/{/^set -euo pipefail/d; p}' "$0"; exit 0 ;;
        *) echo "unknown argument: $1" >&2; exit 2 ;;
    esac
done

if [[ ! $jobs =~ ^[1-9][0-9]*$ ]]; then
    echo "invalid --jobs value: '$jobs' (must be a positive integer)" >&2
    exit 2
fi
max_jobs=$(nproc 2>/dev/null || echo "$DEFAULT_MANAGED_JOBS")
if [[ ! $max_jobs =~ ^[1-9][0-9]*$ ]]; then
    max_jobs=$DEFAULT_MANAGED_JOBS
fi
if (( jobs > max_jobs )); then
    jobs=$max_jobs
fi

readonly PROJECT=src/CraftSurvive.Game/CraftSurvive.Game.csproj
readonly LAVAPIPE_ICD=/usr/share/vulkan/icd.d/lvp_icd.json
readonly DEFAULT_LLVMPIPE_THREADS=4

repo=$(git -C "$(dirname "$0")" rev-parse --show-toplevel)
commit=$(git -C "$repo" rev-parse --verify "$ref^{commit}")
for tool in rusty dotnet pnpm node curl; do
    command -v "$tool" >/dev/null || { echo "$tool is not on PATH." >&2; exit 1; }
done
[[ -f $LAVAPIPE_ICD ]] || { echo "No llvmpipe Vulkan driver at $LAVAPIPE_ICD (install mesa-vulkan-drivers)." >&2; exit 1; }

# On the home filesystem: pnpm keeps a store per filesystem, and one in /tmp cannot switch pnpm versions.
work_root=${CHECK_PRODUCT_DIR:-${XDG_CACHE_HOME:-$HOME/.cache}/craftsurvive-check-product}
mkdir -p "$work_root"
work=$(mktemp -d "$work_root/run.XXXXXX")
checkout=$work/checkout
logs=$work/logs
mkdir -p "$logs"

lane_pids=()
cleanup() {
    local status=$?
    if ((${#lane_pids[@]})); then
        local pid
        for pid in "${lane_pids[@]}"; do
            pkill -P "$pid" 2>/dev/null || true
        done
        kill "${lane_pids[@]}" 2>/dev/null || true
    fi
    # ci-serve-product.sh stops its own host; make sure no session of this checkout outlives it.
    if [[ -d $checkout ]]; then
        rusty dev list 2>/dev/null | awk -v dir="$checkout/" 'index($0, dir) { print $1 }' |
            while read -r id; do rusty dev stop "$id" >/dev/null 2>&1 || true; done
    fi
    if [[ $keep == true || $status -ne 0 ]]; then
        echo "Checkout and logs kept in $work"
    else
        git -C "$repo" worktree remove --force "$checkout" 2>/dev/null || true
        rm -rf "$work"
    fi
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

step() {
    local name=$1; shift
    local started=$SECONDS
    echo "== $name"
    if ! "$@" > "$logs/$name.log" 2>&1; then
        echo "FAILED: $name ($((SECONDS - started)) s); last lines of $logs/$name.log:" >&2
        tail -n 40 "$logs/$name.log" >&2
        exit 1
    fi
    echo "   ok ($((SECONDS - started)) s)"
}

pin() {
    sed -n 's|.*<RustyEnginePackageVersion>\([^<]*\)</RustyEnginePackageVersion>.*|\1|p' Directory.Build.props
}

# step runs its command as an `if` condition, where bash ignores set -e, even in a function it calls.
# So a function that step runs and that runs several commands checks each one itself: this one
# pre-builds the shared RustyChemistry kernel and restores every selected lane once (avoiding
# concurrent restore/RustyWorlds.props unzip and shared ProjectReference races), then runs lanes in
# parallel up to $jobs with per-lane logs in $logs/ and prints deterministic results.
managed_checks() {
    local status_dir=$work/lane-status
    mkdir -p "$status_dir"

    local -a lane_labels=() lane_logs=() lane_statuses=() lane_kinds=() lane_targets=()
    local -a restore_projects=()

    queue_lane() {
        local label=$1 kind=$2 target=$3
        local slug=${label//[^A-Za-z0-9._-]/-}
        lane_labels+=("$label")
        lane_logs+=("$logs/lane-$slug.log")
        lane_statuses+=("$status_dir/lane-${#lane_labels[@]}.status")
        lane_kinds+=("$kind")
        lane_targets+=("$target")
    }

    exec_lane_body() {
        local kind=$1 target=$2
        case $kind in
            dotnet-test)
                dotnet build "$target" -c Release --no-restore --no-dependencies &&
                dotnet run --project "$target" -c Release --no-build ;;
            dotnet-build)
                dotnet build "$target" -c Release --no-restore --no-dependencies ;;
            golden-seed)
                # The check is the cave view's reach on synthetic throats either side of a crawl (#11125).
                dotnet build authoring/tools/golden-seed/GoldenSeed.csproj -c Release --no-restore --no-dependencies &&
                dotnet authoring/tools/golden-seed/bin/Release/net10.0/GoldenSeed.dll check ;;
            town-block-check)
                # The CMS's block editor saves through it (#11517): it builds, and finds every authored block sound.
                dotnet build authoring/tools/towns/BlockCheck/BlockCheck.csproj -c Release --no-restore --no-dependencies || return $?
                local block_out
                block_out=$(dotnet authoring/tools/towns/BlockCheck/bin/Release/net10.0/BlockCheck.dll content/game) || return $?
                printf '%s\n' "$block_out"
                printf '%s\n' "$block_out" | grep -F '"problems":[]' >/dev/null ;;
            held-weapon-fit)
                python3 authoring/tools/held/check_held_fit.py ;;
            first-person-clips)
                # The first-person arms were baked from the specs that are here, and the game strikes when they do.
                python3 authoring/tools/held/fps_clips.py bake --check ;;
            *)
                echo "unknown lane kind: $kind" >&2
                return 2 ;;
        esac
    }

    # Queue the 3 heavy 400 km continental/worldgen soak lanes first in --full mode so they start
    # immediately alongside the fast lanes and minimize wall-clock critical path.
    if [[ $full == true ]]; then
        if [[ -f tests/WorldMap/WorldMap.csproj ]]; then
            queue_lane "tests/WorldMap/WorldMap.csproj" dotnet-test "tests/WorldMap/WorldMap.csproj"
            restore_projects+=("tests/WorldMap/WorldMap.csproj")
        fi
        if [[ -f tests/Journeys/Journeys.csproj ]]; then
            queue_lane "tests/Journeys/Journeys.csproj" dotnet-test "tests/Journeys/Journeys.csproj"
            restore_projects+=("tests/Journeys/Journeys.csproj")
        fi
        queue_lane "golden-seed" golden-seed "authoring/tools/golden-seed/GoldenSeed.csproj"
        restore_projects+=("authoring/tools/golden-seed/GoldenSeed.csproj")
    fi

    local check
    for check in tests/*/*.csproj; do
        case $check in
            tests/WorldMap/WorldMap.csproj|tests/Journeys/Journeys.csproj) continue ;;
        esac
        queue_lane "$check" dotnet-test "$check"
        restore_projects+=("$check")
    done

    queue_lane "MapLab" dotnet-build "authoring/tools/MapLab/MapLab.csproj"
    restore_projects+=("authoring/tools/MapLab/MapLab.csproj")
    queue_lane "town block check" town-block-check "authoring/tools/towns/BlockCheck/BlockCheck.csproj"
    restore_projects+=("authoring/tools/towns/BlockCheck/BlockCheck.csproj")
    queue_lane "held weapon fit" held-weapon-fit ""
    queue_lane "first-person clips" first-person-clips ""

    local tier_name=fast
    [[ $full == true ]] && tier_name=full
    echo "-- managed tier: $tier_name (${#lane_labels[@]} lanes, jobs=$jobs)"

    # Pre-build the shared RustyChemistry kernel once before fanning out so parallel test lanes
    # never race on external/rusty-chemistry obj/bin outputs.
    local prep_started=$SECONDS
    echo "-- prebuild RustyChemistry"
    if ! dotnet build external/rusty-chemistry/src/RustyChemistry/RustyChemistry.csproj -c Release \
        > "$logs/lane-prebuild-RustyChemistry.log" 2>&1; then
        echo "FAILED prebuild: RustyChemistry ($((SECONDS - prep_started)) s); last lines of $logs/lane-prebuild-RustyChemistry.log:"
        tail -n 30 "$logs/lane-prebuild-RustyChemistry.log"
        return 1
    fi
    echo "   prebuild ok ($((SECONDS - prep_started)) s)"

    # Restore all selected managed .NET projects once with -m:1 via a temporary solution outside
    # the checkout so concurrent lanes never race on NuGet lock files or RustyWorlds.props unzip.
    local slnx=$work/managed-restore.slnx proj
    {
        echo '<Solution>'
        for proj in "${restore_projects[@]}"; do
            printf '  <Project Path="checkout/%s" />\n' "$proj"
        done
        echo '</Solution>'
    } > "$slnx"
    local restore_started=$SECONDS
    echo "-- restore managed lanes (${#restore_projects[@]} projects)"
    if ! dotnet restore "$slnx" -m:1 > "$logs/lane-restore.log" 2>&1; then
        echo "FAILED restore: managed lanes ($((SECONDS - restore_started)) s); last lines of $logs/lane-restore.log:"
        tail -n 30 "$logs/lane-restore.log"
        return 1
    fi
    echo "   restore ok ($((SECONDS - restore_started)) s)"

    local running=0 i count=${#lane_labels[@]}
    lane_pids=()
    for (( i = 0; i < count; i++ )); do
        while (( running >= jobs )); do
            wait -n 2>/dev/null || true
            (( running-- )) || true
        done
        echo "-- start: ${lane_labels[i]}"
        (
            lane_started=$SECONDS
            set +e
            exec_lane_body "${lane_kinds[i]}" "${lane_targets[i]}" > "${lane_logs[i]}" 2>&1
            rc=$?
            printf '%d %d\n' "$rc" "$((SECONDS - lane_started))" > "${lane_statuses[i]}"
            exit "$rc"
        ) &
        lane_pids+=($!)
        (( running++ )) || true
    done

    local pid
    for pid in "${lane_pids[@]}"; do
        wait "$pid" || true
    done
    lane_pids=()

    local -a failed_indices=()
    local rc elapsed
    for (( i = 0; i < count; i++ )); do
        if [[ -r ${lane_statuses[i]} ]]; then
            read -r rc elapsed < "${lane_statuses[i]}"
        else
            rc=1
            elapsed=0
        fi
        if [[ $rc -eq 0 ]]; then
            echo "   lane ok: ${lane_labels[i]} (${elapsed} s)"
        else
            echo "   lane FAILED: ${lane_labels[i]} (${elapsed} s)"
            failed_indices+=("$i")
        fi
    done

    if ((${#failed_indices[@]})); then
        local tail_lines=25
        if (( ${#failed_indices[@]} > 1 )); then
            tail_lines=15
        fi
        for i in "${failed_indices[@]}"; do
            echo "--- FAILED lane log tail: ${lane_labels[i]} (${lane_logs[i]}) ---"
            tail -n "$tail_lines" "${lane_logs[i]}" 2>/dev/null || echo "(no log output)"
        done
        for i in "${failed_indices[@]}"; do
            printf 'FAILED managed check: %s\n' "${lane_labels[i]}"
        done
        return 1
    fi
}

# rusty dev refuses ports in the ephemeral range (32768 and up) and 30300-30450 is den-serve's, so
# take a free one from the range between.
readonly PORT_LOW=31000 PORT_HIGH=32767
free_port() {
    node -e '
        const net = require("net");
        const [low, high] = process.argv.slice(1).map(Number);
        const order = Array.from({ length: high - low + 1 }, (_, i) => low + i).sort(() => Math.random() - 0.5);
        (function next(i) {
            if (i >= order.length) { console.error("no free port"); process.exit(1); }
            const server = net.createServer();
            server.once("error", () => next(i + 1));
            server.listen(order[i], "127.0.0.1", () => { console.log(order[i]); server.close(); });
        })(0);' "$PORT_LOW" "$PORT_HIGH"
}

echo "Checking $commit in $checkout"
git -C "$repo" worktree add --detach --quiet "$checkout" "$commit"
cd "$checkout"
step checkout git submodule update --init --recursive

if [[ $propose == true ]]; then
    from=$(pin)
    step propose rusty update ${propose_version:+--to "$propose_version"}
    echo "   pin $from -> $(pin)"
fi
echo "   pair $(pin)"

step install rusty install
step ui-dependencies pnpm install --frozen-lockfile --ignore-scripts
step release-build dotnet build src/CraftSurvive.Game -c Release
step rusty-build rusty build --project "$PROJECT"
step audit-textures pnpm run audit:textures
step check-ui pnpm run check:ui
if [[ $managed == true ]]; then
    echo "   managed tier: $([[ $full == true ]] && echo full || echo fast) (jobs=$jobs)"
    step managed-checks managed_checks
    grep -E '^   lane (ok|FAILED): ' "$logs/managed-checks.log" || true
fi

port=$(free_port)
export RUNNER_TEMP=$logs
export WGPU_BACKEND=vulkan
export VK_DRIVER_FILES=$LAVAPIPE_ICD VK_ICD_FILENAMES=$LAVAPIPE_ICD
export LP_NUM_THREADS=${LP_NUM_THREADS:-$DEFAULT_LLVMPIPE_THREADS}
step serve scripts/ci-serve-product.sh "$PROJECT" "$port"
grep -E '^updates |^\{' "$logs/serve.log" | sed 's/^/   /' || true

echo "PASS: product check of $commit on pair $(pin)"
