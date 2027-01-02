"""Unit tests for CampuSync synthetic ML dataset, training, duplicates, and SQL export."""

from __future__ import annotations

import json
import tempfile
import unittest
from pathlib import Path

import numpy as np

from campussync_ml import DATASET_VERSION, MODEL_VERSION
from campussync_ml.dataset import (
    deterministic_split,
    load_complaints_dataset,
    load_duplicate_eval_dataset,
)
from campussync_ml.duplicates import (
    DEFAULT_DUPLICATES_PATH,
    evaluate_duplicates,
    tfidf_cosine_rank,
)
from campussync_ml.export_seed_sql import generate_seed_sql
from campussync_ml.predict import predict_category
from campussync_ml.taxonomy import CATEGORIES
from campussync_ml.text_utils import find_pii_or_sensitive_violations, normalize_text
from campussync_ml.train import (
    DEFAULT_ARTIFACTS_DIR,
    DEFAULT_DATASET_PATH,
    _examples_sha256,
    train_and_evaluate,
)


class DatasetValidationTests(unittest.TestCase):
    def test_synthetic_complaints_dataset_is_valid_and_balanced(self) -> None:
        examples = load_complaints_dataset(DEFAULT_DATASET_PATH)
        self.assertEqual(len(examples), 260)
        counts = {cat: sum(1 for ex in examples if ex.category == cat) for cat in CATEGORIES}
        for cat, count in counts.items():
            self.assertEqual(count, 20, f"Expected 20 examples for {cat}")
            self.assertTrue(all(ex.provenance == "synthetic" and ex.is_synthetic and not ex.is_sensitive for ex in examples))

    def test_rejects_string_boolean_and_sensitive_content(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            bad_path = Path(tmp) / "bad.jsonl"
            bad_row = {
                "id": "bad-01",
                "category": "Academics",
                "title": "Course syllabus missing",
                "body": "The weekly reading plan is still missing from the portal.",
                "provenance": "synthetic",
                "is_synthetic": "false",
                "is_sensitive": False,
            }
            bad_path.write_text(json.dumps(bad_row) + "\n", encoding="utf-8")
            with self.assertRaises(ValueError):
                load_complaints_dataset(bad_path)

    def test_pii_and_sensitive_guard_detects_violations(self) -> None:
        self.assertTrue(find_pii_or_sensitive_violations("Contact student@example.edu for help"))
        self.assertTrue(find_pii_or_sensitive_violations("Roll 2024-CS-101 submitted"))
        self.assertTrue(find_pii_or_sensitive_violations("Call +92 300 1234567"))
        self.assertTrue(find_pii_or_sensitive_violations("Report of harassment near gate"))
        self.assertEqual(find_pii_or_sensitive_violations("Elevator in main block is stuck"), [])

    def test_normalize_text_matches_case_insensitive_wifi(self) -> None:
        for variant in ("wi-fi", "Wi-Fi", "WI-FI", "Wi-fi", "wI-fI"):
            self.assertEqual(normalize_text(f"{variant} outage"), "wifi outage")

    def test_duplicate_eval_dataset_validates_cleanly(self) -> None:
        docs, queries = load_duplicate_eval_dataset(DEFAULT_DUPLICATES_PATH)
        self.assertEqual(len(docs), 36)
        self.assertEqual(len(queries), 24)

    def test_duplicate_eval_rejects_missing_is_synthetic_and_bad_record_type(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            bad_path = Path(tmp) / "dup_bad.jsonl"
            bad_path.write_text(
                json.dumps({"record_type": "record_type_skip", "is_synthetic": True}) + "\n",
                encoding="utf-8",
            )
            with self.assertRaises(ValueError):
                load_duplicate_eval_dataset(bad_path)

            missing_syn = Path(tmp) / "dup_missing_syn.jsonl"
            missing_syn.write_text(
                json.dumps(
                    {
                        "record_type": "query",
                        "id": "q1",
                        "expected_category": "Library",
                        "title": "Quiet floor noise",
                        "body": "Loud calls inside the silent reading room.",
                        "relevant_doc_ids": [],
                    }
                )
                + "\n",
                encoding="utf-8",
            )
            with self.assertRaises(ValueError):
                load_duplicate_eval_dataset(missing_syn)


class TrainingAndArtifactTests(unittest.TestCase):
    def test_deterministic_split_is_order_independent(self) -> None:
        examples = load_complaints_dataset(DEFAULT_DATASET_PATH)
        split_a = deterministic_split(examples, random_state=42)
        split_b = deterministic_split(list(reversed(examples)), random_state=42)
        self.assertEqual(
            [[ex.id for ex in part] for part in split_a],
            [[ex.id for ex in part] for part in split_b],
        )
        self.assertEqual(tuple(len(part) for part in split_a), (156, 52, 52))

    def test_training_is_reproducible(self) -> None:
        run_a = train_and_evaluate(random_state=42, write_artifacts=False)
        run_b = train_and_evaluate(random_state=42, write_artifacts=False)
        self.assertEqual(run_a, run_b)
        self.assertEqual(run_a["model_version"], MODEL_VERSION)
        self.assertEqual(run_a["dataset_version"], DATASET_VERSION)

    def test_examples_sha256_is_order_independent(self) -> None:
        examples = load_complaints_dataset(DEFAULT_DATASET_PATH)
        self.assertEqual(_examples_sha256(examples), _examples_sha256(list(reversed(examples))))

    def test_exported_json_matches_joblib_prediction(self) -> None:
        model_path = DEFAULT_ARTIFACTS_DIR / "category_model.joblib"
        json_path = DEFAULT_ARTIFACTS_DIR / "category_model.json"
        if not model_path.exists() or not json_path.exists():
            self.skipTest("Model artifacts not generated yet.")

        title = "Eduroam keeps disconnecting in lab"
        body = "Laptops lose wireless authentication on the third floor."
        py_pred = predict_category(title, body, model_path)

        payload = json.loads(json_path.read_text(encoding="utf-8"))
        self.assertEqual(payload["schemaVersion"], 1)
        self.assertTrue(payload["isSyntheticTrainingData"])
        self.assertEqual(py_pred["modelVersion"], payload["modelVersion"])

        # Manual sparse TF-IDF + linear softmax matching C# ComplaintCategoryModelService.
        from collections import Counter
        from campussync_ml.text_utils import tokenize

        tokens = tokenize(f"{title} {body}")
        counts: Counter[str] = Counter(tokens)
        for idx in range(len(tokens) - 1):
            counts[f"{tokens[idx]} {tokens[idx + 1]}"] += 1

        vocab_idx = {term: i for i, term in enumerate(payload["vocabulary"])}
        vec = np.zeros(len(vocab_idx), dtype=np.float64)
        for term, cnt in counts.items():
            if term in vocab_idx:
                i = vocab_idx[term]
                tf = (1.0 + np.log(cnt)) if payload["sublinearTf"] else float(cnt)
                vec[i] = tf * payload["idf"][i]
        norm = np.linalg.norm(vec)
        if norm > 0:
            vec /= norm

        scores = np.asarray(payload["coef"], dtype=np.float64) @ vec + np.asarray(payload["intercept"], dtype=np.float64)
        scores -= scores.max()
        probs = np.exp(scores) / np.exp(scores).sum()
        best_idx = int(np.argmax(probs))

        self.assertEqual(payload["classes"][best_idx], py_pred["category"])
        self.assertAlmostEqual(float(probs[best_idx]), py_pred["confidence"], places=5)

    def test_predict_uses_sibling_metadata_file(self) -> None:
        model_path = DEFAULT_ARTIFACTS_DIR / "category_model.joblib"
        if not model_path.exists():
            self.skipTest("Model artifact not generated yet.")
        with tempfile.TemporaryDirectory() as tmp:
            tmp_model = Path(tmp) / "custom_model.joblib"
            tmp_model.write_bytes(model_path.read_bytes())
            tmp_meta = tmp_model.with_suffix(".json")
            tmp_meta.write_text(json.dumps({"confidenceThreshold": 0.99}), encoding="utf-8")
            result = predict_category("Eduroam wifi outage", "Campus network is down in lab.", tmp_model)
            self.assertEqual(result["confidenceThreshold"], 0.99)
            self.assertTrue(result["belowThreshold"])


class DuplicateAndSeedTests(unittest.TestCase):
    def test_duplicate_evaluation_reports_expected_structure(self) -> None:
        report = evaluate_duplicates(DEFAULT_DUPLICATES_PATH, tfidf_threshold=0.14)
        self.assertTrue(report["is_synthetic"])
        self.assertEqual(report["corpus_size"], 36)
        self.assertEqual(report["query_count"], 24)
        self.assertEqual(report["tfidf_cosine"]["negative_false_positive_queries"], 0)
        self.assertGreaterEqual(report["tfidf_cosine"]["recall_at_3"], 0.0)

    def test_tfidf_cosine_rank_returns_matched_terms(self) -> None:
        docs, _ = load_duplicate_eval_dataset(DEFAULT_DUPLICATES_PATH)
        ranked = tfidf_cosine_rank("Eduroam wireless keeps dropping third floor lab", docs, top_k=3, min_score=0.14)
        self.assertTrue(ranked)
        self.assertEqual(ranked[0]["id"], "dup-doc-01")
        self.assertTrue(ranked[0]["matched_terms"])

    def test_sql_seed_export_is_idempotent_and_isolated(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            sql_a = Path(tmp) / "seed_a.sql"
            sql_b = Path(tmp) / "seed_b.sql"
            count_a = generate_seed_sql(DEFAULT_DATASET_PATH, sql_a, random_state=42)
            count_b = generate_seed_sql(DEFAULT_DATASET_PATH, sql_b, random_state=42)
            self.assertEqual(count_a, 260)
            self.assertEqual(count_b, 260)
            text_a = sql_a.read_text(encoding="utf-8")
            text_b = sql_b.read_text(encoding="utf-8")
            self.assertEqual(text_a, text_b)
            self.assertIn("INSERT INTO ml_training_examples", text_a)
            self.assertIn("ON CONFLICT (id) DO UPDATE SET", text_a)
            self.assertNotIn("INSERT INTO posts", text_a)
            self.assertNotIn("INSERT INTO accounts", text_a)


if __name__ == "__main__":
    unittest.main()
