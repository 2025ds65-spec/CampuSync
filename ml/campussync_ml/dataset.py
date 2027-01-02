"""Dataset loading, strict validation, and deterministic splitting."""

from __future__ import annotations

import json
import csv
import io
import os
import shutil
import subprocess
from collections import Counter
from dataclasses import dataclass
from pathlib import Path
from typing import Sequence

from sklearn.model_selection import train_test_split

from . import DATASET_VERSION
from .taxonomy import ALLOWED_PROVENANCE, ALLOWED_SPLITS, CATEGORY_SET, CATEGORIES
from .text_utils import find_pii_or_sensitive_violations


@dataclass(frozen=True)
class ComplaintExample:
    id: str
    title: str
    body: str
    category: str
    provenance: str
    is_synthetic: bool
    is_sensitive: bool
    split: str | None = None

    @property
    def combined_text(self) -> str:
        return f"{self.title} {self.body}".strip()


@dataclass(frozen=True)
class DuplicateCorpusDoc:
    id: str
    title: str
    body: str
    category: str

    @property
    def combined_text(self) -> str:
        return f"{self.title} {self.body}".strip()


@dataclass(frozen=True)
class DuplicateQuery:
    id: str
    title: str
    body: str
    expected_category: str
    relevant_doc_ids: tuple[str, ...]
    note: str = ""

    @property
    def combined_text(self) -> str:
        return f"{self.title} {self.body}".strip()


def load_complaints_dataset(path: Path) -> list[ComplaintExample]:
    """Load and validate JSONL complaint examples."""
    if not path.exists():
        raise FileNotFoundError(f"Dataset file not found: {path}")

    examples: list[ComplaintExample] = []
    seen_ids: set[str] = set()
    seen_texts: set[str] = set()

    with path.open("r", encoding="utf-8") as handle:
        for line_no, raw in enumerate(handle, start=1):
            line = raw.strip()
            if not line:
                continue
            row = json.loads(line)
            for required in ("id", "title", "body", "category", "provenance", "is_synthetic", "is_sensitive"):
                if required not in row:
                    raise ValueError(f"Line {line_no}: missing required field '{required}'")

            ex_id = str(row["id"]).strip()
            title = str(row["title"]).strip()
            body = str(row["body"]).strip()
            category = str(row["category"]).strip()
            provenance = str(row["provenance"]).strip()
            raw_is_synthetic = row["is_synthetic"]
            raw_is_sensitive = row["is_sensitive"]
            if not isinstance(raw_is_synthetic, bool) or not isinstance(raw_is_sensitive, bool):
                raise ValueError(
                    f"Line {line_no} ({ex_id}): is_synthetic and is_sensitive must be booleans"
                )
            is_synthetic = raw_is_synthetic
            is_sensitive = raw_is_sensitive
            split = str(row["split"]).strip() if row.get("split") else None

            if not ex_id or ex_id in seen_ids:
                raise ValueError(f"Line {line_no}: invalid or duplicate id '{ex_id}'")
            if len(title) < 3 or len(body) < 10:
                raise ValueError(f"Line {line_no} ({ex_id}): title/body too short")
            if category not in CATEGORY_SET:
                raise ValueError(f"Line {line_no} ({ex_id}): unknown category '{category}'")
            if provenance not in ALLOWED_PROVENANCE or not is_synthetic:
                raise ValueError(
                    f"Line {line_no} ({ex_id}): default training set only permits synthetic provenance"
                )
            if is_sensitive:
                raise ValueError(
                    f"Line {line_no} ({ex_id}): sensitive examples are prohibited in training data"
                )
            if split is not None and split not in ALLOWED_SPLITS:
                raise ValueError(f"Line {line_no} ({ex_id}): invalid split '{split}'")

            text_key = f"{title} {body}".lower()
            if text_key in seen_texts:
                raise ValueError(f"Line {line_no} ({ex_id}): duplicate complaint text")

            violations = find_pii_or_sensitive_violations(f"{title} {body}")
            if violations:
                raise ValueError(
                    f"Line {line_no} ({ex_id}): safety violation ({', '.join(violations)})"
                )

            seen_ids.add(ex_id)
            seen_texts.add(text_key)
            examples.append(
                ComplaintExample(
                    id=ex_id,
                    title=title,
                    body=body,
                    category=category,
                    provenance=provenance,
                    is_synthetic=is_synthetic,
                    is_sensitive=is_sensitive,
                    split=split,
                )
            )

    if not examples:
        raise ValueError("Dataset is empty.")
    validate_class_coverage(examples)
    return examples


