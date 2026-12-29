#!/usr/bin/env python3
"""Offline Markov corpus-blending place-name authoring tool for Wandering Years.

Generates plausible, mutated place-name candidates from weighted real-world
regional corpora so authors can cherry-pick settled names into WorldSketch,
CMS culture/settlement configs, and in-repo lore docs.

Zero external dependencies (Python 3 standard library only).
"""

from __future__ import annotations

import argparse
import json
import math
import random
import re
import sys
import unicodedata
from collections import defaultdict
from dataclasses import dataclass
from pathlib import Path
from typing import Dict, Iterable, List, Mapping, Optional, Sequence, Set, Tuple

TOOL_DIR = Path(__file__).resolve().parent
CORPORA_DIR = TOOL_DIR / "corpora"
RECIPES_PATH = TOOL_DIR / "recipes.json"

START_CHAR = "^"
END_CHAR = "$"
VOWELS = set("aeiouy")
CONSONANT_RUN_RE = re.compile(r"[^aeiouy]{5,}")
VOWEL_RUN_RE = re.compile(r"[aeiou]{4,}")
TRIPLE_CHAR_RE = re.compile(r"(.)\1\1")
BLOCKED_SUBSTRINGS = (
    "anus",
    "clit",
    "cock",
    "cunt",
    "dick",
    "fagg",
    "fuck",
    "kike",
    "nigg",
    "piss",
    "rape",
    "shit",
    "slut",
    "spic",
    "tits",
    "whor",
)


@dataclass(frozen=True)
class Recipe:
    name: str
    label: str
    description: str
    order: int
    min_len: int
    max_len: int
    corpora: Dict[str, float]


def normalize_token(raw: str) -> str:
    """Fold diacritics to plain ASCII lowercase letters."""
    decomposed = unicodedata.normalize("NFKD", raw.strip())
    ascii_only = decomposed.encode("ascii", "ignore").decode("ascii")
    letters = "".join(ch for ch in ascii_only.lower() if "a" <= ch <= "z")
    return letters


def load_corpus(name: str, corpora_dir: Path = CORPORA_DIR) -> List[str]:
    """Load deduplicated normalized tokens from a corpus text file."""
    path = corpora_dir / f"{name}.txt"
    if not path.is_file():
        raise FileNotFoundError(f"Corpus not found: {path}")

    seen: Set[str] = set()
    tokens: List[str] = []
    for line in path.read_text(encoding="utf-8").splitlines():
        stripped = line.strip()
        if not stripped or stripped.startswith("#"):
            continue
        tok = normalize_token(stripped)
        if len(tok) >= 3 and tok not in seen:
            seen.add(tok)
            tokens.append(tok)
    if not tokens:
        raise ValueError(f"Corpus '{name}' contains no usable entries.")
    return tokens


def load_all_corpus_words(corpora_dir: Path = CORPORA_DIR) -> Set[str]:
    """Return the union of all real place names across every corpus file."""
    words: Set[str] = set()
    if not corpora_dir.is_dir():
        return words
    for path in sorted(corpora_dir.glob("*.txt")):
        for line in path.read_text(encoding="utf-8").splitlines():
            stripped = line.strip()
            if not stripped or stripped.startswith("#"):
                continue
            tok = normalize_token(stripped)
            if tok:
                words.add(tok)
    return words


def load_recipes(path: Path = RECIPES_PATH) -> Dict[str, Recipe]:
    """Load named regional blend recipes from recipes.json."""
    raw = json.loads(path.read_text(encoding="utf-8"))
    recipes: Dict[str, Recipe] = {}
    for name, cfg in raw.get("recipes", {}).items():
        recipes[name] = Recipe(
            name=name,
            label=cfg.get("label", name),
            description=cfg.get("description", ""),
            order=int(cfg.get("order", 3)),
            min_len=int(cfg.get("min_len", 5)),
            max_len=int(cfg.get("max_len", 11)),
            corpora={k: float(v) for k, v in cfg["corpora"].items()},
        )
    return recipes


