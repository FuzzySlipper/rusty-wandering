"""Unit tests for the Wandering Years Markov place-name authoring tool."""

from __future__ import annotations

import json
import unittest
from pathlib import Path

import namegen


class NamegenTests(unittest.TestCase):
    def test_all_recipes_load_and_generate_clean_unique_candidates(self) -> None:
        recipes = namegen.load_recipes()
        self.assertGreaterEqual(len(recipes), 10)
        real_words = namegen.load_all_corpus_words()
        self.assertGreater(len(real_words), 800)

        for name, recipe in recipes.items():
            with self.subTest(recipe=name):
                names = namegen.generate_candidates(
                    recipe.corpora,
                    count=15,
                    order=recipe.order,
                    min_len=recipe.min_len,
                    max_len=recipe.max_len,
                    seed=101,
                )
                self.assertEqual(len(names), 15, f"Recipe '{name}' produced too few names")
                self.assertEqual(len(set(names)), len(names), f"Recipe '{name}' produced duplicates")
                for candidate in names:
                    self.assertTrue(candidate.isascii(), candidate)
                    self.assertTrue(candidate[0].isupper(), candidate)
                    self.assertTrue(candidate[1:].islower(), candidate)
                    self.assertGreaterEqual(len(candidate), recipe.min_len, candidate)
                    self.assertLessEqual(len(candidate), recipe.max_len, candidate)
                    self.assertNotIn(candidate.lower(), real_words, candidate)
                    self.assertTrue(namegen.is_pronounceable(candidate.lower()), candidate)

    def test_deterministic_with_same_seed(self) -> None:
        recipes = namegen.load_recipes()
        r = recipes["beryl_isles_han"]
        a = namegen.generate_candidates(r.corpora, count=12, order=r.order, seed=77)
        b = namegen.generate_candidates(r.corpora, count=12, order=r.order, seed=77)
        c = namegen.generate_candidates(r.corpora, count=12, order=r.order, seed=78)
        self.assertEqual(a, b)
        self.assertNotEqual(a, c)

    def test_adhoc_corpora_parser(self) -> None:
        parsed = namegen.parse_adhoc_corpora("han_imperial_places:0.7, khmer_se_asia_places:0.3")
        self.assertAlmostEqual(parsed["han_imperial_places"], 0.7)
        self.assertAlmostEqual(parsed["khmer_se_asia_places"], 0.3)

    def test_cli_json_output(self) -> None:
        import io
        from contextlib import redirect_stdout

        buf = io.StringIO()
        with redirect_stdout(buf):
            rc = namegen.main(["--recipe", "sluicers", "--count", "8", "--seed", "5", "--json"])
        self.assertEqual(rc, 0)
        data = json.loads(buf.getvalue())
        self.assertIn("sluicers", data)
        self.assertEqual(len(data["sluicers"]["candidates"]), 8)

    def test_corpora_files_are_clean_ascii(self) -> None:
        for path in sorted(namegen.CORPORA_DIR.glob("*.txt")):
            with self.subTest(corpus=path.name):
                text = path.read_text(encoding="utf-8")
                self.assertTrue(text.isascii(), f"Non-ASCII characters found in {path.name}")
                tokens = namegen.load_corpus(path.stem)
                self.assertGreaterEqual(len(tokens), 100, f"Corpus {path.name} unexpectedly small")


if __name__ == "__main__":
    unittest.main()
