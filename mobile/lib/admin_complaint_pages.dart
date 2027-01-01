import 'package:flutter/material.dart';

import 'admin_shared.dart';
import 'api_client.dart';

class ComplaintMergePage extends StatefulWidget {
  const ComplaintMergePage({required this.api, super.key});
  final CampusApiClient api;

  @override
  State<ComplaintMergePage> createState() => _ComplaintMergePageState();
}

class _ComplaintMergePageState extends State<ComplaintMergePage> {
  List<Map<String, dynamic>>? _posts;
  List<Map<String, dynamic>> _authorities = [];
  final Set<String> _selected = {};
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final values = await Future.wait([
        widget.api.posts(type: 'complaint'),
        widget.api.adminAuthorities(),
      ]);
      if (mounted) {
        setState(() {
          _posts = values[0];
          _authorities = values[1];
          _error = null;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  Future<void> _assign() async {
    if (_selected.length != 1) return;
    final authorityId = await showDialog<String>(
      context: context,
      builder: (context) => SimpleDialog(
        title: const Text('Assign complaint to'),
        children: [
          for (final authority in _authorities)
            SimpleDialogOption(
              onPressed: () =>
                  Navigator.pop(context, authority['id'] as String),
              child: Text(
                '${authority['displayName']} · ${authority['department']}',
              ),
            ),
        ],
      ),
    );
    if (authorityId == null) return;
    if (!mounted) return;
    final reason = await showDialog<String>(
      context: context,
      builder: (_) => const ReasonDialog(
        title: 'Reassign complaint',
        prompt: 'Explain why this complaint is being reassigned.',
      ),
    );
    if (reason == null) return;
    try {
      await widget.api.assignComplaint(
        postId: _selected.single,
        authorityId: authorityId,
        reason: reason,
      );
      if (mounted) setState(() => _selected.clear());
      await _load();
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          const SnackBar(content: Text('Complaint assignment updated.')),
        );
      }
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  Future<void> _merge() async {
    final reason = await showDialog<String>(
      context: context,
      builder: (_) => const ReasonDialog(
        title: 'Confirm complaint merge',
        prompt: 'Explain why these complaints belong to the same issue.',
      ),
    );
    if (reason == null) return;
    try {
      await widget.api.mergeComplaints(_selected.toList(), reason: reason);
      if (mounted) setState(() => _selected.clear());
      await _load();
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          const SnackBar(
            content: Text('Complaints merged into one shared group.'),
          ),
        );
      }
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  Future<void> _showHistory(String postId) async {
    try {
      final values = await Future.wait([
        widget.api.complaintAssignmentHistory(postId),
        widget.api.complaintMergeHistory(postId),
      ]);
      if (!mounted) return;
      final assignments = values[0];
      final merges = values[1];
      await showDialog<void>(
        context: context,
        builder: (context) => AlertDialog(
          title: const Text('Complaint history'),
          content: SizedBox(
            width: 440,
            height: 420,
            child: ListView(
              children: [
                const ListTile(
                  title: Text('Assignment history'),
                  dense: true,
                ),
                if (assignments.isEmpty)
                  const ListTile(title: Text('No assignments recorded.')),
                for (final event in assignments)
                  ListTile(
                    title: Text(
                      '${event['fromAuthority'] ?? 'Unassigned'} → '
                      '${event['toAuthority'] ?? 'Unassigned'}',
                    ),
                    subtitle: Text(
                      '${event['source']} · ${event['reason']} · ${event['assignedAt']}',
                    ),
                  ),
                const Divider(),
                const ListTile(title: Text('Merge history'), dense: true),
                if (merges.isEmpty)
                  const ListTile(title: Text('No merge changes recorded.')),
                for (final event in merges)
                  ListTile(
                    title: Text('${event['action']} · ${event['actor'] ?? 'System'}'),
                    subtitle: Text('${event['reason']} · ${event['createdAt']}'),
                  ),
              ],
            ),
          ),
          actions: [
            TextButton(
              onPressed: () => Navigator.pop(context),
              child: const Text('Close'),
            ),
          ],
        ),
      );
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  Future<void> _unmerge(Map<String, dynamic> post) async {
    final reason = await showDialog<String>(
      context: context,
      builder: (_) => const ReasonDialog(
        title: 'Unmerge complaint',
        prompt: 'Explain why this complaint should leave the shared group.',
      ),
    );
    if (reason == null || !mounted) return;
    try {
      await widget.api.unmergeComplaint(
        groupId: post['mergedGroupId'] as String,
        postId: post['id'] as String,
        reason: reason,
      );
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
    final posts = _posts;
    if (posts == null) return const Center(child: CircularProgressIndicator());
    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.all(12),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: [
              FilledButton.icon(
                onPressed: _selected.length < 2 ? null : _merge,
                icon: const Icon(Icons.merge_type),
                label: Text('Merge ${_selected.length} selected complaints'),
              ),
              const SizedBox(height: 8),
              OutlinedButton.icon(
                onPressed: _selected.length == 1 && _authorities.isNotEmpty
                    ? _assign
                    : null,
                icon: const Icon(Icons.person_pin_outlined),
                label: const Text('Assign selected complaint'),
              ),
              if (_authorities.isEmpty)
                Text(
                  'Create an authority account before assigning complaints.',
                  textAlign: TextAlign.center,
                  style: TextStyle(
                    fontSize: 12,
                    color: Theme.of(context).colorScheme.onSurface,
                  ),
                ),
            ],
          ),
        ),
        Expanded(
          child: ListView(
            children: [
              for (final post in posts)
                CheckboxListTile(
                  value: _selected.contains(post['id']),
                  title: Text(post['title'] as String),
                  subtitle: Text(
                    '${post['author']} · ${post['category']} · ${post['status']}',
                  ),
                  secondary: Row(
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      if (post['mergedGroupId'] != null)
                        IconButton(
                          tooltip: 'Unmerge complaint',
                          onPressed: () => _unmerge(post),
                          icon: const Icon(Icons.merge_type, color: Colors.deepPurple),
                        ),
                      IconButton(
                        tooltip: 'View complaint history',
                        onPressed: () => _showHistory(post['id'] as String),
                        icon: const Icon(Icons.history),
                      ),
                    ],
                  ),
                  onChanged: (selected) => setState(() {
                    final id = post['id'] as String;
                    if (selected == true) {
                      _selected.add(id);
                    } else {
                      _selected.remove(id);
                    }
                  }),
                ),
              if (posts.isEmpty)
                const AdminEmptyCard('No complaints available to merge.'),
            ],
          ),
        ),
      ],
    );
  }
}

class AccountModerationPage extends StatefulWidget {
  const AccountModerationPage({required this.api, super.key});
  final CampusApiClient api;

