import importlib.util
import json
from pathlib import Path
import unittest


path = Path(__file__).resolve().parents[1] / "scripts" / "compare-theming-scroll.py"
spec = importlib.util.spec_from_file_location("theming_scroll", path)
scroll = importlib.util.module_from_spec(spec)
spec.loader.exec_module(scroll)


def sample(p95=16.0, frame_bytes=128):
    return {
        "surface": "reader", "profile": "standard", "variant": "Dark", "widthDip": 900.0,
        "heightDip": 640.0, "scale": 1.5, "samples": 90, "stepDip": 48.0, "actualDistanceDip": 4320.0,
        "frameMs": [p95] * 90, "uiBytesPerFrame": [frame_bytes] * 90, "p95Ms": p95,
        "uiBytes": frame_bytes * 90,
    }


class ScrollComparisonTests(unittest.TestCase):
    def test_detects_an_increase_in_every_candidate_run(self):
        baseline = [sample(p95) for p95 in (16.1, 16.3, 16.5, 16.0, 16.2)]
        candidate = [sample(row["p95Ms"] + 0.1, 129) for row in baseline]
        result = scroll.compare(baseline, candidate)
        self.assertTrue(result["p95Ms"]["regression"])
        self.assertTrue(result["uiBytes"]["regression"])
        self.assertEqual([90] * 5, result["uiBytes"]["pairedDeltas"])

    def test_mixed_timing_noise_does_not_hide_repeated_allocation_growth(self):
        baseline = [sample()] * 5
        candidate = [sample(p95, 129) for p95 in (16.1, 15.9, 15.95, 16.0, 16.2)]
        result = scroll.compare(baseline, candidate)
        self.assertFalse(result["p95Ms"]["regression"])
        self.assertTrue(result["uiBytes"]["regression"])

    def test_requires_matching_geometry_and_an_unclipped_trajectory(self):
        for field in ("widthDip", "heightDip", "stepDip", "actualDistanceDip", "scale"):
            with self.subTest(field=field), self.assertRaises(ValueError):
                scroll.compare([sample()], [sample() | {field: 2}])
        record = sample() | {"actualDistanceDip": 2000}
        with self.assertRaisesRegex(ValueError, "trajectory"):
            scroll.read_samples("SMOKE PASS:\n" + scroll.PREFIX + json.dumps(record), "reader", 1.5, {"standard"})

    def test_rejects_missing_profiles_and_disagreement_with_raw_samples(self):
        text = "SMOKE PASS:\n" + scroll.PREFIX + json.dumps(sample())
        self.assertEqual({"standard": sample()}, scroll.read_samples(text, "reader", 1.5, {"standard"}))
        with self.assertRaisesRegex(ValueError, "Expected"):
            scroll.read_samples(text, "reader", 1.5, {"standard", "density-80"})
        with self.assertRaisesRegex(ValueError, "raw data"):
            scroll.read_samples("SMOKE PASS:\n" + scroll.PREFIX + json.dumps(sample() | {"uiBytes": 1}),
                                "reader", 1.5, {"standard"})


if __name__ == "__main__":
    unittest.main()