class WeightedMarkovModel:
    """Character-level Markov model supporting weighted multi-corpus blending."""

    def __init__(self, order: int) -> None:
        if order < 1 or order > 4:
            raise ValueError(f"Markov order must be between 1 and 4 (got {order}).")
        self.order = order
        self._weights: Dict[str, Dict[str, float]] = defaultdict(lambda: defaultdict(float))
        self._compiled: Dict[str, Tuple[List[str], List[float], Dict[str, float]]] = {}
        self.source_words: Set[str] = set()

    def add_corpus(self, tokens: Sequence[str], weight: float) -> None:
        if weight <= 0 or not tokens:
            return
        # Normalize weight by corpus length so corpus sizes do not skew blend ratios.
        per_token = weight / float(len(tokens))
        pad = START_CHAR * self.order
        for tok in tokens:
            self.source_words.add(tok)
            padded = f"{pad}{tok}{END_CHAR}"
            for i in range(len(padded) - self.order):
                prefix = padded[i : i + self.order]
                nxt = padded[i + self.order]
                self._weights[prefix][nxt] += per_token
        self._compiled.clear()

    def compile(self) -> None:
        self._compiled.clear()
        for prefix, dist in self._weights.items():
            chars = sorted(dist.keys())
            total = sum(dist[c] for c in chars)
            probs: Dict[str, float] = {}
            cdf: List[float] = []
            running = 0.0
            for c in chars:
                p = dist[c] / total
                probs[c] = p
                running += p
                cdf.append(running)
            if cdf:
                cdf[-1] = 1.0
            self._compiled[prefix] = (chars, cdf, probs)

    def sample_one(self, rng: random.Random, max_len: int) -> Optional[str]:
        if not self._compiled:
            self.compile()
        prefix = START_CHAR * self.order
        out: List[str] = []
        for _ in range(max_len + 1):
            entry = self._compiled.get(prefix)
            if entry is None:
                return None
            chars, cdf, _ = entry
            r = rng.random()
            # Binary search on small character CDF.
            lo, hi = 0, len(cdf) - 1
            while lo < hi:
                mid = (lo + hi) // 2
                if cdf[mid] < r:
                    lo = mid + 1
                else:
                    hi = mid
            nxt = chars[lo]
            if nxt == END_CHAR:
                return "".join(out)
            out.append(nxt)
            prefix = prefix[1:] + nxt
        return None

    def avg_log_prob(self, word: str) -> float:
        """Average per-transition log probability under the blended model."""
        if not self._compiled:
            self.compile()
        padded = f"{START_CHAR * self.order}{word}{END_CHAR}"
        total = 0.0
        steps = len(padded) - self.order
        for i in range(steps):
            prefix = padded[i : i + self.order]
            nxt = padded[i + self.order]
            entry = self._compiled.get(prefix)
            if entry is None:
                return -99.0
            p = entry[2].get(nxt, 1e-9)
            total += math.log(max(p, 1e-9))
        return total / max(steps, 1)


def is_pronounceable(word: str) -> bool:
    """Reject obvious character-Markov junk while keeping authentic phonotactics."""
    if not any(ch in VOWELS for ch in word):
        return False
    if TRIPLE_CHAR_RE.search(word):
        return False
    if CONSONANT_RUN_RE.search(word):
        return False
    if VOWEL_RUN_RE.search(word):
        return False
    # Reject awkward duplicate starts like "ll..." or "rr..." except classic Welsh/Spanish?
    # Keep simple: no double initial consonant.
    if len(word) >= 2 and word[0] == word[1] and word[0] not in VOWELS:
        return False
    if any(bad in word for bad in BLOCKED_SUBSTRINGS):
        return False
    return True


