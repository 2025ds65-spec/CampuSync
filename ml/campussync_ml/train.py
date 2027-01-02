"""Reproducible training, evaluation, and artifact export for category classification."""

from __future__ import annotations

import argparse
import hashlib
import json
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import joblib
import numpy as np
from sklearn.feature_extraction.text import TfidfVectorizer
from sklearn.linear_model import LogisticRegression
from sklearn.metrics import accuracy_score, classification_report, confusion_matrix, f1_score
from sklearn.pipeline import Pipeline

from . import DATASET_VERSION, MODEL_VERSION
from .baselines import MajorityBaseline, keyword_predict
from .dataset import (
    ComplaintExample,
    deterministic_split,
    load_complaints_dataset,
    load_complaints_dataset_from_database,
)
from .taxonomy import CATEGORIES
from .text_utils import tokenize

DEFAULT_DATASET_PATH = Path(__file__).resolve().parent.parent / "data" / "synthetic_complaints.jsonl"
DEFAULT_ARTIFACTS_DIR = Path(__file__).resolve().parent.parent / "artifacts"


def build_pipeline(c_value: float = 2.0) -> Pipeline:
    """Build deterministic TF-IDF (word 1-2 grams) + Logistic Regression pipeline."""
    vectorizer = TfidfVectorizer(
        tokenizer=tokenize,
        preprocessor=None,
        token_pattern=None,
        lowercase=False,
        ngram_range=(1, 2),
        sublinear_tf=True,
        min_df=1,
        norm="l2",
    )
    classifier = LogisticRegression(
        C=c_value,
        max_iter=2000,
        random_state=42,
        solver="lbfgs",
        class_weight="balanced",
    )
    return Pipeline([("tfidf", vectorizer), ("clf", classifier)])


def _dataset_sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def _examples_sha256(examples: list[ComplaintExample]) -> str:
    canonical = [
        {
            "id": ex.id,
            "title": ex.title,
            "body": ex.body,
            "category": ex.category,
            "provenance": ex.provenance,
            "split": ex.split,
        }
        for ex in sorted(examples, key=lambda item: item.id)
    ]
    payload = json.dumps(canonical, sort_keys=True, separators=(",", ":")).encode("utf-8")
    return hashlib.sha256(payload).hexdigest()


def _select_hyperparameters(
    train_items: list[ComplaintExample],
    val_items: list[ComplaintExample],
) -> tuple[float, float, list[dict[str, Any]], list[dict[str, Any]]]:
    """Select C and confidence threshold using the validation split only."""
    x_train = [item.combined_text for item in train_items]
    y_train = [item.category for item in train_items]
    x_val = [item.combined_text for item in val_items]
    y_val = [item.category for item in val_items]

    c_candidates = (0.5, 1.0, 2.0, 4.0, 8.0)
    c_results: list[dict[str, Any]] = []
    best_c = c_candidates[0]
    best_macro = -1.0
    best_pipeline: Pipeline | None = None

    for c_val in c_candidates:
        pipe = build_pipeline(c_value=c_val)
        pipe.fit(x_train, y_train)
        preds = pipe.predict(x_val)
        macro = float(f1_score(y_val, preds, labels=list(CATEGORIES), average="macro", zero_division=0))
        acc = float(accuracy_score(y_val, preds))
        c_results.append({"C": c_val, "val_macro_f1": round(macro, 4), "val_accuracy": round(acc, 4)})
        if macro > best_macro:
            best_macro = macro
            best_c = c_val
            best_pipeline = pipe

    assert best_pipeline is not None
    proba = best_pipeline.predict_proba(x_val)
    classes = list(best_pipeline.classes_)
    confidences = proba.max(axis=1)
    pred_labels = [classes[idx] for idx in proba.argmax(axis=1)]
    correct = np.array([p == t for p, t in zip(pred_labels, y_val)], dtype=bool)

    threshold_sweep: list[dict[str, Any]] = []
    for thr in (0.15, 0.20, 0.25, 0.30, 0.35, 0.40):
        mask = confidences >= thr
        coverage = float(mask.mean())
        selective_acc = float(correct[mask].mean()) if mask.any() else 0.0
        threshold_sweep.append(
            {
                "threshold": thr,
                "val_coverage": round(coverage, 4),
                "val_selective_accuracy": round(selective_acc, 4),
                "accepted_count": int(mask.sum()),
                "total_val": len(y_val),
            }
        )

    # Pick the validation 25th percentile, giving roughly 75% coverage while
    # still abstaining on the least-confident suggestions. The previous fixed
    # 0.20 fallback yielded 0% held-out coverage for this 13-class model.
    selected_threshold = float(np.quantile(confidences, 0.25, method="linear"))
    selected_threshold = round(max(0.0, min(selected_threshold, 1.0)), 4)
    actual = float((confidences >= selected_threshold).mean())
    threshold_sweep.append(
        {
            "threshold": selected_threshold,
            "val_coverage": round(actual, 4),
            "val_selective_accuracy": round(
                float(correct[confidences >= selected_threshold].mean()), 4
            ),
            "accepted_count": int((confidences >= selected_threshold).sum()),
            "total_val": len(y_val),
            "selected": True,
        }
    )

    return best_c, selected_threshold, c_results, threshold_sweep


