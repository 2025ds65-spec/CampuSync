# CampuSync Data Science Report

## Summary

This report documents the reproducible, synthetic-only machine learning and analytics components implemented in CampuSync per [DATA_SCIENCE_IMPLEMENTATION_PLAN.md](DATA_SCIENCE_IMPLEMENTATION_PLAN.md). All models produce **optional, explainable suggestions** only; students and authorized staff retain full control over complaint category, priority, duplicate grouping, routing, and resolution.

## Safety and data boundaries

- **Synthetic-only training and evaluation**: Training (`ml/data/synthetic_complaints.jsonl`, version `synthetic-v1`) and duplicate evaluation (`ml/data/synthetic_duplicates.jsonl`) contain strictly synthetic examples marked `provenance="synthetic"`, `is_synthetic=true`, and `is_sensitive=false` (enforced with strict boolean type checks in `campussync_ml/dataset.py`).
- **PII and sensitivity screening**: `campussync_ml/text_utils.py` rejects emails, phone numbers, student IDs (`YYYY-DEPT-###`), URLs, and disallowed sensitive-case terms during dataset loading.
- **No sensitive complaints in ML, duplicates, or broad analytics**: SQL queries for duplicate discovery (`server/Api/ComplaintGuidanceEndpoints.cs`), Hot Topics, and trend reporting (`server/Api/AuthorityAdminEndpoints.cs`) restrict to `visibility = 'public'`, `NOT is_sensitive`, `NOT is_removed`, `NOT is_deleted_by_author`, and `campussync_can_view_post(@viewer, @role, p.id)`.
- **Isolated database seed**: `database/seeds/dev_synthetic_ml_examples.sql` populates only `ml_training_examples` with deterministic UUIDs and `ON CONFLICT (id) DO UPDATE`. It never inserts into `posts`, `accounts`, or user-facing feeds.
- **No automated decisions**: Models never decide validity, urgency, priority, guilt, discipline, formal routing, or recipient access.
- **No production training on real student complaints**: Any future opted-in training on real complaints requires an explicit de-identification, retention, and institutional approval policy.

## Category classification (`tfidf-logreg-v1`)

### Taxonomy and dataset

The taxonomy matches `PostEndpoints.BaseComplaintCategories` (13 categories):
`Academics`, `Administration`, `Campus Facilities`, `Examinations`, `Fees & Finance`, `Food & Dining`, `Health & Wellbeing`, `Hostel & Accommodation`, `IT & Wi-Fi`, `Library`, `Other`, `Safety & Security`, `Transport & Parking`.

- Dataset file: `ml/data/synthetic_complaints.jsonl`
- SHA-256: `77baaaf8f96e5aedcfb644c7821724e6ba349d3148eb0b57273ed32a536e1aa7`
- Total examples: **260** (20 per category)
- Stratified deterministic split (`random_state=42`): **156 train** / **52 validation** / **52 test** (4 per category in test)

### Pipeline and runtime serving

- Vectorizer: word unigrams and bigrams (`ngram_range=(1, 2)`), `sublinear_tf=True`, L2-normalized, custom tokenizer identical to C# (`wi-fi` normalized case-insensitively to `wifi`, lowercase `[a-z0-9]+`, token length >= 3, shared 43-word stop-word list).
- Classifier: multinomial `LogisticRegression(solver="lbfgs", class_weight="balanced", max_iter=2000, random_state=42)`.
- Hyperparameter selection on validation split only: `C = 4.0` (validation macro-F1 = `0.4787`, validation accuracy = `0.4808`).
- Exported portable weights: `ml/artifacts/category_model.json` (`schemaVersion=1`, `4139` vocabulary terms, `13` classes).
- In-process ASP.NET Core inference: `server/Services/ComplaintCategoryModelService.cs` loads the verified JSON artifact (validating schema version, `isSyntheticTrainingData == true`, dimensions, finite weights, and `confidenceThreshold` in `[0, 1]`). On missing/invalid artifacts or predictions below threshold, `ComplaintRecommendationService` falls back to the existing keyword heuristic and sets `categorySource = "keyword-fallback"`.

### Confidence threshold

On the 13-class balanced synthetic model, maximum softmax probabilities are softly distributed (the fixed sweep at `>= 0.25` achieved `0%` validation coverage). Selecting the validation 25th percentile yields:

- **Threshold**: `0.1118`
- Validation coverage: `75.0%` (`39/52`), validation selective accuracy: `56.41%`
- Held-out test coverage: `76.92%` (`40/52`), held-out selective accuracy: `60.0%`

### Held-out test results (synthetic split, n = 52)

| Model | Accuracy | Macro-F1 | Weighted-F1 |
| --- | ---: | ---: | ---: |
| Majority baseline (`Academics`) | `0.0769` | `0.0110` | `0.0110` |
| Existing keyword baseline | `0.5577` | `0.5307` | `0.5307` |
| TF-IDF + Logistic Regression | `0.5577` | `0.5436` | `0.5436` |
| TF-IDF + LogReg (threshold `0.1118` + keyword fallback) | `0.5769` | `0.5590` | `0.5590` |

