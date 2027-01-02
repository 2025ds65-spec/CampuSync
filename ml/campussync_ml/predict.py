"""CLI prediction helper using the trained joblib artifact."""

from __future__ import annotations

import argparse
import json
from pathlib import Path

import joblib
import numpy as np

from . import MODEL_VERSION

DEFAULT_MODEL_PATH = Path(__file__).resolve().parent.parent / "artifacts" / "category_model.joblib"
DEFAULT_META_PATH = Path(__file__).resolve().parent.parent / "artifacts" / "category_model.json"


def predict_category(title: str, body: str, model_path: Path = DEFAULT_MODEL_PATH) -> dict:
    pipeline = joblib.load(model_path)
    text = f"{title} {body}".strip()
    proba = pipeline.predict_proba([text])[0]
    classes = list(pipeline.classes_)
    best_idx = int(np.argmax(proba))
    category = str(classes[best_idx])
    confidence = float(proba[best_idx])

    vectorizer = pipeline.named_steps["tfidf"]
    clf = pipeline.named_steps["clf"]
    vec = vectorizer.transform([text])
    feature_names = vectorizer.get_feature_names_out()
    row_coef = clf.coef_[best_idx]

    contributions = []
    for col_idx, val in zip(vec.indices, vec.data):
        score = float(val * row_coef[col_idx])
        if score > 0:
            contributions.append((str(feature_names[col_idx]), score))
    contributions.sort(key=lambda item: (-item[1], item[0]))

    threshold = 0.25
    meta_candidate = model_path.with_suffix(".json")
    meta_path = meta_candidate if meta_candidate.exists() else DEFAULT_META_PATH
    if meta_path.exists():
        meta = json.loads(meta_path.read_text(encoding="utf-8"))
        threshold = float(meta.get("confidenceThreshold", threshold))

    return {
        "category": category,
        "confidence": round(confidence, 6),
        "modelVersion": MODEL_VERSION,
        "belowThreshold": confidence < threshold,
        "confidenceThreshold": threshold,
        "topTerms": [term for term, _ in contributions[:5]],
        "probabilities": {str(c): round(float(p), 6) for c, p in zip(classes, proba)},
    }


def main() -> None:
    parser = argparse.ArgumentParser(description="Run category prediction with trained model.")
    parser.add_argument("--title", required=True)
    parser.add_argument("--body", required=True)
    parser.add_argument("--model", type=Path, default=DEFAULT_MODEL_PATH)
    args = parser.parse_args()
    print(json.dumps(predict_category(args.title, args.body, args.model), indent=2))


if __name__ == "__main__":
    main()
