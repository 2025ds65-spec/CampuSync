"""Shared text normalization and PII/sensitivity guards.

Normalization intentionally mirrors server/Services/ComplaintRecommendationService.cs
and server/Services/ComplaintCategoryModelService.cs so exported TF-IDF weights
produce identical probabilities in Python and ASP.NET Core.
"""

from __future__ import annotations

import re

TOKEN_PATTERN = re.compile(r"[a-z0-9]+")

# Kept identical to ComplaintRecommendationService.StopWords in C#.
STOP_WORDS: frozenset[str] = frozenset(
    {
        "about",
        "after",
        "again",
        "also",
        "an",
        "and",
        "are",
        "as",
        "at",
        "because",
        "been",
        "before",
        "being",
        "by",
        "could",
        "for",
        "from",
        "has",
        "have",
        "in",
        "into",
        "is",
        "it",
        "issue",
        "issues",
        "near",
        "of",
        "on",
        "our",
        "problem",
        "problems",
        "the",
        "their",
        "there",
        "this",
        "through",
        "to",
        "unable",
        "was",
        "were",
        "with",
        "would",
        "your",
    }
)

# Guard patterns for synthetic training examples.
EMAIL_PATTERN = re.compile(r"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b")
PHONE_PATTERN = re.compile(r"(?:\+?\d[\d\-\s]{7,}\d)")
STUDENT_ID_PATTERN = re.compile(r"\b20\d{2}-[A-Za-z]{2,5}-\d{1,4}\b")
URL_PATTERN = re.compile(r"https?://\S+", re.IGNORECASE)

# Disallowed sensitive-case terms so synthetic datasets never mimic protected dossiers.
DISALLOWED_SENSITIVE_TERMS: tuple[str, ...] = (
    "harassment",
    "harassed",
    "sexual",
    "assault",
    "assaulted",
    "stalking",
    "suicide",
    "self-harm",
    "self harm",
    "abuse",
    "abused",
    "blackmail",
    "extortion",
    "bullying",
)


WIFI_PATTERN = re.compile(r"wi-fi", re.IGNORECASE)


def normalize_text(text: str) -> str:
    """Normalize complaint text identically to the C# inference code."""
    return WIFI_PATTERN.sub("wifi", text).lower()


def tokenize(text: str) -> list[str]:
    """Extract lowercase alphanumeric tokens >= 3 chars excluding stop words."""
    normalized = normalize_text(text)
    return [
        tok
        for tok in TOKEN_PATTERN.findall(normalized)
        if len(tok) >= 3 and tok not in STOP_WORDS
    ]


def find_pii_or_sensitive_violations(text: str) -> list[str]:
    """Return human-readable reasons if a synthetic record contains PII or sensitive terms."""
    violations: list[str] = []
    if EMAIL_PATTERN.search(text):
        violations.append("contains email address")
    if PHONE_PATTERN.search(text):
        violations.append("contains phone-like number")
    if STUDENT_ID_PATTERN.search(text):
        violations.append("contains student-ID-like pattern")
    if URL_PATTERN.search(text):
        violations.append("contains URL")

    lowered = text.lower()
    for term in DISALLOWED_SENSITIVE_TERMS:
        if re.search(rf"\b{re.escape(term)}\b", lowered):
            violations.append(f"contains disallowed sensitive term '{term}'")
    return violations
