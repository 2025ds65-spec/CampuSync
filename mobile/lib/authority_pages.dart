import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:image_picker/image_picker.dart';

import 'admin_shared.dart';
import 'api_client.dart';

String _authorityStatusLabel(String status) =>
    status == 'awaiting_student' ? 'Awaiting student' : adminCapitalize(status);

class AuthorityDashboardPage extends StatefulWidget {
  const AuthorityDashboardPage({
    required this.api,
    required this.account,
    super.key,
  });

  final CampusApiClient api;
  final Map<String, dynamic> account;

  @override
  State<AuthorityDashboardPage> createState() => _AuthorityDashboardPageState();
}

class _AuthorityDashboardPageState extends State<AuthorityDashboardPage> {
  Map<String, List<Map<String, dynamic>>> _complaints = {};
  List<Map<String, dynamic>> _escalatedComplaints = [];
  Map<String, dynamic>? _notifications;
  String? _error;
  bool _loading = true;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    setState(() {
      _loading = true;
      _error = null;
    });
    try {
      final values = await Future.wait([
        widget.api.authorityComplaints(status: 'posted'),
        widget.api.authorityComplaints(status: 'working'),
        widget.api.authorityComplaints(status: 'awaiting_student'),
        widget.api.authorityComplaints(status: 'resolved'),
        widget.api.authorityNotifications(),
        widget.api.authorityComplaints(queue: 'escalated'),
      ]);
      if (!mounted) return;
      setState(() {
        _complaints = {
          'posted': values[0] as List<Map<String, dynamic>>,
          'working': values[1] as List<Map<String, dynamic>>,
          'awaiting_student': values[2] as List<Map<String, dynamic>>,
          'resolved': values[3] as List<Map<String, dynamic>>,
        };
        _notifications = values[4] as Map<String, dynamic>;
        _escalatedComplaints = values[5] as List<Map<String, dynamic>>;
        _loading = false;
      });
    } on CampusApiException catch (error) {
      if (mounted) {
        setState(() {
          _error = error.message;
          _loading = false;
        });
      }
    }
  }

  void _openStatus(String status) {
    Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (_) => Scaffold(
          appBar: AppBar(
            title: Text('${_authorityStatusLabel(status)} complaints'),
          ),
          body: AuthorityComplaintsPage(api: widget.api, initialStatus: status),
        ),
      ),
    );
  }

  void _openEscalatedQueue() {
    Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (_) => Scaffold(
          appBar: AppBar(title: const Text('Escalated complaints')),
          body: AuthorityComplaintsPage(
            api: widget.api,
            initialQueue: 'escalated',
          ),
        ),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    if (_loading) return const Center(child: CircularProgressIndicator());
    if (_error != null) {
      return AdminErrorPanel(message: _error!, onRetry: _load);
    }
    final unread = _notifications?['unreadCount'] ?? 0;
    return RefreshIndicator(
      onRefresh: _load,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.all(16),
        children: [
          Text(
            'Assigned complaint workload',
            style: Theme.of(context).textTheme.titleMedium
                ?.copyWith(fontWeight: FontWeight.w700),
          ),
          const SizedBox(height: 10),
          for (final status in [
            'posted',
            'working',
            'awaiting_student',
            'resolved',
          ])
            Card(
              child: ListTile(
                leading: CircleAvatar(
                  backgroundColor: const Color(0xFFEAF4ED),
                  child: Text('${_complaints[status]!.length}'),
                ),
                title: Text('${_authorityStatusLabel(status)} complaints'),
                subtitle: Text(
                  status == 'posted'
                      ? 'Newly assigned and awaiting action'
                      : status == 'working'
                      ? 'In progress'
                      : status == 'awaiting_student'
                      ? 'Waiting for a student response'
                      : 'Completed and ready for review',
                ),
                trailing: const Icon(Icons.chevron_right),
                onTap: () => _openStatus(status),
              ),
            ),
          Card(
            child: ListTile(
              leading: CircleAvatar(
                backgroundColor: const Color(0xFFEAF4ED),
                child: Text('${_escalatedComplaints.length}'),
              ),
              title: const Text('Escalated complaints'),
              subtitle: const Text(
                'Cases requiring supervisor or backup attention',
              ),
              trailing: const Icon(Icons.chevron_right),
              onTap: _openEscalatedQueue,
            ),
          ),
          Card(
            child: ListTile(
              leading: Badge(
                label: Text('$unread'),
                isLabelVisible: unread > 0,
                child: const Icon(Icons.notifications_active_outlined),
              ),
              title: const Text('Authority notifications'),
              subtitle: const Text(
                'New assignments, escalations, and student replies',
              ),
              onTap: () => Navigator.of(context).push(
                MaterialPageRoute<void>(
                  builder: (_) => Scaffold(
                    appBar: AppBar(
                      title: const Text('Authority notifications'),
                    ),
                    body: AuthorityNotificationsPage(
                      api: widget.api,
                      account: widget.account,
                    ),
                  ),
                ),
              ),
            ),
          ),
        ],
      ),
    );
  }
}