Per-class held-out test metrics for `tfidf-logreg-v1` (support = 4 per class) are stored in `ml/artifacts/evaluation_report.json`. Notable weak classes on this small synthetic test set include `Library` (F1 `0.0000`, confused with `Administration` and `Fees & Finance`) and `Safety & Security` (F1 `0.2857`), while `Transport & Parking` scored F1 `0.8889` and `Academics`/`Examinations` scored F1 `0.7500`.

Note that the keyword baseline scored `0.0000` on `IT & Wi-Fi` and `Safety & Security` in the held-out synthetic split because those synthetic phrasings omitted the exact keyword list entries, whereas TF-IDF + LogReg improved `IT & Wi-Fi` to F1 `0.5714` and `Safety & Security` to F1 `0.2857`.

## Duplicate complaint candidate ranking

- Baseline preserved in `ComplaintRecommendationService.Similarity` (Jaccard token overlap, threshold `>= 0.25`).
- New TF-IDF cosine similarity ranker (`server/Services/DuplicateCandidateService.cs`, mirrored in `ml/campussync_ml/duplicates.py`): word unigrams and bigrams, sublinear TF, smoothed IDF `ln((1 + N) / (1 + df)) + 1`, L2-normalized, returning up to `topK = 3` candidates scoring `>= 0.14` along with up to 4 top `matchedTerms`.
- Automatic merging is prohibited; students and authorized staff choose whether to link/group reports.

### Synthetic duplicate evaluation (`ml/data/synthetic_duplicates.jsonl`)

- Corpus: **36** synthetic complaints; queries: **24** (**20** with 1 relevant duplicate doc, **4** negative queries with 0 duplicates).

| Ranker | Threshold | P@1 | P@3 | R@3 | MRR@3 | Negative FP rate |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Jaccard baseline | `0.25` | `1.0000` | `0.3333` | `1.0000` | `1.0000` | `0.0000` (`0/4`) |
| TF-IDF cosine | `0.14` | `1.0000` | `0.3333` | `1.0000` | `1.0000` | `0.0000` (`0/4`) |

`P@3 = 0.3333` is the theoretical ceiling when each positive query has exactly 1 relevant document across 3 returned slots. These scores reflect a small, clean synthetic paraphrase set and are **not production evidence**.

## Hot Topics and trend analytics

- Hot Topics preserves the transparent ranking formula: `severity × 3 + affected users × 2 + comments in last 7 days × 0.5`.
- Both Hot Topics category trend fields and `GET /api/v1/authority/analytics/trends` compare distinct, public, non-sensitive, non-removed, non-author-deleted complaint groups (grouped by `COALESCE(merged_group_id, id)` using `min(created_at)`) from the trailing 7 days versus the prior 28 days (`windowDays = 35`), including resolved complaints in both windows so prior volume is not understated.
- `GET /api/v1/authority/analytics/trends` enforces `admin` or `analytics.view_branch` permission (`branch`/`global` scope), suppresses categories with fewer than `5` complaint groups, and reports `last7Days`, `previous28Days`, `previousWeeklyAverage`, `weeklyChange`, `trend` (`rising`/`falling`/`steady`/`new`), `openIssues`, `resolvedLast35Days`, `averageResolutionHours`, and `sampleSize`.

## Reproducing training, evaluation, and dev seed

From `ml/` using the existing virtual environment:

```powershell
.\.venv\Scripts\python.exe -m campussync_ml.train
.\.venv\Scripts\python.exe -m campussync_ml.duplicates --out artifacts\duplicate_evaluation_report.json
.\.venv\Scripts\python.exe -m campussync_ml.export_seed_sql
.\.venv\Scripts\python.exe -m unittest discover -s tests -v
```

To apply the isolated dev-only seed in PostgreSQL (after `database/schema.sql`):

```powershell
psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f database/seeds/dev_synthetic_ml_examples.sql
```

Never run `dev_synthetic_ml_examples.sql` in production.

## Known limitations

1. **Synthetic distribution only**: Held-out accuracy, F1, and duplicate retrieval scores do not represent real student complaints (which include typos, informal phrasing, multilingual text such as Urdu/Roman Urdu, and ambiguous multi-topic posts).
2. **Bag-of-ngrams representation**: TF-IDF + Logistic Regression and TF-IDF cosine similarity cannot handle pure synonyms without shared tokens, negation, or sarcasm.
3. **Small sample sizes**: With 20 examples per category (4 in test per class), per-class test metrics have high variance (one misclassified item shifts recall by 25 percentage points).
4. **No sensitive-case modeling**: Sensitive or protected complaints are intentionally excluded from training, duplicate discovery, and broad trend analytics.
5. **No real-time feedback retraining loop**: Category corrections remain human audit records in `complaint_action_history` and do not automatically retrain the model.