def validate_class_coverage(examples: Sequence[ComplaintExample], min_per_class: int = 10) -> dict[str, int]:
    """Ensure every taxonomy category has enough examples for stratified train/val/test."""
    counts = Counter(ex.category for ex in examples)
    missing = [cat for cat in CATEGORIES if counts.get(cat, 0) < min_per_class]
    if missing:
        details = ", ".join(f"{cat}={counts.get(cat, 0)}" for cat in missing)
        raise ValueError(
            f"Insufficient class coverage (need >= {min_per_class} per class): {details}"
        )
    return {cat: counts[cat] for cat in CATEGORIES}


def deterministic_split(
    examples: Sequence[ComplaintExample],
    random_state: int = 42,
) -> tuple[list[ComplaintExample], list[ComplaintExample], list[ComplaintExample]]:
    """Split deterministically into stratified 60% train / 20% val / 20% test."""
    if examples and all(example.split is not None for example in examples):
        parts = tuple(
            sorted(
                (example for example in examples if example.split == split_name),
                key=lambda example: example.id,
            )
            for split_name in ("train", "val", "test")
        )
        for name, part in zip(("train", "val", "test"), parts):
            present = {example.category for example in part}
            missing = CATEGORY_SET - present
            if missing:
                raise ValueError(f"Split '{name}' is missing categories: {sorted(missing)}")
        return parts  # type: ignore[return-value]

    # Sort by id first so input row order can never change the split.
    ordered = sorted(examples, key=lambda ex: ex.id)
    labels = [ex.category for ex in ordered]

    train_items, temp_items = train_test_split(
        ordered,
        test_size=0.40,
        random_state=random_state,
        stratify=labels,
    )
    temp_labels = [ex.category for ex in temp_items]
    val_items, test_items = train_test_split(
        temp_items,
        test_size=0.50,
        random_state=random_state,
        stratify=temp_labels,
    )

    # Confirm all 13 categories appear in each split.
    for name, part in (("train", train_items), ("val", val_items), ("test", test_items)):
        present = {ex.category for ex in part}
        missing = CATEGORY_SET - present
        if missing:
            raise ValueError(f"Split '{name}' is missing categories: {sorted(missing)}")

    return list(train_items), list(val_items), list(test_items)


def load_complaints_dataset_from_database() -> list[ComplaintExample]:
    """Read only seeded synthetic examples from PostgreSQL using psql/PG* env vars."""
    psql = shutil.which("psql")
    if not psql:
        raise RuntimeError("psql is required to train from PostgreSQL; install the PostgreSQL client.")
    if not os.environ.get("PGDATABASE"):
        raise RuntimeError("Set PGDATABASE (and PGHOST/PGPORT/PGUSER/PGPASSWORD as needed).")

    query = f"""
        SELECT source_example_id AS id, title, body, category, provenance,
               is_synthetic, is_sensitive, split
          FROM ml_training_examples
         WHERE dataset_version = '{DATASET_VERSION}'
           AND provenance = 'synthetic' AND is_synthetic AND NOT is_sensitive
         ORDER BY source_example_id
    """
    completed = subprocess.run(
        [psql, "--no-psqlrc", "--set", "ON_ERROR_STOP=1", "--csv", "--command", query],
        check=True,
        capture_output=True,
        text=True,
        encoding="utf-8",
    )
    examples: list[ComplaintExample] = []
    for row in csv.DictReader(io.StringIO(completed.stdout)):
        examples.append(
            ComplaintExample(
                id=row["id"],
                title=row["title"],
                body=row["body"],
                category=row["category"],
                provenance=row["provenance"],
                is_synthetic=row["is_synthetic"].lower() == "t",
                is_sensitive=row["is_sensitive"].lower() == "t",
                split=row["split"],
            )
        )
    if not examples:
        raise ValueError("No synthetic-v1 training examples found in ml_training_examples.")
    # Reuse the exact same privacy, category, provenance, and duplicate checks.
    validate_class_coverage(examples)
    seen_ids: set[str] = set()
    seen_texts: set[str] = set()
    for example in examples:
        if not example.id or example.id in seen_ids:
            raise ValueError(f"Database contains invalid or duplicate id '{example.id}'.")
        if len(example.title) < 3 or len(example.body) < 10:
            raise ValueError(f"Database row {example.id} has a title/body that is too short.")
        if example.category not in CATEGORY_SET:
            raise ValueError(f"Database row {example.id} has an unknown category.")
        if example.split not in ALLOWED_SPLITS:
            raise ValueError(f"Database row {example.id} has an invalid split.")
        text_key = f"{example.title} {example.body}".lower()
        if text_key in seen_texts:
            raise ValueError("Database contains duplicate synthetic complaint text.")
        seen_ids.add(example.id)
        seen_texts.add(text_key)
        violations = find_pii_or_sensitive_violations(example.combined_text)
        if violations:
            raise ValueError(
                f"Database row {example.id} failed training-data safety validation: "
                f"{', '.join(violations)}"
            )
    if any(not example.is_synthetic or example.is_sensitive or example.provenance != "synthetic"
           for example in examples):
        raise ValueError("Database training rows violated the synthetic-only boundary.")
    for name in ("train", "val", "test"):
        if not any(example.split == name for example in examples):
            raise ValueError(f"Database training rows are missing split '{name}'.")
    return examples