def max_corpus_overlap_ratio(word: str, corpus_words: Iterable[str]) -> float:
    """Compute highest fraction of `word` that appears as a contiguous substring in a real word."""
    n = len(word)
    if n == 0:
        return 0.0
    best = 0
    # Check lengths from n down to best + 1; fast for ~200-400 words.
    for real in corpus_words:
        if word == real:
            return 1.0
        # Quick bound: skip words too short to beat current best.
        if len(real) <= best:
            continue
        # Longest common substring via simple scan over window sizes.
        limit = min(n, len(real))
        for length in range(limit, best, -1):
            found = False
            for start in range(0, n - length + 1):
                if word[start : start + length] in real:
                    best = length
                    found = True
                    break
            if found:
                break
        if best == n:
            return 1.0
    return best / float(n)


def format_name(word: str) -> str:
    return word.capitalize()


def build_model(
    corpora_weights: Mapping[str, float],
    order: int,
    corpora_dir: Path = CORPORA_DIR,
) -> WeightedMarkovModel:
    model = WeightedMarkovModel(order=order)
    for corpus_name, weight in sorted(corpora_weights.items()):
        tokens = load_corpus(corpus_name, corpora_dir=corpora_dir)
        model.add_corpus(tokens, weight)
    model.compile()
    return model


def generate_candidates(
    corpora_weights: Mapping[str, float],
    *,
    count: int = 20,
    order: int = 3,
    min_len: int = 5,
    max_len: int = 11,
    seed: int = 42,
    allow_real: bool = False,
    corpora_dir: Path = CORPORA_DIR,
) -> List[str]:
    """Generate ranked, deduplicated, pronounceable name candidates."""
    if count <= 0:
        return []
    if min_len > max_len:
        raise ValueError(f"min_len ({min_len}) cannot exceed max_len ({max_len}).")

    model = build_model(corpora_weights, order=order, corpora_dir=corpora_dir)
    forbidden: Set[str] = set() if allow_real else load_all_corpus_words(corpora_dir)

    rng = random.Random(seed)
    pool_target = max(count * 8, 80)
    max_attempts = max(pool_target * 40, 6000)

    candidates: Dict[str, float] = {}
    attempts = 0
    while len(candidates) < pool_target and attempts < max_attempts:
        attempts += 1
        word = model.sample_one(rng, max_len=max_len)
        if word is None:
            continue
        if len(word) < min_len or len(word) > max_len:
            continue
        if word in candidates:
            continue
        if not allow_real:
            if word in forbidden:
                continue
            # Also reject trivial trailing -s/-a/-e singular/plural clones of a real place.
            if len(word) >= 5 and (word[:-1] in forbidden or (word + "s") in forbidden):
                continue
        if not is_pronounceable(word):
            continue

        lp = model.avg_log_prob(word)
        overlap = max_corpus_overlap_ratio(word, model.source_words)
        # Prefer natural-sounding words that still mutate meaningfully away from exact real cities.
        novelty_penalty = max(0.0, overlap - 0.72) * 3.5
        score = lp - novelty_penalty
        candidates[word] = score

    ranked = sorted(candidates.items(), key=lambda kv: (-kv[1], kv[0]))

    # Enforce light prefix diversity so one stem (e.g. "Bourg...") does not flood a batch.
    selected: List[str] = []
    prefix_counts: Dict[str, int] = defaultdict(int)
    deferred: List[str] = []
    for word, _score in ranked:
        pref = word[:3]
        if prefix_counts[pref] < 2:
            selected.append(format_name(word))
            prefix_counts[pref] += 1
            if len(selected) >= count:
                break
        else:
            deferred.append(format_name(word))

    for word in deferred:
        if len(selected) >= count:
            break
        selected.append(word)

    return selected


def parse_adhoc_corpora(spec: str) -> Dict[str, float]:
    """Parse --corpora 'name:weight,name2:weight2' into a dict."""
    result: Dict[str, float] = {}
    for item in spec.split(","):
        item = item.strip()
        if not item:
            continue
        if ":" in item:
            name, raw_w = item.split(":", 1)
            result[name.strip()] = float(raw_w.strip())
        else:
            result[item] = 1.0
    if not result:
        raise ValueError("Empty --corpora specification.")
    return result


