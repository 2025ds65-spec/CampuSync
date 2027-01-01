# UET governance research and CampusSync roadmap

**Prepared:** 12 December 2026  
**Scope:** University of Engineering and Technology, Lahore (UET Lahore), compared with the CampusSync codebase in this repository. This is product research, not a legal interpretation of the Act.

## Executive summary

UET Lahore is not governed through one universal “student → department → dean → VC” ladder. Its published Act describes a set of statutory authorities with distinct mandates, alongside university officers, academic units, administrative offices, and committees. The working route for a student issue depends on the issue: an academic matter, hostel problem, transport problem, security concern, discipline case, or harassment complaint can have different responsible offices and review paths.

CampusSync already has a useful foundation for operational case handling: configurable authority parent links, team queues, permission scopes, category routes, backups, acknowledgement/response targets, reassignment and escalation history, privacy controls, and reports. The largest mismatch is that a single numeric authority level and parent tree can imply that all cases follow the same chain. UET’s statutory and operational structures are better represented as a directory of organizational units and roles plus explicit, issue-specific workflows and decision/review bodies.

**Recommended direction:** evolve CampusSync from a category-to-authority complaint router into a configurable **student service and grievance case-management system**. Keep its social feed and societies features, but make formal service requests, sensitive reports, and governance workflows distinct case types with different privacy, routing, evidence, deadlines, and escalation rules.

## What the research says about UET

### 1. Statutory governance: bodies have different jobs

The University of Engineering and Technology, Lahore Act 1974 (as presented in UET’s publicly posted amended Act PDF) names the Senate, Syndicate, Academic Council, Boards of Faculties, Boards of Studies, Selection Board, Advanced Studies and Research Board, Finance and Planning Committee, Affiliation Committee, Discipline Committee, and other bodies prescribed by statutes as university authorities. They are not simply successive manager levels.

- **Senate:** broad university authority. The Act assigns it consideration of statutes proposed by the Syndicate, annual reports/accounts/budgets, appointment of members to authorities, and delegated functions. The published university page says it meets at least twice each year.
- **Syndicate:** the executive body. The Act gives it general supervision over university affairs/property and significant executive, staffing, finance, and policy responsibilities, subject to the Act and statutes. It can delegate powers to an authority, officer, or committee.
- **Academic Council:** the academic body. It regulates academic standards, instruction, research, publication, examinations, admissions, student conduct/discipline, and academic regulations, with statutory limits and interactions with the Syndicate.
- **Boards of Faculties and Boards of Studies:** academic coordination and subject-level advice/proposals, including curricula and syllabi. The Board of Studies is chaired/convened by the relevant department chair where such a department exists; a Faculty Board is chaired/convened by its Dean.
- **Specialized authorities/committees:** Selection Board, Advanced Studies and Research Board, Finance and Planning Committee, Affiliation Committee and Discipline Committee have defined domains. For example, the official page describes the Discipline Committee as proposing student-conduct regulations to the Academic Council; it is not a generic complaint desk.

The Act allows authorities to establish standing, special, and advisory committees. This is a useful model for CampusSync: a workflow can involve a competent office for resolution and a separate committee or authority for review/decision, without pretending those bodies are each a rung in one tree.

### 2. Operational and academic reporting

The Act and UET’s published authorities page describe a working academic relationship:

```text
Vice Chancellor (university-wide executive/administrative leadership)
  ├─ Deans → Faculty Boards and delegated faculty administration
  │    └─ Department Chairpersons → plan, organize, supervise department work; responsible to Dean
  ├─ Directors of Institutes / administrative directorates and offices
  └─ University officers with distinct portfolios
       Registrar | Treasurer | Controller of Examinations | others
```

This is only a compact view, not a complete statutory order of precedence. The Act provides, for instance, that Deans are appointed by the Chancellor from among senior professors and that Department Chairpersons/Institute Directors are appointed by the Syndicate on the VC’s recommendation; department chairs are responsible to the Dean for departmental work. Actual appointments and titles change over time.

UET’s current management listing and recent prospectus show a broader operational map than just academic departments. Examples include Student Affairs, Student Financial Aid & Career Services, Senior Wardens, Student Section, Examination Branch, Estate Office, Transport, Health, Security, Student Tutorial and Guidance Bureau, Quality Enhancement Cell, Planning and Development, and the Proctorial Board. UET also lists multiple campuses and faculties/departments spanning them. A campus and a faculty/department therefore both matter for routing; a single `department_name` string is not a durable organizational model.