def load_duplicate_eval_dataset(path: Path) -> tuple[list[DuplicateCorpusDoc], list[DuplicateQuery]]:
    """Load and validate separate synthetic duplicate-candidate evaluation dataset."""
    if not path.exists():
        raise FileNotFoundError(f"Duplicate eval dataset not found: {path}")

    docs: list[DuplicateCorpusDoc] = []
    queries: list[DuplicateQuery] = []
    seen_doc_ids: set[str] = set()
    seen_query_ids: set[str] = set()

    with path.open("r", encoding="utf-8") as handle:
        for line_no, raw in enumerate(handle, start=1):
            line = raw.strip()
            if not line:
                continue
            row = json.loads(line)
            record_type = row.get("record_type")
            title = str(row.get("title", "")).strip()
            body = str(row.get("body", "")).strip()
            if row.get("is_synthetic") is not True:
                raise ValueError(f"Line {line_no}: duplicate eval data must be marked synthetic")
            if len(title) < 3 or len(body) < 10:
                raise ValueError(f"Line {line_no}: title/body too short")
            violations = find_pii_or_sensitive_violations(f"{title} {body}")
            if violations:
                raise ValueError(
                    f"Line {line_no}: safety violation ({', '.join(violations)})"
                )

            if record_type == "doc":
                doc_id = str(row.get("id", "")).strip()
                category = str(row.get("category", "")).strip()
                if not doc_id or doc_id in seen_doc_ids:
                    raise ValueError(f"Line {line_no}: invalid or duplicate doc id '{doc_id}'")
                if category not in CATEGORY_SET:
                    raise ValueError(f"Line {line_no}: unknown category '{category}'")
                seen_doc_ids.add(doc_id)
                docs.append(DuplicateCorpusDoc(id=doc_id, title=title, body=body, category=category))
            elif record_type == "query":
                query_id = str(row.get("id", "")).strip()
                category = str(row.get("expected_category", "")).strip()
                raw_relevant = row.get("relevant_doc_ids")
                if not isinstance(raw_relevant, list):
                    raise ValueError(f"Line {line_no}: relevant_doc_ids must be a list")
                relevant = tuple(str(x).strip() for x in raw_relevant)
                if not query_id or query_id in seen_query_ids:
                    raise ValueError(f"Line {line_no}: invalid or duplicate query id '{query_id}'")
                if category not in CATEGORY_SET:
                    raise ValueError(f"Line {line_no}: unknown category '{category}'")
                seen_query_ids.add(query_id)
                queries.append(
                    DuplicateQuery(
                        id=query_id,
                        title=title,
                        body=body,
                        expected_category=category,
                        relevant_doc_ids=relevant,
                        note=str(row.get("note", "")),
                    )
                )
            else:
                raise ValueError(f"Line {line_no}: unknown record_type '{record_type}'")

    for q in queries:
        unknown = [doc_id for doc_id in q.relevant_doc_ids if doc_id not in seen_doc_ids]
        if unknown:
            raise ValueError(f"Query {q.id} references unknown doc ids: {unknown}")

    return docs, queries
