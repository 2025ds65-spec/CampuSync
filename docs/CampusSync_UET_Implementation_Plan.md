# CampusSync implementation plan for UET workflows

**Status:** proposed engineering plan; UET-specific routes and policy behavior require approval by the relevant university owners.  
**Scope:** evolve the existing CampusSync complaint, authority, society and feed system toward campus-aware student services and governed case workflows without breaking current data or social features.

## 1. Product outcome

Students should be able to identify a service or concern, submit it privately, see who is handling it and what happens next, provide requested information, receive a reasoned outcome, and request review when the workflow allows. Staff should receive cases in an office/team queue with clear authority, due dates, conflict rules, and a full audit trail. Administrators should configure the directory and policies rather than hard-code UET’s organization into code.

The system will have three distinct user-facing concepts:

1. **Community content:** questions, public discussion, events, and society posts. This remains the feed/social product.
2. **Service cases:** requests and ordinary grievances that need an office to act (e.g. facilities, Wi-Fi, transport, hostel service). These are private case records with tracked ownership and service targets.
3. **Protected reports:** confidential/sensitive submissions governed by a specific policy and restricted specialist process. These must not be treated as ordinary service tickets or exposed through the feed.

The existing “complaint” functionality becomes a compatible entry point during migration. A student can still report a campus problem, but new submissions are stored and routed as cases, while old complaint posts continue to render and resolve through their legacy-compatible path until migrated or archived.

## 2. Target system logic

### 2.1 Directory and authority model

Replace the idea that one authority account is a node in one universal hierarchy with these separate concepts:

```text
OrganizationUnit: university / campus / faculty / department / office / service team
Position: role that exists in a unit (Dean, chair, director, case officer, etc.)
Assignment: account occupies position for [start, end), optionally acting/delegated
Queue: work inbox owned by an office/team; handlers claim or release individual cases
GovernanceBody: committee/authority with mandate, jurisdiction, membership and term
Relationship: reports_to | serves | oversees | may_review | member_of | delegates_to
```

An account can hold multiple assignments at the same time. An office can serve more than one campus. A committee may have members from multiple units. The assignment and relationship records are date-bounded and auditable. A current position routes to a queue; a case should not depend on one employee’s personal account remaining active.

Retain current `authority_accounts` and team data during rollout as compatibility records. New case logic resolves to an `organization_unit_id`/queue ID. Legacy `authority_id` can be mapped to the queue or current office assignment for existing complaint endpoints.

### 2.2 Case data model

Use a case aggregate separate from `posts`:

- `cases`: case ID, creator, case type, topic, summary/body, campus, location/unit, sensitivity, urgency, priority, visibility, status, created/updated/closed timestamps, and legacy source post ID if applicable.
- `case_participants`: student, current office/queue, assigned handler, consulted unit, reviewer, or authorized representative; participant role and access scope.
- `case_assignments`: current and historical queue/handler assignments, source, reason, start/end, and actor.
- `case_events`: append-only state changes, priority/category changes, student response, office response, handoff, escalation, reopen, review request, and closure.
- `case_messages`: student-visible or staff-only messages with strict visibility scope and attachments. Existing `complaint_updates` can be exposed as legacy messages during transition.
- `case_policies`: versioned workflow settings keyed by case type and scope, with effective dates and policy owner/approver.
- `case_route_rules`: ordered, effective-dated conditions and outcomes, including topic, campus, unit, sensitivity, resolver queue, review body, backup, and explanation/source.
- `service_calendars`: timezone, working days/hours, holidays, recesses, and clock-stop policy.
- `case_slas`: acknowledgement and resolution targets per workflow, with the deadline snapshots stored on each case so later policy edits do not silently alter deadlines already in progress.
- `case_reviews`: review/appeal request, reason, reviewer queue, due date, and decision outcome.
- `case_access_audit`: read/export/access changes for protected cases, with retention policy and access reason.

Use foreign keys to stable IDs rather than department/category labels for joins. Keep display labels and aliases to support student language and legacy category names. Store a routing policy version and chosen rule on each case so staff can explain why the route happened.

### 2.3 Case type policy configuration

Every workflow definition specifies:

