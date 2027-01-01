import 'package:flutter/material.dart';

import 'admin_shared.dart';
import 'api_client.dart';

class AdminReportsPage extends StatefulWidget {
  const AdminReportsPage({required this.api, super.key});

  final CampusApiClient api;

  @override
  State<AdminReportsPage> createState() => _AdminReportsPageState();
}

class _AdminReportsPageState extends State<AdminReportsPage> {
  List<Map<String, dynamic>>? _reports;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final reports = await widget.api.reports(status: 'pending');
      if (mounted) {
        setState(() {
          _reports = reports;
          _error = null;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  Future<void> _review(Map<String, dynamic> report, String action) async {
    if (action != 'dismiss') {
      final confirmed = await confirmAction(
        context,
        title: 'Confirm moderation action?',
        message: 'This action cannot be undone.',
        confirmLabel: 'Apply',
        isDestructive: true,
      );
      if (!mounted || !confirmed) return;
    }
    int? banDays;
    if (action == 'temporary_ban') {
      banDays = await showDialog<int>(
        context: context,
        builder: (_) => const BanDurationDialog(),
      );
      if (banDays == null) return;
    }
    try {
      if (report['reportType'] == 'comment') {
        await widget.api.reviewCommentReport(
          reportId: report['id'] as String,
          action: action,
        );
      } else {
        await widget.api.reviewReport(
          reportId: report['id'] as String,
          action: action,
          banDays: banDays,
        );
      }
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  String _reportTitle(Map<String, dynamic> report) {
    final target =
        report[report['reportType'] == 'comment' ? 'comment' : 'post'];
    if (target is Map<String, dynamic>) {
      final text = target[report['reportType'] == 'comment' ? 'body' : 'title'];
      if (text is String) return text;
    }
    return report['reportType'] == 'comment'
        ? '[Deleted Comment]'
        : '[Deleted Post]';
  }

  String _reportAuthor(Map<String, dynamic> report) {
    final target =
        report[report['reportType'] == 'comment' ? 'comment' : 'post'];
    if (target is Map<String, dynamic> && target['author'] is String) {
      return target['author'] as String;
    }
    return 'Unknown';
  }

  @override
  Widget build(BuildContext context) {
    if (_error != null) {
      return AdminErrorPanel(message: _error!, onRetry: _load);
    }
    final reports = _reports;
    if (reports == null) {
      return const Center(child: CircularProgressIndicator());
    }
    return RefreshIndicator(
      onRefresh: _load,
      child: reports.isEmpty
          ? ListView(
              physics: const AlwaysScrollableScrollPhysics(),
              children: const [
                SizedBox(height: 100),
                Center(child: Text('No pending reports.')),
              ],
            )
          : ListView(
              physics: const AlwaysScrollableScrollPhysics(),
              padding: const EdgeInsets.all(12),
              children: [
                for (final report in reports)
                  Card(
                    child: Padding(
                      padding: const EdgeInsets.all(14),
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text(
                            _reportTitle(report),
                            style: const TextStyle(fontWeight: FontWeight.w700),
                          ),
                          Text(
                            'Reported by ${(report['reporter'] as Map<String, dynamic>?)?['displayName'] as String? ?? 'Unknown'} · '
                            'Author ${_reportAuthor(report)}',
                            style: const TextStyle(
                              fontSize: 12,
                            ).copyWith(
                              color: Theme.of(context)
                                  .colorScheme
                                  .onSurfaceVariant,
                            ),
                          ),
                          const SizedBox(height: 6),
                          Text('Reason: ${report['reason']}'),
                          if (report['adminNotes'] != null)
                            Text('Notes: ${report['adminNotes']}'),
                          Wrap(
                            spacing: 6,
                            children: [
                              TextButton(
                                onPressed: () => _review(report, 'dismiss'),
                                child: const Text('Dismiss'),
                              ),
                              if (report['reportType'] == 'comment')
                                TextButton(
                                  onPressed: () =>
                                      _review(report, 'hide_comment'),
                                  child: const Text('Hide comment'),
                                )
                              else ...[
                                TextButton(
                                  onPressed: () =>
                                      _review(report, 'remove_post'),
                                  child: const Text('Remove post'),
                                ),
                                TextButton(
                                  onPressed: () =>
                                      _review(report, 'block_account'),
                                  child: const Text('Block author'),
                                ),
                                TextButton(
                                  onPressed: () =>
                                      _review(report, 'temporary_ban'),
                                  child: const Text('Temporary ban'),
                                ),
                              ],
                            ],
                          ),
                        ],
                      ),
                    ),
                  ),
              ],
            ),
    );
  }
}

class EventReviewPage extends StatefulWidget {
  const EventReviewPage({required this.api, super.key});

  final CampusApiClient api;

  @override
  State<EventReviewPage> createState() => _EventReviewPageState();
}

class _EventReviewPageState extends State<EventReviewPage> {
  List<Map<String, dynamic>>? _events;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final events = await widget.api.eventsForReview();
      if (mounted) {
        setState(() {
          _events = events;
          _error = null;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  Future<void> _decide(String postId, String decision) async {
    if (decision == 'rejected' &&
        !await confirmAction(
          context,
          title: 'Reject event?',
          message: 'The event will remain private.',
          confirmLabel: 'Reject',
          isDestructive: true,
        )) {
      return;
    }
    try {
      await widget.api.decideEvent(postId, decision);
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  @override
  Widget build(BuildContext context) {
    if (_error != null) {
      return AdminErrorPanel(message: _error!, onRetry: _load);
    }
    final events = _events;
    if (events == null) return const Center(child: CircularProgressIndicator());
    return RefreshIndicator(
      onRefresh: _load,
      child: events.isEmpty
          ? ListView(
              physics: const AlwaysScrollableScrollPhysics(),
              children: const [
                SizedBox(height: 100),
                Center(child: Text('No events awaiting approval.')),
              ],
            )
          : ListView(
              children: [
                for (final event in events)
                  Card(
                    margin: const EdgeInsets.all(12),
                    child: Padding(
                      padding: const EdgeInsets.all(14),
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text(
                            event['title'] as String,
                            style: const TextStyle(fontWeight: FontWeight.w700),
                          ),
                          Text('Submitted by ${event['author']}'),
                          if (event['venue'] is String)
                            Text(
                              '${event['venue']} · ${event['category']} · '
                              '${DateTime.parse(event['startsAt'] as String).toLocal()}',
                              style: const TextStyle(fontSize: 12),
                            ),
                          const SizedBox(height: 6),
                          Text(event['body'] as String),
                          Row(
                            children: [
                              TextButton(
                                onPressed: () =>
                                    _decide(event['id'] as String, 'rejected'),
                                child: const Text('Reject'),
                              ),
                              const Spacer(),
                              FilledButton(
                                onPressed: () =>
                                    _decide(event['id'] as String, 'approved'),
                                child: const Text('Approve'),
                              ),
                            ],
                          ),
                        ],
                      ),
                    ),
                  ),
              ],
            ),
    );
  }
}
