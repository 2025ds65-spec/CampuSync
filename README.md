# CampusSync

CampusSync is a university-only social platform with a Flutter client, an
ASP.NET Core API, PostgreSQL persistence, and Python-based signup verification.
It supports student, authority, and administrator workflows.

## Requirements

- Flutter (Dart SDK version from `mobile/pubspec.yaml`)
- .NET 10 SDK
- PostgreSQL 18 (or a compatible PostgreSQL release)
- Python 3

## Start the API

The local PowerShell launcher automatically uses a saved
`ConnectionStrings:CampusSync` .NET User Secret or the
`ConnectionStrings__CampusSync` environment variable. It prompts for local
PostgreSQL credentials only when neither is configured. On startup,
CampusSync applies `database/schema.sql`. Development can run without SMTP,
but signup verification and password-reset emails remain unavailable until
SMTP is configured. Production requires SMTP.

### Run on an Android phone

`scripts/run-phone-test.py` uses a saved .NET User Secrets connection when one
is configured. User Secrets are local to each developer and are not included
when the project is zipped or copied. If no connection is configured, the
launcher prompts for credentials to a local PostgreSQL server. Install and
start PostgreSQL on the development computer first. To avoid the prompt, save
a local connection on that computer (replace the password with the local
PostgreSQL password):

```powershell
dotnet user-secrets set "ConnectionStrings:CampusSync" "Host=localhost;Port=5432;Database=campus_sync;Username=postgres;Password=<local-postgres-password>" --project server
```

The API creates the `campus_sync` database if needed and applies the checked-in
schema at startup. For a hosted PostgreSQL database, set the connection string
provided by that database instead. A username/password alone is not enough: the
database host must resolve and be reachable from the computer running the API.
Then connect the phone with USB debugging enabled and run:

```powershell
python scripts/run-phone-test.py
```

The API runs on the computer; USB `adb reverse` forwards the phone's API
requests to it. The phone does not connect to PostgreSQL directly. Never put a
real database password or SMTP credential in source files or a project zip.

Configure the bootstrap administrator account in .NET User Secrets or environment
variables (never commit credentials to source control):

```powershell
dotnet user-secrets set "BootstrapAdmin:Email" "admin@your-university.edu" --project server
dotnet user-secrets set "BootstrapAdmin:Password" "your-strong-password" --project server
.\scripts\run-local.ps1 -UseUserSecrets
```

For Supabase, store the database connection string in the same local secret
store rather than in source control or an `.env` file:

```powershell
dotnet user-secrets set "ConnectionStrings:CampusSync" "Host=db.<project-ref>.supabase.co;Port=5432;Database=postgres;Username=postgres;Password=<database-password>;SSL Mode=Require" --project server
```

Replace the placeholders locally. If using a URI-form connection string,
percent-encode reserved characters in the password (for example, `#` as `%23`).
Supabase direct connections require IPv6 unless the project has IPv4 enabled;
for an IPv4-only network, copy the session-pooler connection details from the
Supabase Dashboard instead. This backend applies `database/schema.sql` to the
configured database at startup.

The bootstrap creates the administrator if the email is new, or promotes an
existing non-admin account. Configure SMTP secrets to enable verification and
password-reset emails; SMTP is optional in Development.

In another terminal, run the Flutter app:

```powershell
Set-Location mobile
flutter pub get
flutter run
```

The desktop API URL defaults to `http://localhost:5076`; Android emulators use
`http://10.0.2.2:5076`. Override it when needed:

```powershell
flutter run --dart-define=CAMPUSSYNC_API_URL=http://192.168.1.10:5076
```

To test on a physical Android phone over USB, enable **Developer options** and
**USB debugging**, connect and approve the computer prompt, then run this from
the repository root:

```powershell
python scripts\run-phone-test.py
```

The helper checks for Flutter, ADB, and an authorized phone; starts the API if
it is not already running with saved .NET User Secrets; waits for its database
health check; forwards the API port over USB; and starts `flutter run` in a
separate terminal. It no longer prompts for database credentials. Leave the API
and Flutter terminals open while testing. It refuses to reuse an API started before newer server or
schema changes, so stop that API terminal and rerun the helper to load current
code. The API launcher creates the `campus_sync` database if needed and applies
the schema.

This HTTP setup is for local debug testing only; release builds require a
publicly reachable HTTPS API.

Android debug builds permit cleartext HTTP for local development. Release
builds reject non-HTTPS API URLs and disable cleartext traffic. Configure a
trusted HTTPS endpoint before distributing a production build. See
[non-functional requirements](NON_FUNCTIONAL_REQUIREMENTS.md) for the security,
reliability, performance, and accessibility criteria.