```text
eligible submitters and intake fields
allowed confidentiality/anonymous modes
triage queue and resolver queue
optional consult units and competent decision/review body
statuses and allowed transitions
student-visible/internal communication rules
acknowledgement and resolution targets + service calendar
clock pauses (waiting for student, third party, closure periods)
backup and escalation destinations
conflict-of-interest bypass and safe alternate route
reopen and appeal window/rules
record retention and evidence handling
policy owner, approver, version, effective dates
```

No default workflow grants committee adjudication or formal disciplinary action merely because a committee appears higher in an organizational chart. The workflow routes only to roles approved for that case type and action.

### 2.4 Submission and routing algorithm

At submit time, the API performs these steps in one transaction:

1. Validate identity and required fields for the selected case type. For protected types, do not return a generic case preview to unauthorized staff or expose content in notifications.
2. Normalize topic aliases and resolve campus/location to stable directory IDs. Let the student correct suggested classification.
3. Load the active policy version at the submission timestamp.
4. Match routing rules in explicit priority order using case type, topic, campus, location/unit, confidentiality, and emergency indicator. Do not use a free-form department string as an access decision.
5. Evaluate exclusions/conflicts. If the named recipient is involved or is within an excluded relationship scope, skip that route and choose the configured independent/specialist alternate. If none exists, place the case into a restricted human triage queue and alert the designated policy owner without revealing details broadly.
6. Select the target service queue; snapshot route rule, current policy version, primary/backup queue, calendar, and acknowledgement/resolution deadlines.
7. Create case, initial event, assignment history, and durable notification atomically. Return a student-safe receipt with case ID, route explanation, and next expected response date.

Illustrative rule precedence:

```text
Protected case type + policy-approved specialist route
  > campus/unit-specific active route
  > topic-specific university route
  > verified general triage queue
  > restricted admin fallback (never silently discard)
```

The protected route is not a “top priority” version of normal routing; it is a separate policy domain with separate access checks.

### 2.5 Status and handoff logic

Recommended base statuses (workflow can omit or rename states):

```text
received → triage → assigned → in_progress
                           ↘ waiting_for_student / waiting_for_external
                           ↘ decision_pending (when formal approval is required)
in_progress or decision_pending → resolved → closed
resolved → reopened (if the active policy permits)
resolved/closed → review_requested → under_review → review_decided
```

Rules:

- A status transition is accepted only if the policy allows it and the actor has the required action permission in the case’s scope.
- A handoff closes the prior assignment period, records from/to queue, actor, reason, and updates ownership atomically. A handoff is not itself a resolution.
- The student receives meaningful public updates; internal notes remain invisible. Do not reuse one `is_internal` boolean as the only visibility mechanism for multiple stakeholders.
- Waiting on the student pauses the relevant clock only when the policy says so, and the student is told what information is needed and by when.
- Resolution requires an outcome code and explanation. The student can acknowledge, request reopening, or request review only within the policy-defined options and dates.
- Review goes to a configured reviewer/body, not automatically to the current resolver’s manager.

### 2.6 SLA and escalation logic

Replace the current category-level weekday calculation with deadline snapshots computed from a versioned service calendar. Escalation is a workflow transition, not just reassignment to the “next higher” account.

- **Acknowledgement clock:** starts when submitted; satisfied by an authorized human or configured automated receipt, according to policy.
- **Resolution clock:** starts at the configured point (submission or accepted triage), pauses only for approved wait states, and uses the correct office calendar.
- **Reminder:** notify assigned queue/handler before due time.
- **Overdue:** first notify queue owner/backup and record an overdue event; do not transfer ownership automatically unless the workflow permits it.
- **Escalation:** use an explicit route step, reason and permitted destination; rerun conflict checks at escalation time.
- **No configured safe next step:** keep the case assigned, flag it to the authorized policy owner, and record the exception. Never silently stop the clock or log only to server output.
- Each action is idempotent, transactionally recorded, and safe under concurrent workers.

### 2.7 Permissions and privacy

Permissions are action + scope + case type, e.g. `case.read_assigned`, `case.read_unit`, `case.assign_unit`, `case.message_student`, `case.close`, `case.review`, `case.view_protected`, and `case.configure_policy`. Use least privilege and explicit grants. “Being higher” in an org chart does not by itself grant content access.

