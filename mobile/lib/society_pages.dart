import 'package:flutter/material.dart';

import 'api_client.dart';
import 'feed_page.dart';

class SocietyWorkspacePage extends StatefulWidget {
  const SocietyWorkspacePage({
    required this.api,
    required this.account,
    this.initialSocieties,
    super.key,
  });

  final CampusApiClient api;
  final Map<String, dynamic> account;
  final List<Map<String, dynamic>>? initialSocieties;

  @override
  State<SocietyWorkspacePage> createState() => _SocietyWorkspacePageState();
}

class _SocietyWorkspacePageState extends State<SocietyWorkspacePage> {
  List<Map<String, dynamic>> _societies = [];
  List<Map<String, dynamic>> _activity = [];
  String? _selectedId;
  String? _error;
  bool _loading = true;
  bool _activityLoading = false;

  Map<String, dynamic>? get _selected {
    for (final society in _societies) {
      if (society['id'] == _selectedId) return society;
    }
    return null;
  }

  String get _memberRole =>
      _selected?['memberRole'] as String? ??
      (widget.account['role'] == 'society' ? 'owner' : 'viewer');

  bool get _canPublish => _memberRole != 'viewer';
  bool get _canManageProfile => _memberRole == 'owner';

  @override
  void initState() {
    super.initState();
    _loadSocieties();
  }

  Future<void> _loadSocieties() async {
    setState(() {
      _loading = true;
      _error = null;
    });
    try {
      final values = widget.initialSocieties ?? await widget.api.mySocieties();
      if (!mounted) return;
      setState(() {
        _societies = values;
        _selectedId ??= values.isEmpty ? null : values.first['id'] as String;
        if (!_societies.any((item) => item['id'] == _selectedId)) {
          _selectedId = values.isEmpty ? null : values.first['id'] as String;
        }
        _loading = false;
      });
      await _loadActivity();
    } on CampusApiException catch (error) {
      if (mounted) {
        setState(() {
          _error = error.message;
          _loading = false;
        });
      }
    }
  }

  Future<void> _loadActivity() async {
    final societyId = _selectedId;
    if (societyId == null) return;
    setState(() => _activityLoading = true);
    try {
      final values = await widget.api.societyDashboard(societyId);
      if (mounted && societyId == _selectedId) {
        setState(() {
          _activity = values;
          _activityLoading = false;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) {
        setState(() {
          _error = error.message;
          _activityLoading = false;
        });
      }
    }
  }

  Future<void> _compose(String type) async {
    final society = _selected;
    if (society == null) return;
    final published = await showModalBottomSheet<bool>(
      context: context,
      isScrollControlled: true,
      useSafeArea: true,
      builder: (_) => CreatePostSheet(
        api: widget.api,
        account: widget.account,
        societyId: society['id'] as String,
        societyRole: _memberRole,
        initialType: type,
      ),
    );
    if (published == true) await _loadActivity();
  }

  Future<void> _editProfile() async {
    final society = _selected;
    if (society == null) return;
    final accountProfile = await widget.api.account(society['id'] as String);
    if (!mounted) return;
    final displayName = TextEditingController(
      text: society['displayName'] as String? ?? '',
    );
    final bio = TextEditingController(
      text: accountProfile['bio'] as String? ?? '',
    );
    final slug = TextEditingController(text: society['slug'] as String? ?? '');
    final type = TextEditingController(
      text: society['societyType'] as String? ?? 'General',
    );
    final description = TextEditingController(
      text: society['description'] as String? ?? '',
    );
    final website = TextEditingController(
      text: society['websiteUrl'] as String? ?? '',
    );
    final contact = TextEditingController(
      text: society['contactEmail'] as String? ?? '',
    );
    final saved = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Edit society profile'),
        content: SizedBox(
          width: 460,
          child: SingleChildScrollView(
            child: Column(
              mainAxisSize: MainAxisSize.min,
              children: [
                for (final field in [
                  (displayName, 'Society name'),
                  (slug, 'Profile URL name'),
                  (type, 'Society category'),
                  (website, 'Website'),
                  (contact, 'Public contact email'),
                ]) ...[
                  TextField(
                    controller: field.$1,
                    decoration: InputDecoration(labelText: field.$2),
                  ),
                  const SizedBox(height: 8),
                ],
                TextField(
                  controller: bio,
                  maxLines: 2,
                  decoration: const InputDecoration(labelText: 'Short bio'),
                ),
                const SizedBox(height: 8),
                TextField(
                  controller: description,
                  minLines: 3,
                  maxLines: 5,
                  decoration: const InputDecoration(
                    labelText: 'About the society',
                  ),
                ),
              ],
            ),
          ),
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(context, false),
            child: const Text('Cancel'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(context, true),
            child: const Text('Save'),
          ),
        ],
      ),
    );
    if (saved == true) {
      try {
        await widget.api.updateSocietyProfile(
          societyId: society['id'] as String,
          displayName: displayName.text.trim(),
          bio: bio.text.trim(),
          slug: slug.text.trim(),
          societyType: type.text.trim(),
          description: description.text.trim(),
          websiteUrl: website.text.trim().isEmpty ? null : website.text.trim(),
          contactEmail: contact.text.trim().isEmpty
              ? null
              : contact.text.trim(),
        );
        await _loadSocieties();
      } on CampusApiException catch (error) {
        if (mounted) _showError(error.message);
      }
    }
    displayName.dispose();
    bio.dispose();
    slug.dispose();
    type.dispose();
    description.dispose();
    website.dispose();
    contact.dispose();
  }