def _evaluate_predictions(
    y_true: list[str],
    y_pred: list[str],
) -> dict[str, Any]:
    report = classification_report(
        y_true,
        y_pred,
        labels=list(CATEGORIES),
        output_dict=True,
        zero_division=0,
    )
    per_class = {
        cat: {
            "precision": round(float(report[cat]["precision"]), 4),
            "recall": round(float(report[cat]["recall"]), 4),
            "f1": round(float(report[cat]["f1-score"]), 4),
            "support": int(report[cat]["support"]),
        }
        for cat in CATEGORIES
    }
    matrix = confusion_matrix(y_true, y_pred, labels=list(CATEGORIES)).tolist()
    return {
        "accuracy": round(float(accuracy_score(y_true, y_pred)), 4),
        "macro_f1": round(
            float(f1_score(y_true, y_pred, labels=list(CATEGORIES), average="macro", zero_division=0)),
            4,
        ),
        "weighted_f1": round(
            float(f1_score(y_true, y_pred, labels=list(CATEGORIES), average="weighted", zero_division=0)),
            4,
        ),
        "per_class": per_class,
        "confusion_matrix_labels": list(CATEGORIES),
        "confusion_matrix": matrix,
    }


def export_portable_json(
    pipeline: Pipeline,
    out_path: Path,
    *,
    confidence_threshold: float,
    dataset_sha256: str,
    selected_c: float,
    test_metrics: dict[str, Any],
    random_state: int,
) -> dict[str, Any]:
    """Export fitted sklearn TF-IDF + LogisticRegression weights to portable JSON."""
    vectorizer: TfidfVectorizer = pipeline.named_steps["tfidf"]
    clf: LogisticRegression = pipeline.named_steps["clf"]

    # Order vocabulary deterministically by index.
    ordered_vocab = sorted(vectorizer.vocabulary_.items(), key=lambda item: item[1])
    terms = [term for term, _ in ordered_vocab]
    idf = [round(float(vectorizer.idf_[idx]), 10) for _, idx in ordered_vocab]
    classes = [str(c) for c in clf.classes_]
    coef = [[round(float(w), 10) for w in row] for row in clf.coef_]
    intercept = [round(float(b), 10) for b in clf.intercept_]

    payload = {
        "schemaVersion": 1,
        "modelVersion": MODEL_VERSION,
        "datasetVersion": DATASET_VERSION,
        "datasetSha256": dataset_sha256,
        "trainedAtUtc": "deterministic",
        "isSyntheticTrainingData": True,
        "randomState": random_state,
        "selectedC": selected_c,
        "confidenceThreshold": confidence_threshold,
        "ngramRange": list(vectorizer.ngram_range),
        "sublinearTf": bool(vectorizer.sublinear_tf),
        "norm": vectorizer.norm,
        "classes": classes,
        "vocabulary": terms,
        "idf": idf,
        "coef": coef,
        "intercept": intercept,
        "heldOutTestSummary": {
            "accuracy": test_metrics["accuracy"],
            "macroF1": test_metrics["macro_f1"],
            "weightedF1": test_metrics["weighted_f1"],
        },
        "limitations": [
            "Trained exclusively on clearly synthetic labeled examples, not real student complaints.",
            "Held-out scores reflect synthetic distribution only and must not be claimed as production accuracy.",
            "Suggestions only; never determines urgency, validity, guilt, outcome, or formal routing.",
        ],
    }
    out_path.write_text(json.dumps(payload, indent=2, sort_keys=False) + "\n", encoding="utf-8")
    return payload


