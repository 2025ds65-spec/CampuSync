# CampuSync data science implementation plan

## Goal

Add a demonstrable, evaluated data science feature set that supports the product described in the SRS: automatic complaint categorization and routing recommendations, duplicate complaint discovery, Hot Topics, and authority dashboards for recurring issues. Keep human decisions and existing complaint workflows in control.

## Existing baseline

- The SRS promises category prediction, duplicate grouping, Hot Topics, and recurring-issue dashboards.
- The current application already suggests categories and priority with keywords, suggests duplicate complaints with token overlap, ranks Hot Topics using severity votes, distinct submitters, and recent comments, and exposes complaint reports.
- The newer governance and implementation documents recommend explainable suggestions, student correction, aggregate trend reporting, privacy boundaries, and no automated decisions about sensitive cases or merits.

## Proposed architecture

1. A versioned Python/scikit-learn package trains reproducible models from explicitly labeled examples.
2. The existing ASP.NET API remains the app's public entry point. It calls the model component through a small internal interface, validates model output, records model/version metadata, and falls back to existing rules if the model is unavailable or low-confidence.
3. Flutter presents suggestions as optional, editable recommendations with a short rationale. Existing permissions and complaint submission flows remain authoritative.
4. Synthetic demonstration/training records are kept in a dedicated, idempotently seeded dataset/table and are never mixed into real complaint posts or production training by default.

## Work packages

### A. Dataset and reproducible training

- Define a controlled label taxonomy matching the existing categories: Academics, Hostel, Transport, IT & WiFi, Facilities, Cafeteria, Security, Other.
- Create clearly synthetic, varied training examples with no real names, email addresses, phone numbers, student IDs, or sensitive-report content. Store a provenance/label field and deterministic train/validation/test split.
- Add a dev-only SQL seed script for a dedicated ML examples table; use stable IDs/upserts so rerunning it is safe. Do not seed synthetic complaints into user feeds.
- Build a training command/notebook that reads the labeled dataset, validates class coverage, splits reproducibly, fits a TF-IDF + Logistic Regression text classifier, and writes a versioned model artifact/metadata.
- Compare with a majority-class and current keyword baseline. Report per-class precision/recall/F1, macro-F1, confusion matrix, dataset counts, and known limits. Do not report invented performance claims.

### B. Complaint category suggestion

- Add an API/service operation returning predicted category, confidence, model version, and understandable top terms/reason.
- Use a documented confidence threshold. Below threshold or on service/model errors, use the existing keyword suggestion or return no confident suggestion.
- Keep the student's chosen category intact; suggestions must never silently change the submitted category or determine formal routing/urgency.
- Record category corrections as feedback only if the data is non-sensitive and explicitly safe to retain; keep source labels and model predictions distinct.

### C. Duplicate complaint candidates

- Preserve token-overlap behavior as a baseline/fallback.
- Add TF-IDF cosine similarity over eligible non-sensitive complaint text and return a small ranked candidate list with score and short match explanation.
- Exclude removed/deleted/private-to-other-user/sensitive records and enforce the existing visibility/authorization rules before returning candidates.
- Never merge automatically. The user or authorized staff member chooses whether to group complaints.
- Evaluate candidate quality on a separate labeled synthetic set using precision@k/recall@k; describe that synthetic evaluation is not production evidence.

### D. Hot Topics and analytics

- Keep the existing transparent Hot Topics score, and add a trend signal comparing recent counts with a prior window (for example, trailing 7 days versus the prior 28-day daily average).
- Add aggregate reporting by category, campus/department, status, time-to-first-action, resolution time, overdue count, reopen/transfer rates where data exists, and repeat clusters.
- Include counts and time windows. Suppress tiny cohorts; avoid named staff leaderboards from raw satisfaction ratings.
- Make dashboard queries permission-scoped and aggregate by default; never include sensitive case text in analytics outputs.

### E. Student and staff experience

- Complaint composer: category suggestion, confidence/why text, editable category, and related-complaint candidates with explicit opt-in grouping.
- Authority/admin dashboards: category trend cards, rising topics, workload/backlog, resolution and first-response distributions, and drill-down only when role permissions allow.
- Label all model outputs as suggestions and provide deterministic fallback behavior.

### F. Validation and documentation

- Add unit/integration tests for dataset validation, reproducibility, model loading/versioning, confidence fallback, API authorization, synthetic seed idempotency, duplicate visibility filtering, analytics aggregation, and Flutter suggestion UI.
- Run format/analyzer/build/test commands for Python, .NET, Flutter, and PostgreSQL schema/seed scripts. Add CI jobs only for checks that exist and can run deterministically.
- Document training, evaluation, model refresh, synthetic-data boundaries, confidence handling, privacy rules, and limitations in README and a data-science report.

## Safety and data boundaries

- No sensitive/protected complaints in training, duplicate search, logs, or broad analytics.
- Synthetic examples must be obviously fictional and must never be presented as observed campus findings.
- No model decides complaint validity, urgency, priority, guilt, discipline, resolution, or recipient access.
- No training on real student complaints by default. Any future opted-in, de-identified training requires an explicit retention and approval policy.

## Definition of done

- A reproducible classifier is trained and evaluated against held-out labeled data, with results and limitations documented.
- Category recommendations and duplicate candidates are integrated into the existing app with human override and rule-based fallback.
- A dev-only seed path makes synthetic examples available in a dedicated training table without polluting the live feed.
- Hot Topics and management dashboards add useful time-based trends grounded in stored data.
- Authorization/privacy tests pass, existing core flows remain functional, and CI is green.