  Future<void> _manageMembers() async {
    final society = _selected;
    if (society == null || !_canManageProfile) return;
    await showDialog<void>(
      context: context,
      builder: (_) => _SocietyMembersDialog(
        api: widget.api,
        societyId: society['id'] as String,
      ),
    );
  }

  Future<void> _editEvent(Map<String, dynamic> item) async {
    final result = await showDialog<Map<String, dynamic>>(
      context: context,
      builder: (_) => EventEditDialog(
        event: {
          ...item,
          'eventVenue': item['venue'],
          'eventStartsAt': item['startsAt'],
          'eventEndsAt': item['endsAt'],
          'eventCategory': item['category'],
        },
      ),
    );
    if (result == null) return;
    try {
      await widget.api.updateEvent(
        postId: item['id'] as String,
        title: result['title'] as String,
        body: result['body'] as String,
        venue: result['venue'] as String,
        startsAt: result['startsAt'] as DateTime,
        endsAt: result['endsAt'] as DateTime,
        category: result['category'] as String,
        changeNote: result['changeNote'] as String?,
      );
      await _loadActivity();
    } on CampusApiException catch (error) {
      if (mounted) _showError(error.message);
    }
  }

  Future<void> _cancelEvent(Map<String, dynamic> item) async {
    final reason = TextEditingController();
    final confirmed = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Cancel event'),
        content: TextField(
          controller: reason,
          minLines: 2,
          maxLines: 4,
          maxLength: 1000,
          decoration: const InputDecoration(
            labelText: 'Reason to share with followers',
            hintText: 'Explain why the event is cancelled.',
          ),
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(context, false),
            child: const Text('Keep event'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(context, true),
            child: const Text('Cancel event'),
          ),
        ],
      ),
    );
    if (confirmed == true) {
      try {
        await widget.api.cancelEvent(
          item['id'] as String,
          reason: reason.text.trim(),
        );
        await _loadActivity();
      } on CampusApiException catch (error) {
        if (mounted) _showError(error.message);
      }
    }
    reason.dispose();
  }

  Future<void> _showHistory(String postId) async {
    try {
      final history = await widget.api.eventRevisions(postId);
      if (!mounted) return;
      await showModalBottomSheet<void>(
        context: context,
        builder: (_) => SafeArea(
          child: ListView(
            padding: const EdgeInsets.all(18),
            shrinkWrap: true,
            children: [
              Text(
                'Event update history',
                style: Theme.of(context).textTheme.titleLarge,
              ),
              const SizedBox(height: 10),
              for (final revision in history)
                ListTile(
                  leading: const Icon(Icons.history),
                  title: Text(revision['summary'] as String),
                  subtitle: Text(
                    '${revision['changedBy']} · ${revision['createdAt']}',
                  ),
                ),
            ],
          ),
        ),
      );
    } on CampusApiException catch (error) {
      if (mounted) _showError(error.message);
    }
  }

  void _showError(String message) =>
      ScaffoldMessenger.of(context)
          .showSnackBar(SnackBar(content: Text(message)));

  @override
  Widget build(BuildContext context) {
    if (_loading) return const Center(child: CircularProgressIndicator());
    if (_error != null && _selected == null) {
      return Center(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(_error!, textAlign: TextAlign.center),
            TextButton(onPressed: _loadSocieties, child: const Text('Retry')),
          ],
        ),
      );
    }
    if (_societies.isEmpty) {
      return const Center(
        child: Text(
          'No society workspace is linked to this account. Ask an administrator to add you as a society member.',
        ),
      );
    }
    final society = _selected!;
    final events = _activity.where((item) => item['type'] == 'event').toList();
    final updates = _activity
        .where((item) => item['type'] == 'society_update')
        .toList();
    return RefreshIndicator(
      onRefresh: _loadActivity,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.all(16),
        children: [
          if (_societies.length > 1)
            DropdownButtonFormField<String>(
              initialValue: _selectedId,
              decoration: const InputDecoration(labelText: 'Manage society'),
              items: [
                for (final item in _societies)
                  DropdownMenuItem(
                    value: item['id'] as String,
                    child: Text(item['displayName'] as String),
                  ),
              ],
              onChanged: (value) {
                if (value != null) {
                  setState(() {
                    _selectedId = value;
                  });
                  _loadActivity();
                }
              },
            ),
          Card(
            child: Padding(
              padding: const EdgeInsets.all(18),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Row(
                    children: [
                      const CircleAvatar(
                        radius: 25,
                        child: Icon(Icons.groups_outlined),
                      ),
                      const SizedBox(width: 12),
                      Expanded(
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Text(
                              society['displayName'] as String,
                              style: Theme.of(context).textTheme.titleLarge,
                            ),
                            Text(
                              '${society['societyType'] ?? 'Society'} · ${_memberRole.replaceAll('_', ' ')}',
                            ),
                          ],
                        ),
                      ),
                      if (_canManageProfile)
                        IconButton(
                          tooltip: 'Edit society profile',
                          onPressed: _editProfile,
                          icon: const Icon(Icons.edit_outlined),
                        ),
                    ],
                  ),
                  const SizedBox(height: 12),
                  Wrap(
                    spacing: 8,
                    children: [
                      Chip(
                        avatar: const Icon(Icons.people_outline, size: 17),
                        label: Text('${society['followers'] ?? 0} followers'),
                      ),
                      Chip(
                        avatar: const Icon(Icons.event_outlined, size: 17),
                        label: Text('${events.length} events'),
                      ),
                      if (_canManageProfile)
                        ActionChip(
                          avatar: const Icon(
                            Icons.manage_accounts_outlined,
                            size: 17,
                          ),
                          label: const Text('Members'),
                          onPressed: _manageMembers,
                        ),
                    ],
                  ),
                  if (_canPublish) ...[
                    const SizedBox(height: 8),
                    Wrap(
                      spacing: 8,
                      children: [
                        FilledButton.icon(
                          onPressed: () => _compose('society_update'),
                          icon: const Icon(Icons.post_add),
                          label: const Text('Post an update'),
                        ),
                        OutlinedButton.icon(
                          onPressed: () => _compose('event'),
                          icon: const Icon(Icons.add),
                          label: const Text('Create event'),
                        ),
                      ],
                    ),
                  ],
                ],
              ),
            ),
          ),
          const SizedBox(height: 12),
          Text('Events', style: Theme.of(context).textTheme.titleLarge),
          if (_activityLoading) const LinearProgressIndicator(),
          if (events.isEmpty)
            const Padding(
              padding: EdgeInsets.symmetric(vertical: 16),
              child: Text('No events yet.'),
            ),
          for (final item in events)
            Card(
              child: ListTile(
                leading: const Icon(Icons.event_outlined),
                title: Text(item['title'] as String),
                subtitle: Text(
                  [
                    if (item['startsAt'] is String)
                      _localDate(item['startsAt'] as String),
                    if (item['venue'] is String) item['venue'] as String,
                    item['approvalStatus'] == 'pending'
                        ? 'Pending review'
                        : item['eventStatus'] ?? item['status'],
                    '${item['rsvps']} RSVPs · ${item['eventFollowers']} following',
                  ].join(' · '),
                ),
                trailing:
                    _memberRole == 'owner' || _memberRole == 'event_manager'
                    ? PopupMenuButton<String>(
                        onSelected: (action) {
                          if (action == 'edit') _editEvent(item);
                          if (action == 'cancel') _cancelEvent(item);
                          if (action == 'history') {
                            _showHistory(item['id'] as String);
                          }
                        },
                        itemBuilder: (_) => [
                          const PopupMenuItem(
                            value: 'edit',
                            child: Text('Edit event'),
                          ),
                          if (item['eventStatus'] != 'cancelled')
                            const PopupMenuItem(
                              value: 'cancel',
                              child: Text('Cancel event'),
                            ),
                          const PopupMenuItem(
                            value: 'history',
                            child: Text('Update history'),
                          ),
                        ],
                      )
                    : null,
              ),
            ),
          const SizedBox(height: 8),
          Text(
            'Society updates',
            style: Theme.of(context).textTheme.titleLarge,
          ),
          if (updates.isEmpty)
            const Padding(
              padding: EdgeInsets.symmetric(vertical: 16),
              child: Text('No updates yet.'),
            ),
          for (final item in updates)
            Card(
              child: ListTile(
                leading: const Icon(Icons.campaign_outlined),
                title: Text(item['title'] as String),
                subtitle: Text(
                  '${item['createdAt']} · ${item['visibility']}\n${item['body']}',
                ),
                isThreeLine: true,
              ),
            ),
        ],
      ),
    );
  }
}