def train_and_evaluate(
    dataset_path: Path = DEFAULT_DATASET_PATH,
    artifacts_dir: Path = DEFAULT_ARTIFACTS_DIR,
    random_state: int = 42,
    write_artifacts: bool = True,
    from_database: bool = False,
) -> dict[str, Any]:
    """Run full reproducible training, baseline comparison, and evaluation."""
    examples = (
        load_complaints_dataset_from_database()
        if from_database
        else load_complaints_dataset(dataset_path)
    )
    train_items, val_items, test_items = deterministic_split(examples, random_state=random_state)

    best_c, threshold, c_results, threshold_sweep = _select_hyperparameters(train_items, val_items)

    # Fit final model on train split only (never leaking test split); keep val honest for selection.
    x_train = [item.combined_text for item in train_items]
    y_train = [item.category for item in train_items]
    x_test = [item.combined_text for item in test_items]
    y_test = [item.category for item in test_items]

    model = build_pipeline(c_value=best_c)
    model.fit(x_train, y_train)

    # Predictions on held-out test set.
    ml_preds = list(model.predict(x_test))
    ml_proba = model.predict_proba(x_test)
    ml_conf = ml_proba.max(axis=1)

    majority = MajorityBaseline().fit(y_train)
    majority_preds = majority.predict(len(y_test))

    keyword_preds = [keyword_predict(item.title, item.body)[0] for item in test_items]

    ml_metrics = _evaluate_predictions(y_test, ml_preds)
    majority_metrics = _evaluate_predictions(y_test, majority_preds)
    keyword_metrics = _evaluate_predictions(y_test, keyword_preds)

    # Coverage & accuracy at chosen threshold on held-out test set.
    accepted_mask = ml_conf >= threshold
    accepted_count = int(accepted_mask.sum())
    if accepted_count > 0:
        selective_correct = sum(
            1 for p, t, ok in zip(ml_preds, y_test, accepted_mask) if ok and p == t
        )
        selective_accuracy = round(selective_correct / accepted_count, 4)
    else:
        selective_accuracy = 0.0

    # Combined fallback on held-out test set: ML if >= threshold else keyword rule.
    hybrid_preds = [
        p if ok else kw
        for p, ok, kw in zip(ml_preds, accepted_mask, keyword_preds)
    ]
    hybrid_metrics = _evaluate_predictions(y_test, hybrid_preds)

    split_counts = {
        "total": len(examples),
        "train": len(train_items),
        "val": len(val_items),
        "test": len(test_items),
        "per_category_total": {cat: Counter(e.category for e in examples)[cat] for cat in CATEGORIES},
        "per_category_test": {cat: Counter(e.category for e in test_items)[cat] for cat in CATEGORIES},
    }

    dataset_hash = _examples_sha256(examples) if from_database else _dataset_sha256(dataset_path)
    report: dict[str, Any] = {
        "model_version": MODEL_VERSION,
        "dataset_version": DATASET_VERSION,
        "dataset_sha256": dataset_hash,
        "evaluated_at_note": "Deterministic run on held-out synthetic test split",
        "is_synthetic": True,
        "source": "postgresql:ml_training_examples" if from_database else "synthetic-jsonl",
        "random_state": random_state,
        "selected_C": best_c,
        "confidence_threshold": threshold,
        "split_counts": split_counts,
        "validation_c_sweep": c_results,
        "validation_threshold_sweep": threshold_sweep,
        "held_out_test": {
            "majority_baseline": {
                "majority_label": majority.majority_label_,
                "accuracy": majority_metrics["accuracy"],
                "macro_f1": majority_metrics["macro_f1"],
                "weighted_f1": majority_metrics["weighted_f1"],
            },
            "keyword_baseline": keyword_metrics,
            "tfidf_logreg": ml_metrics,
            "tfidf_logreg_at_threshold": {
                "threshold": threshold,
                "coverage": round(accepted_count / len(y_test), 4),
                "accepted_count": accepted_count,
                "abstained_count": len(y_test) - accepted_count,
                "total_test": len(y_test),
                "selective_accuracy": selective_accuracy,
            },
            "ml_with_keyword_fallback": {
                "accuracy": hybrid_metrics["accuracy"],
                "macro_f1": hybrid_metrics["macro_f1"],
                "weighted_f1": hybrid_metrics["weighted_f1"],
            },
        },
        "limitations": [
            "All training and evaluation examples are clearly synthetic; real student phrasing, slang, typos, and multilingual (e.g., Urdu/Roman Urdu) complaints are not represented.",
            "TF-IDF + Logistic Regression uses bag-of-ngrams features and cannot perform deep semantic reasoning or reliably interpret sarcasm or negation.",
            "No sensitive or protected complaints are included; sensitive cases must remain outside ML training, duplicate matching, and broad analytics.",
            "Held-out accuracy and macro-F1 measure generalization within the synthetic dataset only and are not production performance claims.",
            "Model predictions are strictly optional suggestions; human students and staff retain full control over category selection, priority, routing, and resolution.",
        ],
    }

    if write_artifacts:
        artifacts_dir.mkdir(parents=True, exist_ok=True)
        joblib.dump(model, artifacts_dir / "category_model.joblib")
        export_portable_json(
            model,
            artifacts_dir / "category_model.json",
            confidence_threshold=threshold,
            dataset_sha256=dataset_hash,
            selected_c=best_c,
            test_metrics=ml_metrics,
            random_state=random_state,
        )
        # Keep timestamp out of deterministic metric fields; record separately if needed.
        metrics_out = dict(report)
        metrics_out["generated_at_utc"] = datetime.now(timezone.utc).isoformat()
        (artifacts_dir / "evaluation_report.json").write_text(
            json.dumps(metrics_out, indent=2) + "\n",
            encoding="utf-8",
        )

    return report