The Registrar’s published functions include serving as secretary to the Senate, Syndicate, Academic Council and Faculty Boards; managing academic/regulatory correspondence and rules; and keeping the university calendar. The Treasurer, Controller of Examinations, Registrar and other officers have separate portfolios. CampusSync should treat these as offices with specific responsibilities, not assume every office is a direct subordinate of the last office in a generic numeric hierarchy.

### 3. Student support, discipline, and sensitive matters

Public UET material identifies student-facing channels and specialist functions, including Student Affairs, hostels/wardens, student financial aid and career services, health, transport, security, the Student Section, and student guidance. The Discipline Committee is a specific body; the published university authorities page states membership and a function centered on proposing conduct/discipline regulations. UET’s published sexual-harassment policy describes an Inquiry Committee/Focal Persons route and an option to contact the statutory Ombudsperson where the law applies. It also describes a confidential intermediary path for someone reluctant to contact the designated intake points.

These examples show why ordinary service complaints and protected reports cannot share one unrestricted queue. A sensitive report must not be automatically exposed to a department head just because that person is “higher” in a tree; the subject of a report may be in that chain. It needs restricted, specialist access, conflict-of-interest handling, secure communications, and policy-specific timelines and referrals. The available policy text is not a substitute for confirming current university procedures with the appropriate office.

### 4. What is stable and what changes

The Act is the strongest public source for statutory roles, but the PDF published on UET’s site is an amended/consolidated version marked 2015. UET’s management pages and the Fall 2026 prospectus provide newer evidence for current offices and named office holders, but names, titles, office arrangements, and contact details can change. Accordingly:

- Use the Act and currently effective statutes/regulations to seed **governance concepts and constraints**.
- Use a university-approved directory/export to configure **live organizational units, assignments, routes, and contacts**.
- Do not hard-code current people, phone numbers, committee membership, legal deadlines, or claims of formal authority into application logic.
- Before treating any CampusSync route as an official UET process, ask UET to validate it with the responsible office and, for sensitive/legal matters, the applicable policy owner.

## CampusSync today: what already fits and what does not

The repository README and `database/schema.sql` show that the current product already supports:

- broad complaint categories, private-by-default complaints, urgent/sensitive handling, and a limit on ordinary monthly complaint submissions;
- a configurable `authority_accounts` parent relation, numeric `authority_level`, department label and team flag;
- category-based complaint routes with backup authorities and acknowledgement/response day targets;
- scoped grants for assigned/department/branch/global access, including sensitive complaint viewing;
- team queue membership and audit history;
- reassignment, merge, status/category/priority changes and complaint action history;
- scheduled escalation, notifications, performance reporting, and monthly reports.

This is more mature than a basic “send complaint to admin” implementation. The model should be extended rather than discarded. However, these implementation details also reveal several constraints:

1. **One parent link and one level are not enough to describe UET.** A person can hold an office, committee membership, teaching appointment, and temporary duty at once. Reporting, jurisdiction, and permission scopes are different relationships.
2. **Category-only routing is too coarse.** “Administration” or “Academics” may need campus, faculty/department, residence, location, urgency, or service-specific routing. Some routes should go to a front-door service office; others need a named specialist.
3. **A generic escalation chain can be unsafe.** Higher rank is not always the right recipient, particularly for a report involving that manager, discipline matters, or harassment. “Escalate upward” must be a configurable policy with conflict checks and alternate channels.
4. **The five-ordinary-complaints quota and public social feed are product choices, not UET governance features.** Formal service cases often need repeat contact, linked incidents, anonymous/confidential intake where approved, and updates without public posting. Separate the social/community model from institutional case handling.
5. **“Weekdays” are not necessarily university working days.** Current escalation code counts Monday-Friday and README says no university holiday calendar is configured. Routes should use office calendars, holidays, recess periods, and configurable clock-stop rules.
6. **Current `department_name` and route category values appear free-form strings.** They can drift through spelling/campus variants and make analytics, scoped access, and route maintenance fragile.
7. **Ratings/leaderboards need careful separation from formal case accountability.** Satisfaction can inform service improvement, but an individual popularity score is not an appropriate proxy for statutory performance or disciplinary judgment.

Relevant implementation references: [README workflows](../README.md), [authority and route tables](../database/schema.sql), [authority administration endpoints](../server/Api/AuthorityAdminEndpoints.cs), and [scheduled complaint escalation](../server/Services/ComplaintEscalationService.cs).