String _localDate(String value) {
  final date = DateTime.parse(value).toLocal();
  return '${date.day.toString().padLeft(2, '0')}/${date.month.toString().padLeft(2, '0')}/${date.year} · ${date.hour.toString().padLeft(2, '0')}:${date.minute.toString().padLeft(2, '0')}';
}

class _SocietyMembersDialog extends StatefulWidget {
  const _SocietyMembersDialog({required this.api, required this.societyId});
  final CampusApiClient api;
  final String societyId;

  @override
  State<_SocietyMembersDialog> createState() => _SocietyMembersDialogState();
}

class _SocietyMembersDialogState extends State<_SocietyMembersDialog> {
  List<Map<String, dynamic>> _members = [];
  List<Map<String, dynamic>> _results = [];
  final _query = TextEditingController();
  String _role = 'editor';
  String? _error;
  bool _loading = true;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final values = await widget.api.societyMembers(widget.societyId);
      if (mounted) {
        setState(() {
          _members = values;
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

  Future<void> _search() async {
    if (_query.text.trim().length < 2) return;
    try {
      final values = await widget.api.searchAccounts(_query.text.trim());
      if (mounted) {
        setState(
          () => _results = values
              .where(
                (item) => item['role'] != 'admin' && item['role'] != 'society',
              )
              .toList(),
        );
      }
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  Future<void> _add(Map<String, dynamic> user) async {
    try {
      await widget.api.setSocietyMember(
        societyId: widget.societyId,
        memberAccountId: user['id'] as String,
        memberRole: _role,
      );
      await _load();
      if (mounted) setState(() => _results = []);
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  Future<void> _remove(Map<String, dynamic> member) async {
    try {
      await widget.api.removeSocietyMember(
        widget.societyId,
        member['id'] as String,
      );
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  @override
  void dispose() {
    _query.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: const Text('Society members'),
    content: SizedBox(
      width: 500,
      child: _loading
          ? const Center(child: CircularProgressIndicator())
          : SingleChildScrollView(
              child: Column(
                mainAxisSize: MainAxisSize.min,
                children: [
                  if (_error != null)
                    Text(
                      _error!,
                      style: TextStyle(
                        color: Theme.of(context).colorScheme.error,
                      ),
                    ),
                  for (final member in _members)
                    ListTile(
                      dense: true,
                      title: Text(member['displayName'] as String),
                      subtitle: Text(
                        '@${member['username']} · ${member['role']}',
                      ),
                      trailing: IconButton(
                        tooltip: 'Remove member',
                        icon: const Icon(Icons.remove_circle_outline),
                        onPressed: () => _remove(member),
                      ),
                    ),
                  const Divider(),
                  TextField(
                    controller: _query,
                    decoration: InputDecoration(
                      labelText: 'Find an existing student or authority',
                      suffixIcon: IconButton(
                        icon: const Icon(Icons.search),
                        onPressed: _search,
                      ),
                    ),
                    onSubmitted: (_) => _search(),
                  ),
                  const SizedBox(height: 8),
                  DropdownButtonFormField<String>(
                    initialValue: _role,
                    decoration: const InputDecoration(
                      labelText: 'New member permission',
                    ),
                    items: const [
                      DropdownMenuItem(value: 'owner', child: Text('Owner')),
                      DropdownMenuItem(
                        value: 'editor',
                        child: Text('Post updates'),
                      ),
                      DropdownMenuItem(
                        value: 'event_manager',
                        child: Text('Manage events'),
                      ),
                      DropdownMenuItem(
                        value: 'viewer',
                        child: Text('Read only'),
                      ),
                    ],
                    onChanged: (value) {
                      if (value != null) setState(() => _role = value);
                    },
                  ),
                  for (final user in _results)
                    ListTile(
                      leading: const Icon(Icons.person_add_alt_1_outlined),
                      title: Text(user['displayName'] as String),
                      subtitle: Text('@${user['username']} · ${user['role']}'),
                      onTap: () => _add(user),
                    ),
                ],
              ),
            ),
    ),
    actions: [
      TextButton(
        onPressed: () => Navigator.pop(context),
        child: const Text('Done'),
      ),
    ],
  );
}
