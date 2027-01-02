"""Controlled complaint-category taxonomy matching the live API.

Source of truth: server/Api/PostEndpoints.cs (BaseComplaintCategories).
Note: database/schema.sql also seeds a separate `complaint_categories` lookup
table with legacy shorter names; those are NOT used by POST /api/v1/posts or
GET /api/v1/complaint-categories (which reads BaseComplaintCategories).
"""

from __future__ import annotations

CATEGORIES: tuple[str, ...] = (
    "Academics",
    "Administration",
    "Campus Facilities",
    "Examinations",
    "Fees & Finance",
    "Food & Dining",
    "Health & Wellbeing",
    "Hostel & Accommodation",
    "IT & Wi-Fi",
    "Library",
    "Other",
    "Safety & Security",
    "Transport & Parking",
)

CATEGORY_SET: frozenset[str] = frozenset(CATEGORIES)

ALLOWED_SPLITS: frozenset[str] = frozenset({"train", "val", "test"})
ALLOWED_PROVENANCE: frozenset[str] = frozenset({"synthetic"})