## Product concepts that would improve CampusSync

### A. Two linked maps instead of a single ladder

Model both:

- **Organization map:** university → campus/site → faculty/administrative directorate → department/office → service team.
- **Governance map:** statutory authority/committee, its mandate, jurisdiction, memberships/terms, parent or oversight relationships, and decisions it may make.

Connect them with many-to-many assignments: an office can serve a campus or branch; an individual can hold multiple time-bounded roles; a committee can have rotating members and a secretary. `reports_to`, `handles_case_for`, `overseen_by`, `may_review`, and `member_of` should not be collapsed into one `parent_account_id`.

### B. A real case taxonomy and workflow policies

Separate **case type** (maintenance/service request, academic query, fee/finance issue, hostel request, safety incident, policy grievance, event request, formal sensitive report) from **topic/category** and **location/affected unit**. Each type should define:

- who can submit, whether confidential or anonymous intake is permitted, and what data is collected;
- intake queue, resolver office/team, optional consults, decision authority, and independent review/appeal route;
- permitted statuses, mandatory response fields, evidence handling, retention/access policy;
- acknowledgement and resolution targets, office calendar, pause conditions, backup and escalation behavior;
- conflict-of-interest bypasses, emergency signposting, and external referral instructions where policy requires.

Keep the applicant-facing experience simple: “Tell us what happened / what you need” with a recommended route and a transparent explanation. Let staff see the routing rationale and source policy.

### C. Delegation and acting roles

Represent **positions and memberships** separately from accounts. Give assignments effective start/end dates, acting/delegated status, delegator, scope, and audit record. Route to a queue/office by default, then let an authorized assignee claim work. This survives staff turnover and avoids embedding office authority in an individual account.

### D. Case lifecycle, appeals, and outcome quality

Add visible stages such as received → triaged → assigned → in progress → waiting for student/third party → decision/resolution proposed → resolved/closed, with reopen and review states as policy allows. Maintain immutable event history, applicant-visible updates, internal notes with stricter visibility, linked/duplicate incidents, and a reasoned closure record. Provide a distinct appeal/review route and due date instead of treating reassignment as an appeal.

### E. Service intelligence for management

Report by case type, unit, campus, service, and time period: first-response and resolution times, overdue backlog, transfers, reopen rate, repeat issue clusters, outcomes, and student feedback. Use aggregated/de-identified views for cross-unit governance and suppress small cohorts. Avoid ranking named staff by raw satisfaction averages; include case mix, response volume, uncertainty, and context if metrics are ever used internally.

### F. A campus operations knowledge layer

Publish a verified service directory: office mandate, what it handles, opening hours, locations, contact channels, responsible backup, and last-verified date. Add policy FAQs and guided triage that explain why a request is routed. This can reduce misrouted cases and repeat visits before any AI work. If AI is later added, use it to suggest intake classification and duplicate incidents, show confidence/evidence, preserve student choice, and never decide merits or automatically forward sensitive material.

## Proposed roadmap

### Phase 0 — Validate the institution map and policies (discovery)

1. Ask UET sponsor(s) to confirm whether launch scope is Main Campus only or all campuses/affiliated units.
2. Get an approved directory of campuses, faculties, departments, administrative offices, queues, office contacts, and acting/backup arrangements.
3. For each case type, document current intake channel, accountable resolver, consultation/decision authority, review route, privacy classification, applicable response target/calendar, and policy owner.
4. Run short validation sessions with Student Affairs, Registrar/Student Section, hostels, transport/estate/maintenance, health/security, examination/academic representatives, and the designated owners of sensitive-report procedures.
5. Mark each route as **verified**, **proposed**, or **not configured**. Do not infer formal UET authority just from a title or org-chart position.

**Deliverable:** signed-off routing matrix, organization directory, policy/source register, and explicit out-of-scope cases.

### Phase 1 — Make the existing model reliable (near term)

1. Normalize organization units and replace free-form department strings with stable IDs; add campus, unit type, parent unit, status, and aliases.
2. Separate account, organizational position, authority assignment, and team queue; support multiple and time-bounded assignments.
3. Refactor complaint routing configuration to accept issue type + topic + campus/unit + sensitivity, with ordered rules, explanation, policy version, and effective dates.
4. Add route-preview and test fixtures for admins so every case can show “why this office, what happens next, and when it escalates.”
5. Add office calendars and university holiday dates; make response clocks configurable and auditable.
6. Add admin change audit/approval for route and permission changes and prevent self-granting or out-of-scope branch access.

