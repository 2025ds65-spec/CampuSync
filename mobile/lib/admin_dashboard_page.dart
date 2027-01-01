import 'package:flutter/material.dart';

import 'admin_complaint_pages.dart';
import 'admin_management_pages.dart';
import 'admin_review_pages.dart';
import 'admin_shared.dart';
import 'api_client.dart';
import 'authority_pages.dart';
import 'feed_page.dart';

class AdminDashboardPage extends StatefulWidget {
  const AdminDashboardPage({
    required this.api,
    required this.account,
    super.key,
  });

  final CampusApiClient api;
  final Map<String, dynamic> account;

  @override
  State<AdminDashboardPage> createState() => _AdminDashboardPageState();
}

class _AdminDashboardPageState extends State<AdminDashboardPage> {
  Map<String, dynamic>? _data;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final result = await widget.api.adminDashboard();
      if (mounted) {
        setState(() {
          _data = result;
          _error = null;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    } catch (_) {
      if (mounted) {
        setState(
          () => _error = 'Connection failed. Check your network and try again.',
        );
      }
    }
  }

  Future<void> _composePost() async {
    final published = await showModalBottomSheet<bool>(
      context: context,
      isScrollControlled: true,
      useSafeArea: true,
      builder: (_) => CreatePostSheet(api: widget.api, account: widget.account),
    );
    if (published == true && mounted) {
      ScaffoldMessenger.of(context).showSnackBar(
        const SnackBar(content: Text('Your post has been published.')),
      );
    }
  }

  void _open(Widget page, String title) {
    Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (_) => Scaffold(
          appBar: AppBar(title: Text(title)),
          body: page,
        ),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final data = _data;
    if (_error != null) {
      return AdminErrorPanel(message: _error!, onRetry: _load);
    }
    if (data == null) return const Center(child: CircularProgressIndicator());
    final actions = [
      _AdminAction(
        'Create / manage accounts & authorities',
        'Provision students, authorities, verified event organizers, and staff.',
        Icons.verified_user_outlined,
        () => _open(
          AuthorityManagementPage(api: widget.api),
          'Accounts and authority structure',
        ),
      ),
      _AdminAction(
        'Manage society profiles',
        'Review society status, publishing permissions, and member counts.',
        Icons.groups_outlined,
        () =>
            _open(SocietyManagementPage(api: widget.api), 'Society management'),
      ),
      _AdminAction(
        'Complaint routing',
        'Set primary and backup authorities and review route history.',
        Icons.alt_route,
        () => _open(ComplaintRoutesPage(api: widget.api), 'Complaint routing'),
      ),
      _AdminAction(
        'Search / moderate accounts',
        'Block accounts, apply temporary bans, or restore access.',
        Icons.manage_accounts_outlined,
        () =>
            _open(AccountModerationPage(api: widget.api), 'Account moderation'),
      ),
      _AdminAction(
        'Review fallback escalations',
        'Handle overdue complaints routed to the system administrator.',
        Icons.priority_high,
        () => _open(
          AuthorityComplaintsPage(api: widget.api, initialQueue: 'escalated'),
          'Fallback escalations',
        ),
      ),
      _AdminAction(
        'Review content reports',
        'Moderate reported posts and comments.',
        Icons.flag_outlined,
        () => _open(AdminReportsPage(api: widget.api), 'Content reports'),
      ),
      _AdminAction(
        'Review event submissions',
        'Approve or reject submitted campus events.',
        Icons.event_outlined,
        () => _open(EventReviewPage(api: widget.api), 'Event review'),
      ),
      _AdminAction(
        'Merge / assign complaints',
        'Consolidate duplicates, unmerge issues, reassign, and inspect history.',
        Icons.merge_type,
        () =>
            _open(ComplaintMergePage(api: widget.api), 'Complaint operations'),
      ),
      _AdminAction(
        'Authority performance',
        'Inspect complaint resolution and department-level analytics.',
        Icons.analytics_outlined,
        () => _open(
          ExecutiveDashboardPage(api: widget.api),
          'Executive performance',
        ),
      ),
      _AdminAction(
        'Authority leaderboard',
        'Review performance rankings and recorded ratings.',
        Icons.leaderboard_outlined,
        () => _open(LeaderboardPage(api: widget.api), 'Authority leaderboard'),
      ),
      _AdminAction(
        'Generate monthly complaint report',
        'Summarize complaint volume, category, status, and merged groups.',
        Icons.summarize_outlined,
        () => _open(MonthlyReportPage(api: widget.api), 'Monthly report'),
      ),
      _AdminAction(
        'Publish an announcement',
        'Post verified campus-wide information.',
        Icons.campaign_outlined,
        _composePost,
      ),
    ];
    return RefreshIndicator(
      onRefresh: _load,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.all(16),
        children: [
          Container(
            padding: const EdgeInsets.all(22),
            decoration: BoxDecoration(
              gradient: const LinearGradient(
                colors: [
                  Color(0xFF123E35),
                  Color(0xFF1E7057),
                  Color(0xFF35896B),
                ],
                begin: Alignment.topLeft,
                end: Alignment.bottomRight,
              ),
              borderRadius: BorderRadius.circular(28),
              boxShadow: const [
                BoxShadow(
                  color: Color(0x29155C49),
                  blurRadius: 22,
                  offset: Offset(0, 10),
                ),
              ],
            ),
            child: Row(
              children: [
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Container(
                        padding: const EdgeInsets.symmetric(
                          horizontal: 10,
                          vertical: 5,
                        ),
                        decoration: BoxDecoration(
                          color: Colors.white.withValues(alpha: 0.14),
                          borderRadius: BorderRadius.circular(30),
                        ),
                        child: const Text(
                          'CAMPUS OPERATIONS',
                          style: TextStyle(
                            color: Color(0xFFE1F1E7),
                            fontSize: 10,
                            fontWeight: FontWeight.w800,
                            letterSpacing: 1.1,
                          ),
                        ),
                      ),
                      const SizedBox(height: 13),
                      Text(
                        'Welcome, ${widget.account['displayName'] ?? 'Administrator'}',
                        style: Theme.of(context).textTheme.titleLarge
                            ?.copyWith(color: Colors.white, fontSize: 23),
                      ),
                      const SizedBox(height: 5),
                      const Text(
                        'Your campus, at a glance.',
                        style: TextStyle(
                          color: Color(0xFFD7EADF),
                          fontSize: 13,
                        ),
                      ),
                    ],
                  ),
                ),
                const SizedBox(width: 12),
                Container(
                  width: 56,
                  height: 56,
                  decoration: BoxDecoration(
                    color: Colors.white.withValues(alpha: 0.14),
                    borderRadius: BorderRadius.circular(20),
                    border: Border.all(
                      color: Colors.white.withValues(alpha: 0.18),
                    ),
                  ),
                  child: const Icon(
                    Icons.auto_awesome_rounded,
                    color: Color(0xFFFFD9A8),
                    size: 27,
                  ),
                ),
              ],
            ),
          ),
          const SizedBox(height: 18),
          Text(
            'Today at CampusSync',
            style: Theme.of(context).textTheme.titleLarge,
          ),
          const SizedBox(height: 10),
          Wrap(
            spacing: 10,
            runSpacing: 10,
            children: [
              _MetricCard(
                label: 'Pending content reports',
                value: data['pendingReports'],
              ),
              _MetricCard(
                label: 'Action-required complaints',
                value: data['actionRequiredComplaints'],
              ),
              _MetricCard(
                label: 'Fallback escalations',
                value: data['fallbackEscalations'],
              ),
              _MetricCard(
                label: 'Email delivery failures (24h)',
                value: data['failedEmailDeliveries'],
              ),
              _MetricCard(
                label: 'Events awaiting review',
                value: data['pendingEvents'],
              ),
              _MetricCard(
                label: 'Posted complaints',
                value: data['postedComplaints'],
              ),
              _MetricCard(
                label: 'Working complaints',
                value: data['workingComplaints'],
              ),
              _MetricCard(
                label: 'Resolved complaints',
                value: data['resolvedComplaints'],
              ),
              _MetricCard(
                label: 'Student accounts',
                value: data['verifiedStudents'],
              ),
              _MetricCard(
                label: 'Merged issue groups',
                value: data['mergedGroups'],
              ),
            ],
          ),
          const SizedBox(height: 20),
          for (final action in actions)
            Card(
              margin: const EdgeInsets.only(bottom: 9),
              child: ListTile(
                contentPadding: const EdgeInsets.symmetric(
                  horizontal: 15,
                  vertical: 5,
                ),
                leading: Container(
                  width: 44,
                  height: 44,
                  decoration: BoxDecoration(
                    color: const Color(0xFFE7F1E9),
                    borderRadius: BorderRadius.circular(15),
                  ),
                  child: Icon(action.icon, color: campusGreen, size: 21),
                ),
                title: Text(
                  action.title,
                  style: const TextStyle(fontWeight: FontWeight.w700),
                ),
                subtitle: Text(action.description),
                trailing: Container(
                  width: 32,
                  height: 32,
                  decoration: BoxDecoration(
                    color: const Color(0xFFF1F4EF),
                    borderRadius: BorderRadius.circular(12),
                  ),
                  child: const Icon(Icons.arrow_forward_rounded, size: 16),
                ),
                onTap: action.onTap,
              ),
            ),
        ],
      ),
    );
  }
}