def build_arg_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        description="Markov corpus-blending place-name authoring tool for Wandering Years."
    )
    p.add_argument("--list", action="store_true", help="List available regional recipes.")
    p.add_argument(
        "--recipe",
        action="append",
        help="Recipe name to generate from (repeatable).",
    )
    p.add_argument(
        "--all",
        action="store_true",
        help="Generate candidates for every recipe in recipes.json.",
    )
    p.add_argument(
        "--corpora",
        help="Ad-hoc weighted corpus blend, e.g. 'han_imperial_places:0.7,khmer_se_asia_places:0.3'.",
    )
    p.add_argument("--count", type=int, default=20, help="Candidates per recipe (default: 20).")
    p.add_argument("--seed", type=int, default=42, help="Deterministic RNG seed (default: 42).")
    p.add_argument("--order", type=int, help="Override Markov order (2 or 3).")
    p.add_argument("--min-len", type=int, help="Override minimum word length.")
    p.add_argument("--max-len", type=int, help="Override maximum word length.")
    p.add_argument(
        "--allow-real",
        action="store_true",
        help="Allow exact matches from the input corpora.",
    )
    p.add_argument("--json", action="store_true", help="Output structured JSON.")
    return p


def main(argv: Optional[Sequence[str]] = None) -> int:
    parser = build_arg_parser()
    args = parser.parse_args(argv)
    recipes = load_recipes()

    if args.list:
        if args.json:
            payload = {
                name: {
                    "label": r.label,
                    "description": r.description,
                    "order": r.order,
                    "min_len": r.min_len,
                    "max_len": r.max_len,
                    "corpora": r.corpora,
                }
                for name, r in recipes.items()
            }
            print(json.dumps(payload, indent=2))
        else:
            for name, r in recipes.items():
                blend = ", ".join(f"{k}:{v:.2f}" for k, v in r.corpora.items())
                print(f"{name:22s}  {r.label}")
                print(f"{'':22s}  order={r.order} len={r.min_len}-{r.max_len}  [{blend}]")
        return 0

    targets: List[Tuple[str, str, Mapping[str, float], int, int, int]] = []

    if args.corpora:
        blend = parse_adhoc_corpora(args.corpora)
        targets.append(
            (
                "adhoc",
                f"Ad-hoc blend ({args.corpora})",
                blend,
                args.order if args.order is not None else 3,
                args.min_len if args.min_len is not None else 5,
                args.max_len if args.max_len is not None else 11,
            )
        )
    else:
        selected_names: List[str]
        if args.all:
            selected_names = list(recipes.keys())
        elif args.recipe:
            selected_names = args.recipe
        else:
            parser.print_help()
            return 1

        for name in selected_names:
            if name not in recipes:
                print(f"Unknown recipe '{name}'. Use --list to see available recipes.", file=sys.stderr)
                return 2
            r = recipes[name]
            targets.append(
                (
                    r.name,
                    r.label,
                    r.corpora,
                    args.order if args.order is not None else r.order,
                    args.min_len if args.min_len is not None else r.min_len,
                    args.max_len if args.max_len is not None else r.max_len,
                )
            )

    results: Dict[str, Dict[str, object]] = {}
    for idx, (name, label, corpora_weights, order, min_len, max_len) in enumerate(targets):
        # Derive per-recipe deterministic seed so --all and --recipe stay independent yet reproducible.
        recipe_seed = args.seed if len(targets) == 1 else (args.seed * 1009 + idx * 37)
        names = generate_candidates(
            corpora_weights,
            count=args.count,
            order=order,
            min_len=min_len,
            max_len=max_len,
            seed=recipe_seed,
            allow_real=args.allow_real,
        )
        results[name] = {
            "label": label,
            "order": order,
            "seed": recipe_seed,
            "candidates": names,
        }

    if args.json:
        print(json.dumps(results, indent=2))
    else:
        for name, entry in results.items():
            label = entry["label"]
            names = entry["candidates"]
            print(f"=== {label} [{name}] (order={entry['order']}, seed={entry['seed']}) ===")
            print(", ".join(names))
            print()

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