**Deliverable:** a UET-shaped directory and routing engine that remains configurable as offices and assignments change.

### Phase 2 — Build formal service cases (next release)

1. Introduce service requests distinct from social complaints/posts; support private status tracking, multiple attachments, linked cases, and student-authorized follow-up.
2. Define policy-configured lifecycle states, handoffs, wait states, resolution records, reopen rules, and review/appeal pathways.
3. Introduce first-response and resolution targets, backups, queue workload, overdue alerts, and management dashboards by unit/campus.
4. Pilot 2–3 low-risk workflows with high student value (for example maintenance/IT/Wi-Fi, transport, or hostel facilities), selected with UET owners.
5. Measure routing accuracy, first response, resolution, transfer/reopen rate, and student clarity before expanding.

**Deliverable:** a small set of validated, end-to-end service workflows and adoption evidence.

### Phase 3 — Add protected grievance workflows (only with policy owners)

1. Configure restricted categories using the actual university-approved policy, current committee/focal-person roster, and applicable statutory process.
2. Implement safe confidential intake, minimal identity exposure, case-level access controls, conflict checks, secure communication, retention, and audit access review.
3. Keep formal investigation/discipline decisions with the competent human body; CampusSync tracks process and evidence access, not guilt or sanctions.
4. Validate against current UET rules, applicable law, and security/privacy review before pilot.

**Deliverable:** approved, tested protected-report process with explicit ownership and accountability.

### Phase 4 — University-wide insight and integration

1. Add de-identified cross-campus trend reporting and repeat-issue detection.
2. Integrate approved student/staff identity and authoritative campus/unit directories where access is available.
3. Publish service directory and policy knowledge pages with owner and last-reviewed dates.
4. Consider carefully bounded triage assistance only after collecting enough labeled, human-reviewed data and defining error handling.

**Deliverable:** a sustainable service-management layer with governance reporting, not just a collection of complaint inboxes.

## Decisions to make before implementation

1. Is CampusSync intended to be an official UET channel, a student-run coordination platform, or a pilot that could become official? This changes identity assurance, data retention, policy authority, and integrations.
2. Which campuses and populations are in initial scope (students only, or staff and affiliated colleges too)?
3. Which 2–3 service workflows have an office willing to own the queue and publish response targets?
4. Who is authorized to approve routes, grant permissions, and verify the directory as UET units change?
5. Which existing privacy, harassment, discipline, records-retention, and security policies must be followed, and which designated officers validate those implementations?

## Sources

Primary university sources were preferred. Pages and documents were accessed on 12 December 2026; current office-holder content is time-sensitive.

1. UET Lahore, [University Authorities](https://uet.edu.pk/about-uet/administration/university-authorities) — published descriptions of Senate, Syndicate, Academic Council, committees, faculties, deans and department chairs.
2. UET Lahore, [New Amended Act 2015 (PDF)](https://www.uet.edu.pk/academics/rule-regulations/institutional-and-orgainizational-rules/New-Amended-Act2015.pdf) — statutory authorities, powers and academic organization. Confirm later amendments/current legal text before implementation.
3. UET Lahore, [Administrative Branches](https://www.uet.edu.pk/about-uet/administration/administrative-branches) — office directory and published duties, including Registrar, Treasurer and Controller of Examinations.
4. UET Lahore, [University Management](https://www.uet.edu.pk/about-uet/administration/university-officers/index.html) — currently published officer, dean and chairperson listings; names are mutable.
5. UET Lahore, [Undergraduate Prospectus Fall 2026 (PDF)](https://admission.uet.edu.pk/uploads/downloads/2f6405b8-22a6-485e-b8aa-65deefb4c942.pdf) — current published non-teaching department heads and student-facing offices.
6. UET Lahore, [Sexual Harassment Policy (PDF)](https://www.uet.edu.pk/about-uet/administration/hec-polices/Documents/SEXUALHARASSMENT-POLICY.pdf) — published specialized reporting and inquiry routes; verify the current approved version and applicable procedures.
7. UET Lahore, [official contacts](https://www.uet.edu.pk/about-uet/introduction/-uet-contacts-/) and [administrative branches listing](https://uet.edu.pk/about-uet/administration/administrative-branches/index.html) — public-facing service directory evidence.