class _AdminAction {
  const _AdminAction(this.title, this.description, this.icon, this.onTap);
  final String title;
  final String description;
  final IconData icon;
  final VoidCallback onTap;
}

class _MetricCard extends StatelessWidget {
  const _MetricCard({required this.label, required this.value});
  final String label;
  final dynamic value;

  @override
  Widget build(BuildContext context) => TweenAnimationBuilder<double>(
    tween: Tween(begin: 0.92, end: 1),
    duration: const Duration(milliseconds: 460),
    curve: Curves.easeOutBack,
    builder: (context, scale, child) => Opacity(
      opacity: ((scale - 0.92) / 0.08).clamp(0, 1),
      child: Transform.scale(scale: scale, child: child),
    ),
    child: SizedBox(
      width: 155,
      child: Card(
        child: Padding(
          padding: const EdgeInsets.all(15),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Row(
                children: [
                  Expanded(
                    child: AnimatedSwitcher(
                      duration: const Duration(milliseconds: 260),
                      transitionBuilder: (child, animation) => FadeTransition(
                        opacity: animation,
                        child: SlideTransition(
                          position: Tween<Offset>(
                            begin: const Offset(0, 0.25),
                            end: Offset.zero,
                          ).animate(animation),
                          child: child,
                        ),
                      ),
                      child: Text(
                        value?.toString() ?? '0',
                        key: ValueKey(value),
                        style: Theme.of(context).textTheme.headlineSmall
                            ?.copyWith(color: campusGreen, fontSize: 27),
                      ),
                    ),
                  ),
                  Container(
                    width: 30,
                    height: 30,
                    decoration: BoxDecoration(
                      color: const Color(0xFFE6F1E9),
                      borderRadius: BorderRadius.circular(11),
                    ),
                    child: Icon(
                      _metricIcon(label),
                      size: 16,
                      color: campusGreen,
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 5),
              Text(
                label,
                maxLines: 2,
                overflow: TextOverflow.ellipsis,
                style: Theme.of(context).textTheme.bodySmall
                    ?.copyWith(fontWeight: FontWeight.w600),
              ),
            ],
          ),
        ),
      ),
    ),
  );

  IconData _metricIcon(String label) => switch (label) {
    'Pending content reports' => Icons.flag_outlined,
    'Action-required complaints' ||
    'Working complaints' => Icons.assignment_late_outlined,
    'Fallback escalations' => Icons.priority_high_rounded,
    'Email delivery failures (24h)' => Icons.mark_email_unread_outlined,
    'Events awaiting review' => Icons.event_busy_outlined,
    'Posted complaints' || 'Resolved complaints' => Icons.task_alt_rounded,
    'Student accounts' => Icons.groups_2_outlined,
    'Merged issue groups' => Icons.merge_rounded,
    _ => Icons.insights_rounded,
  };
}