- Student: read own cases and submit replies/review requests under policy.
- Queue handler: read assigned queue cases and claim eligible cases.
- Unit manager: see unit metrics and only the case details needed by a grant.
- Reviewer: access review packet and decision history, with resolver separation where required.
- Protected specialist: see protected cases only for assigned policy scope; all access logged.
- Platform administrator: configure users and system settings; protected case content is not automatically visible solely due to platform-admin status. Emergency/break-glass access, if approved, requires justification, alerting, and audit review.

Notifications should carry minimal data (case reference and generic notice for protected cases). Attachments must inherit case visibility; media URL knowledge alone must not grant access. Export and analytics access should be separately permissioned and logged.

## 3. What changes in the current implementation

| Current component | Target change |
|---|---|
| `posts` stores community content and complaints | Keep community posts; add `cases` for service/protected workflows. Link legacy complaints to cases where safe. |
| `accounts.department_name` text | Treat as profile display only. Add normalized organization-unit memberships/assignments for routing and authorization. |
| `authority_accounts.parent_account_id`, `authority_level` | Preserve for legacy screens temporarily. Add explicit unit, position, assignment and relationship records. Do not infer access solely from level/parent. |
| `complaint_routes(category → authority, backup, days)` | Add versioned rule engine by case type + topic + scope + confidentiality, with resolver/reviewer roles, calendars, conflicts, explanation and effective dates. |
| `authority_assignments` and assignment history | Keep for old complaint API; new cases use queue/handler assignments and append-only case events. |
| `complaint_updates.is_internal` | Map to case messages with explicit audience/participant scope; keep legacy output adapter. |
| `ComplaintEscalationService` checks every 15 minutes and counts Mon–Fri | Replace for new cases with policy/calendar deadline worker, reminder/overdue/escalation steps and conflict-safe route transitions. Keep legacy worker until legacy case volume is drained. |
| One complaint status shared with merge group | New cases use explicit lifecycle and linked-case/duplicate relations. Do not merge independent student records in a way that leaks submitter identity or combines different confidentiality settings. |
| Public complaints and ratings/leaderboard | Preserve as optional community features; do not publish formal cases or derive official personnel rankings from student star ratings. |
| Admin dashboard route/permissions forms | Add directory editor, policy/version editor, route preview, conflict tests, calendar editor, reviewer separation, and safe fallback monitoring. |

## 4. Delivery plan and sequence

### Phase 0 — Decide scope and validate operating rules

**Work:** Identify sponsor, initial campus, case workflows, directory/policy owners, identity source, support hours, case privacy classes, records retention, and integration constraints. Run process walkthroughs with actual service owners. Label every fact as verified, proposed, or unknown.

**Exit criteria:** approved initial directory and 2–3 low-risk workflow maps; named owner and backup for each queue; approved status, response targets, calendar and fallback; privacy/security owner; no sensitive workflow configured from assumptions.

### Phase 1 — Build directory and policy foundation

1. Add organization units, positions, assignments, relationships, queues and governance-body membership tables with stable IDs and effective dates.
2. Add a versioned policy and route-rule schema plus admin CRUD endpoints, audit records, route preview, and permission scope checks.
3. Create an import tool for the approved directory and a validation report for broken parents, overlapping assignments, missing queue owners, invalid routes, and cycles.
4. Seed legacy authority accounts as units/queues in a reversible mapping; no existing complaint data is rewritten yet.
5. Add a calendar editor and deadline calculator using UET-approved calendar data.

**Exit criteria:** admins can safely model one campus, multiple units, acting assignments, a route and backup; test/preview yields the same result consistently; old authority screens remain operational.

### Phase 2 — Add case engine alongside the current complaints

1. Add case, assignment, message, event, SLA snapshot, review and access-audit tables.
2. Add create/list/detail/reply/assign/claim/handoff/resolve/reopen/review endpoints with transaction and authorization boundaries.
3. Implement a route resolver as a deterministic service with a unit-testable rule contract (tests are a later engineering task, not run as part of this planning request).
4. Add a background deadline worker for reminders and workflow-configured escalation; use row locking/idempotency and durable notifications.
5. Add a compatibility adapter that can show old complaint posts in staff queues while new case traffic uses case endpoints.

**Exit criteria:** a case can complete the entire selected pilot workflow; every route and transition is explainable from persisted policy/event data; unauthorized users cannot read it through feeds, search, media, or notifications.

### Phase 3 — Student and staff experience, pilot

