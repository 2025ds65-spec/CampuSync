"""Duplicate complaint candidate ranking and synthetic evaluation.

Compares the existing Jaccard token-overlap baseline with TF-IDF cosine similarity
over unigrams and bigrams (sublinear TF, L2-normalized), matching the C# implementation
in server/Services/DuplicateCandidateService.cs.
"""

from __future__ import annotations

import argparse
import json
import math
from collections import Counter
from pathlib import Path
from typing import Any, Sequence

from .dataset import DuplicateCorpusDoc, DuplicateQuery, load_duplicate_eval_dataset
from .text_utils import tokenize

DEFAULT_DUPLICATES_PATH = Path(__file__).resolve().parent.parent / "data" / "synthetic_duplicates.jsonl"


def jaccard_similarity(left: str, right: str) -> float:
    """Exact mirror of ComplaintRecommendationService.Similarity in C#."""
    lt = set(tokenize(left))
    rt = set(tokenize(right))
    if not lt or not rt:
        return 0.0
    return len(lt & rt) / len(lt | rt)


def _extract_ngrams(text: str) -> list[str]:
    tokens = tokenize(text)
    feats = list(tokens)
    for i in range(len(tokens) - 1):
        feats.append(f"{tokens[i]} {tokens[i + 1]}")
    return feats


def tfidf_cosine_rank(
    query_text: str,
    corpus_docs: Sequence[DuplicateCorpusDoc],
    top_k: int = 3,
    min_score: float = 0.08,
) -> list[dict[str, Any]]:
    """Rank eligible non-sensitive docs against query using TF-IDF cosine similarity."""
    all_texts = [query_text] + [doc.combined_text for doc in corpus_docs]
    doc_features = [_extract_ngrams(text) for text in all_texts]
    n_docs = len(all_texts)

    df: Counter[str] = Counter()
    for feats in doc_features:
        for term in set(feats):
            df[term] += 1

    def vectorize(feats: list[str]) -> dict[str, float]:
        tf = Counter(feats)
        vec: dict[str, float] = {}
        for term, count in tf.items():
            # Smoothed sklearn-compatible IDF: ln((1 + N) / (1 + df)) + 1
            idf = math.log((1.0 + n_docs) / (1.0 + df[term])) + 1.0
            vec[term] = (1.0 + math.log(count)) * idf
        norm = math.sqrt(sum(v * v for v in vec.values()))
        if norm > 0:
            for term in vec:
                vec[term] /= norm
        return vec

    q_vec = vectorize(doc_features[0])
    ranked: list[dict[str, Any]] = []
    for doc, feats in zip(corpus_docs, doc_features[1:]):
        d_vec = vectorize(feats)
        score = sum(q_vec[t] * d_vec[t] for t in q_vec if t in d_vec)
        if score >= min_score:
            shared = sorted(
                ((t, q_vec[t] * d_vec[t]) for t in q_vec if t in d_vec),
                key=lambda item: (-item[1], item[0]),
            )
            ranked.append(
                {
                    "id": doc.id,
                    "title": doc.title,
                    "score": round(score, 4),
                    "matched_terms": [t for t, _ in shared[:4]],
                }
            )

    ranked.sort(key=lambda item: (-item["score"], item["id"]))
    return ranked[:top_k]


def jaccard_rank(
    query_text: str,
    corpus_docs: Sequence[DuplicateCorpusDoc],
    top_k: int = 3,
    min_score: float = 0.25,
) -> list[dict[str, Any]]:
    """Baseline ranker mirroring the previous C# threshold (>= 0.25)."""
    ranked: list[dict[str, Any]] = []
    for doc in corpus_docs:
        score = jaccard_similarity(query_text, doc.combined_text)
        if score >= min_score:
            ranked.append({"id": doc.id, "title": doc.title, "score": round(score, 4)})
    ranked.sort(key=lambda item: (-item["score"], item["id"]))
    return ranked[:top_k]