  @override
  State<AccountModerationPage> createState() => _AccountModerationPageState();
}

class _AccountModerationPageState extends State<AccountModerationPage> {
  final _query = TextEditingController();
  List<Map<String, dynamic>> _accounts = [];
  String? _error;

  @override
  void dispose() {
    _query.dispose();
    super.dispose();
  }

  Future<void> _search() async {
    try {
      final results = await widget.api.searchAccounts(_query.text.trim());
      if (mounted) {
        setState(() {
          _accounts = results;
          _error = null;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  Future<void> _moderate(String accountId, String action) async {
    int? days;
    if (action == 'temporary_ban') {
      days = await showDialog<int>(
        context: context,
        builder: (_) => const BanDurationDialog(),
      );
      if (days == null) return;
    }
    try {
      await widget.api.moderateAccount(
        accountId: accountId,
        action: action,
        banDays: days,
      );
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          const SnackBar(content: Text('Account moderation action saved.')),
        );
      }
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  @override
  Widget build(BuildContext context) => Column(
    children: [
      Padding(
        padding: const EdgeInsets.all(12),
        child: TextField(
          controller: _query,
          onSubmitted: (_) => _search(),
          decoration: InputDecoration(
            labelText: 'Search username, department, or registration number',
            suffixIcon: IconButton(
              onPressed: _search,
              icon: const Icon(Icons.search),
            ),
          ),
        ),
      ),
      if (_error != null) Text(_error!),
      Expanded(
        child: ListView(
          children: [
            for (final account in _accounts)
              ListTile(
                title: Text(account['displayName'] as String),
                subtitle: Text(
                  '@${account['username']} · ${account['department']}',
                ),
                trailing: PopupMenuButton<String>(
                  onSelected: (action) =>
                      _moderate(account['id'] as String, action),
                  itemBuilder: (_) => const [
                    PopupMenuItem(value: 'block', child: Text('Block account')),
                    PopupMenuItem(
                      value: 'unblock',
                      child: Text('Unblock account'),
                    ),
                    PopupMenuItem(
                      value: 'temporary_ban',
                      child: Text('Temporary ban'),
                    ),
                    PopupMenuItem(
                      value: 'clear_ban',
                      child: Text('Clear temporary ban'),
                    ),
                  ],
                ),
              ),
          ],
        ),
      ),
    ],
  );
}

class MonthlyReportPage extends StatefulWidget {
  const MonthlyReportPage({required this.api, super.key});
  final CampusApiClient api;

  @override
  State<MonthlyReportPage> createState() => _MonthlyReportPageState();
}

class _MonthlyReportPageState extends State<MonthlyReportPage> {
  Map<String, dynamic>? _report;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final report = await widget.api.monthlyComplaintReport();
      if (mounted) {
        setState(() {
          _report = report;
          _error = null;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  @override
  Widget build(BuildContext context) {
    if (_error != null) {
      return AdminErrorPanel(message: _error!, onRetry: _load);
    }
    final report = _report;
    if (report == null) return const Center(child: CircularProgressIndicator());
    final summary = report['summary'] as Map<String, dynamic>;
    final categories = summary['categories'] as Map<String, dynamic>? ?? {};
    final statuses = summary['statuses'] as Map<String, dynamic>? ?? {};
    return ListView(
      padding: const EdgeInsets.all(16),
      children: [
        Text('Report month: ${report['month']}'),
        Text('Generated: ${report['generatedAt']}'),
        ListTile(
          title: const Text('Complaints submitted'),
          trailing: Text('${report['complaintCount']}'),
        ),
        ListTile(
          title: const Text('Similar complaint groups'),
          trailing: Text('${report['similarGroupCount']}'),
        ),
        const Divider(),
        const Text(
          'By category',
          style: TextStyle(fontWeight: FontWeight.w700),
        ),
        for (final entry in categories.entries)
          ListTile(title: Text(entry.key), trailing: Text('${entry.value}')),
        const Text('By status', style: TextStyle(fontWeight: FontWeight.w700)),
        for (final entry in statuses.entries)
          ListTile(title: Text(entry.key), trailing: Text('${entry.value}')),
        OutlinedButton.icon(
          onPressed: _load,
          icon: const Icon(Icons.refresh),
          label: const Text('Regenerate report'),
        ),
      ],
    );
  }
}