The API health check is `http://localhost:5076/api/v1/health`. Development
OpenAPI is available at `http://localhost:5076/openapi/v1.json`.

## Society accounts and events

Administrators create society identities from **Admin → Accounts** by choosing
the Society account type. The society account receives its own credentials and
an initial owner membership. Admins can manage its active, suspended, or
archived state and choose whether its events may publish without review.

Society owners manage the public profile and staff memberships from the Society
workspace. Staff can be assigned owner, editor, event manager, or read-only
access. Editors publish updates, event managers edit and cancel events, and
owners control the profile and membership. Membership changes and event edits
are recorded in the database. Events submitted by societies go through the
existing admin review queue unless trusted publishing is enabled.

Students can find society accounts in account search, follow their profiles,
RSVP to events, and separately follow event updates. Event subscribers and
RSVP attendees receive in-app notices when an event changes or is cancelled;
enabled reminders are sent from the API reminder service.

## Signup verification (Gmail SMTP)

The API invokes `scripts/send_email.py`; Gmail API keys are not used. For local
Development, save SMTP settings with .NET User Secrets from the repository
root. You can also set environment variables in the same terminal that starts
the API. Use a Gmail App Password rather than the account's normal password:

```powershell
dotnet user-secrets set "Email:SmtpHost" "smtp.gmail.com" --project server
dotnet user-secrets set "Email:SmtpPort" "587" --project server
dotnet user-secrets set "Email:SmtpUsername" "your-account@gmail.com" --project server
dotnet user-secrets set "Email:SmtpPassword" "your-gmail-app-password" --project server
dotnet user-secrets set "Email:SmtpFrom" "your-account@gmail.com" --project server
.\scripts\run-local.ps1 -UseUserSecrets
```

Alternatively, configure these environment variables:

```powershell
$env:CAMPUSSYNC_SMTP_HOST = 'smtp.gmail.com'
$env:CAMPUSSYNC_SMTP_PORT = '587'
$env:CAMPUSSYNC_SMTP_USERNAME = 'your-account@gmail.com'
$env:CAMPUSSYNC_SMTP_PASSWORD = 'your-gmail-app-password'
$env:CAMPUSSYNC_SMTP_FROM = 'your-account@gmail.com'
.\scripts\run-local.ps1
```

Port `587` uses STARTTLS; port `465` uses implicit TLS. Email settings are
stored outside source control. Signup verification and password-reset email
delivery require SMTP. In Development, the API starts without SMTP and prints
that email delivery is disabled. For .NET User Secrets, use the `Email:` keys
shown in the commands above; environment variables can use the `Email__` key
names or `CAMPUSSYNC_SMTP_*` names. Production deployments should use the
hosting provider's environment variables or secret settings.

## Workflows

- Students sign in with an email and password. Self-service signup requires
  an `@student.uet.edu.pk` address, an emailed verification code, and a
  password. Public profiles use display names; registration numbers are
  collected during signup and may be used for exact-match account search, but
  are not returned in profile results.
- Users can edit their profile details and profile photo, remove their photo,
  and change their password from their own profile. Password changes require
  the current password and sign out other active sessions.
- Access tokens expire after 15 minutes; rotating refresh tokens expire after
  30 days. Browser clients receive HttpOnly, SameSite cookies; mobile clients
  retain tokens in the operating system's secure storage and send bearer tokens.
- Verification and password-reset emails are queued for background delivery
  with retries. The API logs a delivery failure if retries are exhausted.
- Profiles show posts visible to the viewer and provide browsable follower and
  following lists. Users can save posts from the feed and revisit or unsave
  them from their profile.
- Students can post questions, optionally public complaints, and events that
  wait for administrator approval. System administrators can provision verified
  event-organizer accounts; organizers submit events with a venue, category,
  start/end time, and can edit, reschedule, or cancel them. Students can mark
  events Interested or Going, and receive durable in-app notices for event
  decisions, changes, cancellations, and reminders within 24 hours of an event.
  Ordinary complaints default to private. Students may submit up to five
  ordinary complaints per calendar month; urgent and sensitive complaints do
  not consume that quota, and sensitive complaints cannot be made public.
- The complaint category list starts with Academics, Administration, Campus
  Facilities, Fees & Finance, Food & Dining, Health & Wellbeing, Hostel &
  Accommodation, IT & Wi-Fi, Library, Other, Safety & Security, and Transport
  & Parking. Administrators can add categories while configuring routes.
  Categories without a dedicated route are sent to the administrator review
  queue; configured categories go to their assigned authority. Authorities update complaint status
  and publish text/media updates; authorized team members can claim a team
  queue item, and scoped managers can reassign a complaint with an audited
  reason. Authorities can merge only complaints they are allowed to handle.
  Merged complaint groups share status and resolution media.