def _score_metrics(
    queries: Sequence[DuplicateQuery],
    predictions: list[list[str]],
) -> dict[str, Any]:
    p1_sum = 0.0
    p3_sum = 0.0
    r3_sum = 0.0
    mrr_sum = 0.0
    queries_with_positives = 0

    for q, ranked_ids in zip(queries, predictions):
        rel = set(q.relevant_doc_ids)
        if not rel:
            continue
        queries_with_positives += 1
        top1 = ranked_ids[:1]
        top3 = ranked_ids[:3]
        hits1 = sum(1 for doc_id in top1 if doc_id in rel)
        hits3 = sum(1 for doc_id in top3 if doc_id in rel)
        p1_sum += hits1 / 1.0
        p3_sum += hits3 / 3.0
        r3_sum += hits3 / len(rel)
        rr = 0.0
        for rank, doc_id in enumerate(top3, start=1):
            if doc_id in rel:
                rr = 1.0 / rank
                break
        mrr_sum += rr

    denom = max(queries_with_positives, 1)
    # Also report negative queries (no expected duplicate) false-positive rate at top-3.
    neg_queries = [q for q in queries if not q.relevant_doc_ids]
    neg_fp = sum(
        1
        for q, ranked_ids in zip(queries, predictions)
        if not q.relevant_doc_ids and len(ranked_ids) > 0
    )

    return {
        "queries_with_duplicates": queries_with_positives,
        "negative_queries": len(neg_queries),
        "precision_at_1": round(p1_sum / denom, 4),
        "precision_at_3": round(p3_sum / denom, 4),
        "recall_at_3": round(r3_sum / denom, 4),
        "mrr_at_3": round(mrr_sum / denom, 4),
        "negative_false_positive_queries": neg_fp,
        "negative_false_positive_rate": round(neg_fp / max(len(neg_queries), 1), 4) if neg_queries else 0.0,
    }


def evaluate_duplicates(
    dataset_path: Path = DEFAULT_DUPLICATES_PATH,
    tfidf_threshold: float = 0.14,
) -> dict[str, Any]:
    """Evaluate Jaccard token overlap vs TF-IDF cosine similarity on synthetic corpus."""
    docs, queries = load_duplicate_eval_dataset(dataset_path)

    jaccard_preds = [
        [item["id"] for item in jaccard_rank(q.combined_text, docs, top_k=3, min_score=0.25)]
        for q in queries
    ]
    tfidf_preds = [
        [item["id"] for item in tfidf_cosine_rank(q.combined_text, docs, top_k=3, min_score=tfidf_threshold)]
        for q in queries
    ]

    return {
        "dataset_path": str(dataset_path.name),
        "is_synthetic": True,
        "corpus_size": len(docs),
        "query_count": len(queries),
        "jaccard_baseline_threshold": 0.25,
        "tfidf_cosine_threshold": tfidf_threshold,
        "jaccard_baseline": _score_metrics(queries, jaccard_preds),
        "tfidf_cosine": _score_metrics(queries, tfidf_preds),
        "limitations": [
            "Evaluation uses a small synthetic duplicate set and is NOT production evidence.",
            "TF-IDF cosine similarity improves weighting of rare terms and bigrams but still misses pure synonyms without shared terms (unlike dense embeddings).",
            "Candidates are suggestions only; automatic merging is strictly prohibited.",
        ],
    }


def main() -> None:
    parser = argparse.ArgumentParser(description="Evaluate duplicate candidate ranking.")
    parser.add_argument("--dataset", type=Path, default=DEFAULT_DUPLICATES_PATH)
    parser.add_argument("--tfidf-threshold", type=float, default=0.14)
    parser.add_argument("--out", type=Path, default=None)
    args = parser.parse_args()

    result = evaluate_duplicates(args.dataset, tfidf_threshold=args.tfidf_threshold)
    print(json.dumps(result, indent=2))
    if args.out is not None:
        args.out.parent.mkdir(parents=True, exist_ok=True)
        args.out.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