def main() -> None:
    parser = argparse.ArgumentParser(description="Train and evaluate CampuSync complaint category model.")
    parser.add_argument("--dataset", type=Path, default=DEFAULT_DATASET_PATH)
    parser.add_argument("--artifacts-dir", type=Path, default=DEFAULT_ARTIFACTS_DIR)
    parser.add_argument("--random-state", type=int, default=42)
    parser.add_argument(
        "--from-database",
        action="store_true",
        help="Train from synthetic-v1 rows in ml_training_examples using PG* environment variables.",
    )
    args = parser.parse_args()

    report = train_and_evaluate(
        dataset_path=args.dataset,
        artifacts_dir=args.artifacts_dir,
        random_state=args.random_state,
        write_artifacts=True,
        from_database=args.from_database,
    )
    ml = report["held_out_test"]["tfidf_logreg"]
    kw = report["held_out_test"]["keyword_baseline"]
    maj = report["held_out_test"]["majority_baseline"]
    thr = report["held_out_test"]["tfidf_logreg_at_threshold"]
    print(f"Dataset total={report['split_counts']['total']} "
          f"(train={report['split_counts']['train']}, val={report['split_counts']['val']}, test={report['split_counts']['test']})")
    print(f"Selected C={report['selected_C']}, confidence_threshold={report['confidence_threshold']}")
    print(f"Majority baseline : acc={maj['accuracy']:.4f}, macro_f1={maj['macro_f1']:.4f}")
    print(f"Keyword baseline  : acc={kw['accuracy']:.4f}, macro_f1={kw['macro_f1']:.4f}")
    print(f"TF-IDF + LogReg   : acc={ml['accuracy']:.4f}, macro_f1={ml['macro_f1']:.4f}, weighted_f1={ml['weighted_f1']:.4f}")
    print(f"At threshold {thr['threshold']}: coverage={thr['coverage']:.4f} ({thr['accepted_count']}/{thr['total_test']}), selective_acc={thr['selective_accuracy']:.4f}")


if __name__ == "__main__":
    main()