- Administrators can create student, authority, verified society/event
  organizer, and admin accounts directly, choosing their initial passwords
  and roles without email verification.
  The administrator signs in through the standard login screen with the
  bootstrap email and password configured when the API is started (or an
  administrator-created account).
  Authority accounts can be arranged under one configurable top-level
  authority, with display levels and reporting paths that can be changed as
  the institution's structure changes. Administrators can also create team
  queues, manage team membership, and configure acknowledgement and response
  targets with backup routes.
  Administrators can also grant announcement and
  leaderboard permissions, configure complaint routes, assign or merge
  complaints, review reports, moderate accounts, approve events, review
  complaints escalated to the administrator, and inspect authority performance
  and monthly complaint reports. The admin dashboard lists these operations
  explicitly, including combined post/comment reports and the fallback queue.
- Feed and notification pages load on scroll using cursor pagination. The
  community feed separates Questions, Complaints, and Events, opening on
  Questions by default. Posts support likes, comments, and resharing. Mobile
  image media is cached on disk. Official updates are separated from community
  posts and feed priority is decided by the API. Students can search people and
  public complaints, follow accounts, save posts, report posts, comment,
  rate issue severity, and rate authority handling after resolution.
- Complaint drafting offers optional, editable category suggestions from a
  reproducible synthetic TF-IDF + Logistic Regression model (`tfidf-logreg-v1`,
  exported to `ml/artifacts/category_model.json` and executed in-process by
  the ASP.NET API) with confidence threshold fallback to the existing keyword
  rules, explainable top-term clues, and TF-IDF cosine duplicate candidates
  over visible, public, non-sensitive complaints. Users always retain control
  over the submitted category, priority, and grouping. Hot Topics ranking
  exposes its score formula plus a trailing 7-day vs prior 28-day category
  trend signal, and the executive dashboard surfaces aggregate issue trends
  (with cohort suppression below 5 complaint groups). See
  [docs/DATA_SCIENCE_REPORT.md](docs/DATA_SCIENCE_REPORT.md) for dataset
  boundaries, evaluation metrics, refresh commands, and limitations.
- Authorities can change complaint category and priority. Status, category,
  priority, assignment, and escalation activity is available in complaint history.
- Media uploads accept supported image/video formats up to 100 MB and are
  stored locally under `CAMPUSSYNC_MEDIA_PATH` (default: the application data
  directory). Mobile transfers use 1 MiB sequential chunks, a server-confirmed
  offset, and a SHA-256 integrity check. Upload sessions are owner-bound,
  resumable after a dropped connection or app restart, and expire after 24
  hours. The client stores the pending session reference in secure storage;
  incomplete server-side files are cleaned hourly.
  Static images up to 20 megapixels are orientation-corrected, stripped of EXIF
  metadata, and stored with a 640-pixel WebP thumbnail for feed and avatar views.
  Animated images are rejected; use video formats for motion content.
- Real-time WebSocket delivery is not implemented. Notifications are persisted
  and appear in the in-app feed when the client refreshes.
- Complaint escalation checks run every 15 minutes and count weekdays; public
  holidays are not excluded because no university calendar is configured.
  Therefore, "working day" currently means Monday through Friday.
- The `ml/` package (`campussync_ml`) trains exclusively on clearly synthetic,
  non-sensitive examples (`ml/data/synthetic_complaints.jsonl` and
  `ml/data/synthetic_duplicates.jsonl`). Real student complaints are never used
  for training by default, sensitive reports are excluded from ML/duplicates/broad
  analytics, and dev-only synthetic examples are exported only to the isolated
  `ml_training_examples` table via `database/seeds/dev_synthetic_ml_examples.sql`
  (never into `posts` or user feeds).

## Local development and data

`scripts/run-local.ps1` is intended for local development. Set a different
connection string with `ConnectionStrings__CampusSync` if your PostgreSQL
configuration differs. The API applies the checked-in schema at startup.

This project has not been configured with an external media store or a
production email provider. Local media files and PostgreSQL backups must be
managed by the operator. Run `flutter analyze`, `flutter test`, `dotnet build server/CampusSync.Api.csproj`,
`dotnet test server.Tests/CampusSync.Api.Tests.csproj`, and
`ml\.venv\Scripts\python.exe -m unittest discover -s ml/tests -v` before making a
release. To reproduce ML artifacts and the dev-only SQL seed:

```powershell
Set-Location ml
.\.venv\Scripts\python.exe -m campussync_ml.train
.\.venv\Scripts\python.exe -m campussync_ml.duplicates --out artifacts\duplicate_evaluation_report.json
.\.venv\Scripts\python.exe -m campussync_ml.export_seed_sql
```

Database integration requires a reachable PostgreSQL instance and valid credentials.