class AuthorityComplaintsPage extends StatefulWidget {
  const AuthorityComplaintsPage({
    required this.api,
    this.initialStatus,
    this.initialQueue = 'assigned',
    super.key,
  });

  final CampusApiClient api;
  final String? initialStatus;
  final String initialQueue;

  @override
  State<AuthorityComplaintsPage> createState() =>
      _AuthorityComplaintsPageState();
}

class _AuthorityComplaintsPageState extends State<AuthorityComplaintsPage> {
  List<Map<String, dynamic>> _complaints = [];
  final Set<String> _selected = {};
  String? _status;
  String _queue = 'assigned';
  String? _error;
  bool _loading = true;

  @override
  void initState() {
    super.initState();
    _status = widget.initialStatus;
    _queue = widget.initialQueue;
    _load();
  }

  Future<void> _load() async {
    setState(() {
      _loading = true;
      _error = null;
    });
    try {
      final complaints = await widget.api.authorityComplaints(
        status: _status,
        queue: _queue,
      );
      if (mounted) {
        setState(() {
          _complaints = complaints;
          _loading = false;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) {
        setState(() {
          _error = error.message;
          _loading = false;
        });
      }
    }
  }

  Future<void> _update(Map<String, dynamic> complaint) async {
    final result = await showDialog<_ComplaintUpdateData>(
      context: context,
      builder: (_) => const _ComplaintUpdateDialog(),
    );
    if (result == null) return;
    try {
      final mediaIds = <String>[];
      for (final file in result.isInternal ? const <XFile>[] : result.media) {
        mediaIds.add(await widget.api.uploadMedia(file));
      }
      await widget.api.updateComplaint(
        postId: complaint['id'] as String,
        status: result.status,
        body: result.body,
        isInternal: result.isInternal,
        mediaIds: mediaIds,
      );
      await _load();
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          SnackBar(
            content: Text(
              result.isInternal
                  ? 'Internal note saved.'
                  : 'Public update saved.',
            ),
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

  Future<void> _claim(Map<String, dynamic> complaint, bool claim) async {
    try {
      await widget.api.claimTeamComplaint(
        complaint['id'] as String,
        claim: claim,
      );
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  Future<void> _reassign(Map<String, dynamic> complaint) async {
    try {
      final authorities = await widget.api.authorities();
      if (!mounted) return;
      final selected = await showDialog<_ReassignmentChoice>(
        context: context,
        builder: (_) => _ReassignmentDialog(authorities: authorities),
      );
      if (selected == null) return;
      await widget.api.reassignComplaint(
        postId: complaint['id'] as String,
        authorityId: selected.authorityId,
        reason: selected.reason,
      );
      await _load();
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          const SnackBar(
            content: Text('Complaint reassigned with an audit reason.'),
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

  Future<void> _changePriority(
    Map<String, dynamic> complaint,
    String priority,
  ) async {
    try {
      await widget.api.updateComplaintPriority(
        postId: complaint['id'] as String,
        priority: priority,
      );
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  Future<void> _changeCategory(Map<String, dynamic> complaint) async {
    try {
      final categories = await widget.api.complaintCategories();
      if (!mounted) return;
      final category = await showDialog<String>(
        context: context,
        builder: (context) => SimpleDialog(
          title: const Text('Change complaint category'),
          children: [
            for (final option in categories)
              SimpleDialogOption(
                onPressed: () => Navigator.pop(context, option),
                child: Text(option),
              ),
          ],
        ),
      );
      if (category == null) return;
      await widget.api.updateComplaintCategory(
        postId: complaint['id'] as String,
        category: category,
      );
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  Future<void> _mergeSelected() async {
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
          const SnackBar(content: Text('Assigned complaints merged.')),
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
  Widget build(BuildContext context) {
    if (_loading) return const Center(child: CircularProgressIndicator());
    if (_error != null) {
      return AdminErrorPanel(message: _error!, onRetry: _load);
    }
    return Column(
      children: [
        SingleChildScrollView(
          scrollDirection: Axis.horizontal,
          padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
          child: Row(
            children: [
              for (final status in [
                null,
                'posted',
                'working',
                'awaiting_student',
                'resolved',
              ])
                Padding(
                  padding: const EdgeInsets.only(right: 6),
                  child: ChoiceChip(
                    label: Text(
                      status == null ? 'All' : _authorityStatusLabel(status),
                    ),
                    selected: _status == status,
                    onSelected: (_) {
                      setState(() {
                        _status = status;
                        _selected.clear();
                      });
                      _load();
                    },
                  ),
                ),
              SingleChildScrollView(
                scrollDirection: Axis.horizontal,
                padding: const EdgeInsets.symmetric(
                  horizontal: 12,
                  vertical: 4,
                ),
                child: Row(
                  children: [
                    for (final queue in ['assigned', 'oversight', 'escalated'])
                      Padding(
                        padding: const EdgeInsets.only(right: 6),
                        child: ChoiceChip(
                          label: Text(adminCapitalize(queue)),
                          selected: _queue == queue,
                          onSelected: (_) {
                            setState(() {
                              _queue = queue;
                              _selected.clear();
                            });
                            _load();
                          },
                        ),
                      ),
                  ],
                ),
              ),
            ],
          ),
        ),
        Padding(
          padding: const EdgeInsets.fromLTRB(12, 0, 12, 8),
          child: SizedBox(
            width: double.infinity,
            child: OutlinedButton.icon(
              onPressed: _selected.length < 2 ? null : _mergeSelected,
              icon: const Icon(Icons.merge_type),
              label: Text('Merge ${_selected.length} selected complaints'),
            ),
          ),
        ),
        Expanded(
          child: RefreshIndicator(
            onRefresh: _load,
            child: _complaints.isEmpty
                ? ListView(
                    physics: const AlwaysScrollableScrollPhysics(),
                    children: const [
                      SizedBox(height: 100),
                      Center(child: Text('No complaints in this section.')),
                    ],
                  )
                : ListView.builder(
                    physics: const AlwaysScrollableScrollPhysics(),
                    itemCount: _complaints.length,
                    itemBuilder: (context, index) {
                      final complaint = _complaints[index];
                      return Card(
                        margin: const EdgeInsets.symmetric(
                          horizontal: 12,
                          vertical: 6,
                        ),
                        child: ListTile(
                          leading: Checkbox(
                            value: _selected.contains(complaint['id']),
                            onChanged: complaint['canMerge'] == true
                                ? (selected) => setState(() {
                                    final id = complaint['id'] as String;
                                    if (selected == true) {
                                      _selected.add(id);
                                    } else {
                                      _selected.remove(id);
                                    }
                                  })
                                : null,
                          ),
                          title: Text(complaint['title'] as String),
                          subtitle: Text(
                            [
                              complaint['category'],
                              complaint['status'],
                              if (complaint['isTeamQueue'] == true)
                                'Team queue${complaint['handlerName'] == null ? '' : ' · handled by ${complaint['handlerName']}'}',
                              if (complaint['urgent'] == true) 'Urgent',
                              if (complaint['isEscalated'] == true) 'Escalated',
                              '${complaint['interactions']} interactions',
                            ].join(' · '),
                          ),
                          trailing:
                              complaint['canUpdate'] == true ||
                                  complaint['canReassign'] == true
                              ? Row(
                                  mainAxisSize: MainAxisSize.min,
                                  children: [
                                    if (complaint['canReassign'] == true)
                                      IconButton(
                                        tooltip: 'Reassign with reason',
                                        onPressed: () => _reassign(complaint),
                                        icon: const Icon(Icons.swap_horiz),
                                      ),
                                    if (complaint['canUpdate'] == true &&
                                        complaint['isTeamQueue'] == true)
                                      IconButton(
                                        tooltip:
                                            complaint['isCurrentHandler'] ==
                                                true
                                            ? 'Release team case'
                                            : 'Claim team case',
                                        onPressed:
                                            complaint['isCurrentHandler'] ==
                                                true
                                            ? () => _claim(complaint, false)
                                            : complaint['canClaim'] == true
                                            ? () => _claim(complaint, true)
                                            : null,
                                        icon: Icon(
                                          complaint['isCurrentHandler'] == true
                                              ? Icons.lock_open_outlined
                                              : Icons.person_add_alt_1_outlined,
                                        ),
                                      ),
                                    if (complaint['canUpdate'] == true)
                                      IconButton(
                                        tooltip: 'Change category',
                                        onPressed: () =>
                                            _changeCategory(complaint),
                                        icon: const Icon(
                                          Icons.category_outlined,
                                        ),
                                      ),
                                    if (complaint['canUpdate'] == true)
                                      PopupMenuButton<String>(
                                        tooltip:
                                            'Priority: ${adminCapitalize(complaint['priority'] as String)}',
                                        icon: const Icon(Icons.flag_outlined),
                                        onSelected: (priority) =>
                                            _changePriority(
                                              complaint,
                                              priority,
                                            ),
                                        itemBuilder: (_) => [
                                          for (final priority in [
                                            'low',
                                            'medium',
                                            'high',
                                          ])
                                            PopupMenuItem(
                                              value: priority,
                                              child: Text(
                                                '${adminCapitalize(priority)} priority',
                                              ),
                                            ),
                                        ],
                                      ),
                                  ],
                                )
                              : const Icon(Icons.visibility_outlined),
                          onTap: complaint['canUpdate'] == true
                              ? () => _update(complaint)
                              : null,
                        ),
                      );
                    },
                  ),
          ),
        ),
      ],
    );
  }
}

class _ComplaintUpdateData {
  const _ComplaintUpdateData(
    this.status,
    this.body,
    this.media,
    this.isInternal,
  );
  final String? status;
  final String body;
  final List<XFile> media;
  final bool isInternal;
}

class _ReassignmentChoice {
  const _ReassignmentChoice(this.authorityId, this.reason);
  final String authorityId;
  final String reason;
}

class _ReassignmentDialog extends StatefulWidget {
  const _ReassignmentDialog({required this.authorities});
  final List<Map<String, dynamic>> authorities;

  @override
  State<_ReassignmentDialog> createState() => _ReassignmentDialogState();
}

class _ReassignmentDialogState extends State<_ReassignmentDialog> {
  final _reason = TextEditingController();
  String? _authorityId;

  @override
  void dispose() {
    _reason.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: const Text('Reassign complaint'),
    content: SizedBox(
      width: 420,
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          DropdownButtonFormField<String>(
            initialValue: _authorityId,
            decoration: const InputDecoration(labelText: 'Receiving office'),
            items: [
              for (final authority in widget.authorities)
                DropdownMenuItem(
                  value: authority['id'] as String,
                  child: Text(
                    '${authority['displayName']} · ${authority['department']}${authority['isTeam'] == true ? ' (team)' : ''}',
                    overflow: TextOverflow.ellipsis,
                  ),
                ),
            ],
            onChanged: (value) => setState(() => _authorityId = value),
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _reason,
            minLines: 2,
            maxLines: 4,
            maxLength: 1000,
            decoration: InputDecoration(
              labelText: 'Reason for transfer',
              hintText:
                  'Explain why this office is better placed to handle it.',
              border: OutlineInputBorder(),
            ),
            onChanged: (_) => setState(() {}),
          ),
        ],
      ),
    ),
    actions: [
      TextButton(
        onPressed: () => Navigator.pop(context),
        child: const Text('Cancel'),
      ),
      FilledButton(
        onPressed: _authorityId == null || _reason.text.trim().isEmpty
            ? null
            : () => Navigator.pop(
                context,
                _ReassignmentChoice(_authorityId!, _reason.text.trim()),
              ),
        child: const Text('Reassign'),
      ),
    ],
  );
}

class _ComplaintUpdateDialog extends StatefulWidget {
  const _ComplaintUpdateDialog();

  @override
  State<_ComplaintUpdateDialog> createState() => _ComplaintUpdateDialogState();
}

class _ComplaintUpdateDialogState extends State<_ComplaintUpdateDialog> {
  final _body = TextEditingController();
  final _picker = ImagePicker();
  String _status = 'working';
  bool _isInternal = false;
  final List<XFile> _media = [];

  @override
  void dispose() {
    _body.dispose();
    super.dispose();
  }

  Future<void> _pickMedia() async {
    try {
      final files = await _picker.pickMultipleMedia(limit: 8);
      if (mounted && files.isNotEmpty) {
        setState(() => _media.addAll(files.take(8 - _media.length)));
      }
    } on PlatformException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          SnackBar(content: Text(error.message ?? 'Media picker failed.')),
        );
      }
    }
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: const Text('Complaint update'),
    content: SingleChildScrollView(
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          DropdownButtonFormField<bool>(
            initialValue: _isInternal,
            decoration: const InputDecoration(labelText: 'Update audience'),
            items: const [
              DropdownMenuItem(value: false, child: Text('Visible to student')),
              DropdownMenuItem(value: true, child: Text('Internal staff note')),
            ],
            onChanged: (value) => setState(() {
              _isInternal = value ?? false;
              if (_isInternal) _media.clear();
            }),
          ),
          if (!_isInternal)
            DropdownButtonFormField<String>(
              initialValue: _status,
              decoration: const InputDecoration(labelText: 'New status'),
              items: const [
                DropdownMenuItem(value: 'working', child: Text('Working')),
                DropdownMenuItem(
                  value: 'awaiting_student',
                  child: Text('Awaiting student'),
                ),
                DropdownMenuItem(value: 'resolved', child: Text('Resolved')),
              ],
              onChanged: (value) =>
                  setState(() => _status = value ?? 'working'),
            ),
          TextField(
            controller: _body,
            onChanged: (_) => setState(() {}),
            minLines: 3,
            maxLines: 5,
            decoration: InputDecoration(
              labelText: _isInternal ? 'Internal note' : 'Update for student',
            ),
          ),
          if (!_isInternal)
            Align(
              alignment: Alignment.centerLeft,
              child: OutlinedButton.icon(
                onPressed: _pickMedia,
                icon: const Icon(Icons.perm_media_outlined),
                label: Text('Add photos / videos (${_media.length}/8)'),
              ),
            ),
        ],
      ),
    ),
    actions: [
      TextButton(
        onPressed: () => Navigator.pop(context),
        child: const Text('Cancel'),
      ),
      FilledButton(
        onPressed: _body.text.trim().isEmpty
            ? null
            : () => Navigator.pop(
                context,
                _ComplaintUpdateData(
                  _isInternal ? null : _status,
                  _body.text.trim(),
                  _media,
                  _isInternal,
                ),
              ),
        child: const Text('Publish update'),
      ),
    ],
  );
}

class AuthorityNotificationsPage extends StatefulWidget {
  const AuthorityNotificationsPage({
    required this.api,
    required this.account,
    super.key,
  });

  final CampusApiClient api;
  final Map<String, dynamic> account;

  @override
  State<AuthorityNotificationsPage> createState() =>
      _AuthorityNotificationsPageState();
}

class _AuthorityNotificationsPageState
    extends State<AuthorityNotificationsPage> {
  final ScrollController _scrollController = ScrollController();
  Map<String, dynamic>? _data;
  String? _error;
  bool _loadingMore = false;
  bool _loading = false;
  Timer? _refreshTimer;

  @override
  void initState() {
    super.initState();
    _scrollController.addListener(_onScroll);
    _load();
    _refreshTimer = Timer.periodic(const Duration(seconds: 30), (_) => _load());
  }

  @override
  void dispose() {
    _refreshTimer?.cancel();
    _scrollController.dispose();
    super.dispose();
  }

  void _onScroll() {
    if (_scrollController.hasClients &&
        _scrollController.position.extentAfter < 300) {
      _loadMore();
    }
  }

  Future<void> _load() async {
    if (_loading || _loadingMore) return;
    _loading = true;
    try {
      final value = await widget.api.authorityNotifications();
      if (mounted) {
        final fresh = value['notifications'] as List<dynamic>? ?? [];
        final existing = _data?['notifications'] as List<dynamic>? ?? [];
        final seen = fresh
            .map((item) => (item as Map<String, dynamic>)['id'])
            .toSet();
        setState(() {
          _data = {
            ...value,
            'nextCursor': _data?['nextCursor'] ?? value['nextCursor'],
            'notifications': [
              ...fresh,
              ...existing.where(
                (item) => seen.add((item as Map<String, dynamic>)['id']),
              ),
            ],
          };
          _error = null;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    } finally {
      _loading = false;
    }
  }

  Future<void> _loadMore() async {
    final cursor = _data?['nextCursor'] as String?;
    if (cursor == null || _loadingMore || _loading) return;
    setState(() => _loadingMore = true);
    try {
      final page = await widget.api.authorityNotifications(cursor: cursor);
      if (!mounted) return;
      final existing = _data?['notifications'] as List<dynamic>? ?? [];
      final more = page['notifications'] as List<dynamic>? ?? [];
      final seen = existing
          .map((item) => (item as Map<String, dynamic>)['id'])
          .toSet();
      setState(() {
        _data = {
          ...page,
          'notifications': [
            ...existing,
            ...more.where(
              (item) => seen.add((item as Map<String, dynamic>)['id']),
            ),
          ],
        };
        _error = null;
        _loadingMore = false;
      });
    } on CampusApiException catch (error) {
      if (mounted) {
        setState(() {
          _error = error.message;
          _loadingMore = false;
        });
      }
    }
  }

  @override
  Widget build(BuildContext context) {
    if (_error != null && _data == null) return Center(child: Text(_error!));
    if (_data == null) return const Center(child: CircularProgressIndicator());
    final items = _data!['notifications'] as List<dynamic>? ?? [];
    final hasMore = _data?['nextCursor'] is String;
    final showFooter =
        hasMore || _loadingMore || (_error != null && items.isNotEmpty);
    return RefreshIndicator(
      onRefresh: _load,
      child: Material(
        color: Theme.of(context).scaffoldBackgroundColor,
        child: ListView.builder(
          controller: _scrollController,
          physics: const AlwaysScrollableScrollPhysics(),
          itemCount:
              1 + (items.isEmpty ? 1 : items.length) + (showFooter ? 1 : 0),
          itemBuilder: (context, index) {
            if (index == 0) {
              return Padding(
                padding: const EdgeInsets.all(16),
                child: Text(
                  '${_data!['unreadCount']} unread notifications',
                  style: Theme.of(context).textTheme.titleMedium,
                ),
              );
            }
            if (items.isEmpty) {
              return const Padding(
                padding: EdgeInsets.all(24),
                child: Center(child: Text('No authority notifications yet.')),
              );
            }
            if (index > items.length) {
              return Padding(
                padding: const EdgeInsets.all(16),
                child: Center(
                  child: _loadingMore
                      ? const CircularProgressIndicator()
                      : Text(_error ?? 'Scroll to load more'),
                ),
              );
            }
            final item = items[index - 1] as Map<String, dynamic>;
            final type = item['type'] as String;
            return ListTile(
              leading: Icon(
                type == 'escalation'
                    ? Icons.trending_up
                    : type == 'student_reply'
                    ? Icons.chat_bubble_outline
                    : Icons.assignment_outlined,
                color: item['isRead'] == true
                    ? Theme.of(context).colorScheme.onSurfaceVariant
                    : campusGreen,
              ),
              title: Text(item['title'] as String),
              subtitle: Text(
                '${switch (type) {
                  'new_complaint' => 'New assignment',
                  'tagged_complaint' => 'Tagged for review',
                  'complaint_reopened' => 'Complaint reopened',
                  'tagged_reopened' => 'Tagged complaint reopened',
                  'student_reply' => 'Student reply',
                  'escalation' => 'Escalation',
                  _ => adminCapitalize(type),
                }} · ${item['status']} · ${item['createdAt']}',
              ),
              onTap: () async {
                try {
                  if (item['isRead'] != true) {
                    await widget.api.markAuthorityNotificationRead(
                      item['id'] as String,
                    );
                    await _load();
                  }
                  final status = item['status'] as String?;
                  if (context.mounted &&
                      [
                        'posted',
                        'working',
                        'awaiting_student',
                        'resolved',
                      ].contains(status)) {
                    Navigator.of(context).push(
                      MaterialPageRoute<void>(
                        builder: (_) => Scaffold(
                          appBar: AppBar(
                            title: Text(
                              '${_authorityStatusLabel(status!)} complaints',
                            ),
                          ),
                          body: AuthorityComplaintsPage(
                            api: widget.api,
                            initialStatus: status,
                            initialQueue: 'assigned',
                          ),
                        ),
                      ),
                    );
                  }
                } on CampusApiException catch (error) {
                  if (context.mounted) {
                    ScaffoldMessenger.of(context)
                        .showSnackBar(SnackBar(content: Text(error.message)));
                  }
                }
              },
            );
          },
        ),
      ),
    );
  }
}

class ExecutiveDashboardPage extends StatefulWidget {
  const ExecutiveDashboardPage({required this.api, super.key});

  final CampusApiClient api;

  @override
  State<ExecutiveDashboardPage> createState() => _ExecutiveDashboardPageState();
}

class _ExecutiveDashboardPageState extends State<ExecutiveDashboardPage> {
  List<Map<String, dynamic>>? _rows;
  List<Map<String, dynamic>>? _trends;
  int _trendWindowDays = 35;
  int _minimumCohortSize = 5;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final results = await Future.wait([
        widget.api.executiveDashboard(),
        widget.api.complaintTrends(),
      ]);
      final rows = results[0] as List<Map<String, dynamic>>;
      final trendPayload = results[1] as Map<String, dynamic>;
      final trends = (trendPayload['trends'] as List<dynamic>? ?? const [])
          .whereType<Map<String, dynamic>>()
          .toList();
      if (mounted) {
        setState(() {
          _rows = rows;
          _trends = trends;
          _trendWindowDays =
              (trendPayload['windowDays'] as num?)?.toInt() ??
              (trends.isNotEmpty
                  ? (trends.first['windowDays'] as num?)?.toInt() ?? 35
                  : 35);
          _minimumCohortSize =
              (trendPayload['minimumCohortSize'] as num?)?.toInt() ?? 5;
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
    final rows = _rows;
    final trends = _trends;
    if (rows == null || trends == null) {
      return const Center(child: CircularProgressIndicator());
    }
    return RefreshIndicator(
      onRefresh: _load,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.all(12),
        children: [
          const Padding(
            padding: EdgeInsets.all(8),
            child: Text(
              'Response time and resolution metrics for lower-level authorities.',
            ),
          ),
          const Padding(
            padding: EdgeInsets.fromLTRB(8, 16, 8, 4),
            child: Text(
              'Issue trends',
              style: TextStyle(fontSize: 18, fontWeight: FontWeight.w700),
            ),
          ),
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 8),
            child: Text(
              'Public, non-sensitive complaint groups over the last $_trendWindowDays days. '
              'Categories with fewer than $_minimumCohortSize groups are hidden.',
              style: const TextStyle(fontSize: 12),
            ),
          ),
          if (trends.isEmpty)
            const AdminEmptyCard(
              'No category has enough data for trend reporting yet.',
            ),
          for (final trend in trends) IssueTrendCard(trend: trend),
          const Padding(
            padding: EdgeInsets.fromLTRB(8, 18, 8, 4),
            child: Text(
              'Authority performance',
              style: TextStyle(fontSize: 18, fontWeight: FontWeight.w700),
            ),
          ),
          if (rows.isEmpty)
            const AdminEmptyCard('No lower-level authority data is available.'),
          for (final row in rows)
            Card(
              child: ListTile(
                title: Text(row['name'] as String),
                subtitle: Text(
                  '${row['department']} · level ${row['authorityLevel']}\n'
                  '${row['openComplaints']} open · ${row['resolvedComplaints']} resolved',
                ),
                isThreeLine: true,
                trailing: Text(
                  row['averageResponseHours'] == null
                      ? 'No replies'
                      : '${row['averageResponseHours']} h',
                  style: const TextStyle(fontWeight: FontWeight.w700),
                ),
              ),
            ),
        ],
      ),
    );
  }
}

class IssueTrendCard extends StatelessWidget {
  const IssueTrendCard({required this.trend, super.key});

  final Map<String, dynamic> trend;

  @override
  Widget build(BuildContext context) {
    final category = trend['category']?.toString() ?? 'Unknown';
    final direction = (trend['trend']?.toString() ?? 'steady').toUpperCase();
    final last7Days = trend['last7Days'] ?? 0;
    final previous28Days = trend['previous28Days'] ?? 0;
    final openIssues = trend['openIssues'] ?? 0;
    final resolved = trend['resolvedLast35Days'];
    final avgResolution = trend['averageResolutionHours'];
    final changeNum = trend['weeklyChange'] as num? ?? 0;
    final changeText = '${changeNum > 0 ? '+' : ''}$changeNum / week';
    final resolutionLine = avgResolution == null
        ? (resolved == null ? '' : '\n$resolved resolved in window')
        : '\n${resolved ?? 0} resolved · avg $avgResolution h to resolve';

    return Card(
      child: ListTile(
        title: Text(category),
        subtitle: Text(
          '$last7Days groups in 7 days · '
          '$previous28Days in the previous 28 days · '
          '$openIssues open$resolutionLine',
        ),
        isThreeLine: true,
        trailing: Column(
          mainAxisAlignment: MainAxisAlignment.center,
          crossAxisAlignment: CrossAxisAlignment.end,
          children: [
            Text(
              direction,
              style: const TextStyle(fontWeight: FontWeight.w700),
            ),
            Text(changeText),
          ],
        ),
      ),
    );
  }
}

class LeaderboardPage extends StatefulWidget {
  const LeaderboardPage({required this.api, super.key});

  final CampusApiClient api;

  @override
  State<LeaderboardPage> createState() => _LeaderboardPageState();
}

class _LeaderboardPageState extends State<LeaderboardPage> {
  List<Map<String, dynamic>>? _rows;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final rows = await widget.api.leaderboard();
      if (mounted) {
        setState(() {
          _rows = rows;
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
    final rows = _rows;
    if (rows == null) return const Center(child: CircularProgressIndicator());
    return ListView(
      children: [
        if (rows.isEmpty) const AdminEmptyCard('No authority ratings yet.'),
        for (var index = 0; index < rows.length; index++)
          ListTile(
            leading: CircleAvatar(child: Text('${index + 1}')),
            title: Text(rows[index]['name'] as String),
            subtitle: Text(
              '${rows[index]['department']} · ${rows[index]['ratings']} ratings',
            ),
            trailing: Text('★ ${rows[index]['averageRating']}'),
          ),
      ],
    );
  }
}
