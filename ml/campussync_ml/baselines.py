"""Baseline classifiers matching the existing CampuSync behavior."""

from __future__ import annotations

from collections import Counter
from typing import Iterable

from .text_utils import normalize_text, tokenize

# Mirrors server/Services/ComplaintRecommendationService.cs CategoryTerms exactly.
KEYWORD_TERMS: dict[str, tuple[str, ...]] = {
    "Academics": (
        "academic", "course", "teacher", "instructor", "class", "lecture",
        "attendance", "syllabus", "assignment", "grade", "grading", "quiz",
    ),
    "Administration": (
        "admin", "office", "registrar", "staff", "document",
        "transcript", "certificate", "process", "application",
    ),
    "Campus Facilities": (
        "facility", "building", "classroom", "elevator", "maintenance",
        "chair", "desk", "washroom", "laboratory", "lighting", "water",
    ),
    "Fees & Finance": (
        "fee", "fees", "payment", "invoice", "refund", "scholarship",
        "fine", "challan", "tuition",
    ),
    "Food & Dining": (
        "food", "cafeteria", "canteen", "dining", "meal",
    ),
    "Health & Wellbeing": (
        "health", "clinic", "medical", "doctor", "mental",
        "counseling", "wellbeing",
    ),
    "Hostel & Accommodation": (
        "hostel", "dorm", "roommate", "residence", "accommodation",
    ),
    "IT & Wi-Fi": (
        "wifi", "internet", "eduroam", "network", "computer", "portal",
        "login", "printer", "connectivity",
    ),
    "Library": (
        "library", "book", "librarian", "reading",
    ),
    "Safety & Security": (
        "safety", "security", "guard", "theft", "harassment", "bullying",
        "unsafe", "fire", "injury", "assault", "danger", "dangerous",
        "electric", "hazard",
    ),
    "Transport & Parking": (
        "transport", "bus", "parking", "shuttle", "driver", "route",
    ),
    "Examinations": (
        "exam", "examination", "result", "paper", "midterm", "final",
        "invigilator",
    ),
}


def keyword_predict(title: str, body: str) -> tuple[str, float]:
    """Predict category and confidence using the existing C# keyword heuristic."""
    text = normalize_text(f"{title} {body}")
    tokens = set(tokenize(text))
    scores: list[tuple[str, int]] = []
    for category, terms in KEYWORD_TERMS.items():
        score = 0
        for term in terms:
            if " " in term:
                score += 2 if term in text else 0
            elif term in tokens:
                score += 1
        if score > 0:
            scores.append((category, score))
    if not scores:
        return "Other", 0.0
    scores.sort(key=lambda item: (-item[1], item[0]))
    total = sum(s for _, s in scores)
    return scores[0][0], round(scores[0][1] / total, 2)


class MajorityBaseline:
    """Predicts the most frequent category observed in the training split."""

    def __init__(self) -> None:
        self.majority_label_: str = "Other"

    def fit(self, labels: Iterable[str]) -> "MajorityBaseline":
        counts = Counter(labels)
        if not counts:
            raise ValueError("Cannot fit majority baseline on empty labels.")
        # Deterministic tie-break by category name.
        self.majority_label_ = sorted(counts.items(), key=lambda item: (-item[1], item[0]))[0][0]
        return self

    def predict(self, n: int) -> list[str]:
        return [self.majority_label_] * n