1. Student app: “Get help” entry, guided case type/topic/location flow, private receipt, status timeline, secure reply/attachment, resolution acknowledgement, and review request.
2. Staff app: queue filters, case claim/release, due-date visibility, student-safe response composer, internal note, explicit handoff reason, and unresolved/overdue queue.
3. Admin app: directory health, route preview, policy version history, calendars, access grants, and missing-route/overdue fallback dashboard.
4. Pilot with 2–3 willing low-risk services. Measure wrong-route rate, time to acknowledgement, time to resolution, transfers, reopening, overdue cases, and student comprehension.
5. Fix process and UX issues before expanding; do not equate high close rate with successful resolution.

**Exit criteria:** participating offices sign off on their queue, escalation and target definitions; students understand route and status; measured pilot has no unresolved privacy/access defects.

### Phase 4 — Data migration and broaden workflows

1. Backfill each legacy complaint into a case only after a migration rule is defined for status, visibility, assignment, category and merge groups.
2. Preserve original post ID, history, author visibility, assignment history and media permissions. Do not infer hidden institutional facts during backfill.
3. Dual-read during a controlled period, compare counts and state consistency, then switch staff queues by case type.
4. Freeze legacy writes per workflow after cutover; retain a rollback path and archive policy.
5. Add academic, financial, discipline-adjacent or other workflows only when the competent offices approve their precise handling.

**Exit criteria:** reconciled legacy totals, no lost history/media permissions, staffed support path, and per-workflow cutover approval.

### Phase 5 — Protected report workflows (separately approved)

1. Obtain current policy documents and written sign-off from the designated policy owners, including inquiry/focal-person roles, alternate channel, retention, access and applicable deadlines.
2. Threat-model data and attachments, access/search/notification/export, backup, and operational support.
3. Build isolated permission scopes, conflicts/bypass logic, minimal-notification behavior, access audit review, and approved break-glass controls.
4. Conduct role-based review with trained office users before any real reports are accepted.

**Exit criteria:** security/privacy review and policy owner approval; documented incident response and retention; verified conflict routes. Until then, the app should direct users to the currently approved official channel rather than collect a sensitive dossier.

## 5. Implementation order by repository area

1. **Database:** additive migration blocks in `database/schema.sql` for directory/policies/cases; keep old objects and constraints until cutover. Consider moving schema management toward numbered migrations before introducing destructive changes.
2. **Server domain/services:** add `OrganizationDirectoryService`, `CaseRoutingService`, `CaseWorkflowService`, `CaseAuthorizationService`, `ServiceCalendar`, and `CaseDeadlineService`. Keep endpoint handlers thin and centralize authorization/routing.
3. **API:** add `/api/v1/directory`, `/api/v1/admin/case-policies`, `/api/v1/admin/case-routes/preview`, `/api/v1/cases`, `/api/v1/authority/cases`, and `/api/v1/cases/{id}/review` endpoints. Use versioned policy output and cursor pagination.
4. **Mobile:** add a case intake/status area and staff case queue screens. Keep feed complaint cards as legacy/community surfaces with explicit navigation when a record is formalized into a case.
5. **Operations:** add queue/calendar/policy health telemetry, durable deadline-worker failure reporting, protected-case access audit review, backup restoration policy, retention jobs and export controls.
6. **Documentation:** publish admin setup, route ownership, support runbook, privacy classification, case state glossary, and per-workflow student-facing explanation.

## 6. Decisions and blockers that must be resolved before coding the corresponding workflow

- Official service channel or independent student tool? Identity assurance, privacy commitments and data controller roles depend on this.
- Which campus and users are in scope for the first pilot?
- Who approves the authoritative organization directory and route/policy versions?
- Which case workflows are owned by offices that agree to monitor queues and targets?
- What is the current university calendar and what counts as a working day for each office?
- Which identity integrations and data retention rules are approved?
- Which cases may be anonymous/confidential, and what are the approved emergency instructions?
- Which protected-report policies are current, and who can authorize the process in the app?

## 7. Proposed first release

Limit the first release to **directory/policy foundation plus two low-risk service case workflows** selected by willing UET offices. Keep current feed and complaint flows available for backward compatibility. Do not launch committee decisions, formal discipline, harassment investigations, or personnel evaluation inside the system until their policy owners approve their exact scope and safeguards.

