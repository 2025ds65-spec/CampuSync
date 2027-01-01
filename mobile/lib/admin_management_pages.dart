import 'package:flutter/material.dart';

import 'admin_shared.dart';
import 'api_client.dart';

class AuthorityManagementPage extends StatefulWidget {
  const AuthorityManagementPage({required this.api, super.key});
  final CampusApiClient api;

  @override
  State<AuthorityManagementPage> createState() =>
      _AuthorityManagementPageState();
}

class SocietyManagementPage extends StatefulWidget {
  const SocietyManagementPage({required this.api, super.key});
  final CampusApiClient api;

  @override
  State<SocietyManagementPage> createState() => _SocietyManagementPageState();
}

class _SocietyManagementPageState extends State<SocietyManagementPage> {
  List<Map<String, dynamic>>? _societies;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final values = await widget.api.adminSocieties();
      if (mounted) {
        setState(() {
          _societies = values;
          _error = null;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  Future<void> _change(
    Map<String, dynamic> society, {
    String? status,
    bool? trusted,
  }) async {
    try {
      await widget.api.updateSocietySettings(
        societyId: society['id'] as String,
        status: status ?? society['status'] as String,
        canPublishWithoutReview:
            trusted ?? society['canPublishWithoutReview'] == true,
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
    final values = _societies;
    if (_error != null) {
      return AdminErrorPanel(message: _error!, onRetry: _load);
    }
    if (values == null) return const Center(child: CircularProgressIndicator());
    return RefreshIndicator(
      onRefresh: _load,
      child: values.isEmpty
          ? ListView(
              children: const [
                SizedBox(height: 100),
                Center(
                  child: Text(
                    'No society accounts yet. Create one from Accounts.',
                  ),
                ),
              ],
            )
          : ListView.builder(
              itemCount: values.length,
              itemBuilder: (context, index) {
                final society = values[index];
                final active = society['status'] == 'active';
                return Card(
                  margin: const EdgeInsets.symmetric(
                    horizontal: 14,
                    vertical: 6,
                  ),
                  child: Padding(
                    padding: const EdgeInsets.all(14),
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Row(
                          children: [
                            const CircleAvatar(
                              child: Icon(Icons.groups_outlined),
                            ),
                            const SizedBox(width: 12),
                            Expanded(
                              child: Column(
                                crossAxisAlignment: CrossAxisAlignment.start,
                                children: [
                                  Text(
                                    society['displayName'] as String,
                                    style: const TextStyle(
                                      fontWeight: FontWeight.w700,
                                    ),
                                  ),
                                  Text(
                                    '@${society['slug']} · ${society['societyType']}',
                                  ),
                                ],
                              ),
                            ),
                            DropdownButton<String>(
                              value: society['status'] as String,
                              items: const [
                                DropdownMenuItem(
                                  value: 'active',
                                  child: Text('Active'),
                                ),
                                DropdownMenuItem(
                                  value: 'suspended',
                                  child: Text('Suspended'),
                                ),
                                DropdownMenuItem(
                                  value: 'archived',
                                  child: Text('Archived'),
                                ),
                              ],
                              onChanged: (value) {
                                if (value != null) {
                                  _change(society, status: value);
                                }
                              },
                            ),
                          ],
                        ),
                        const SizedBox(height: 8),
                        Text(
                          '${society['department']} · ${society['followers']} followers · ${society['members']} members',
                        ),
                        SwitchListTile.adaptive(
                          contentPadding: EdgeInsets.zero,
                          title: const Text(
                            'Allow events to publish without review',
                          ),
                          subtitle: const Text(
                            'Use only for societies trusted to publish accurate campus events.',
                          ),
                          value: society['canPublishWithoutReview'] == true,
                          onChanged: active
                              ? (value) => _change(society, trusted: value)
                              : null,
                        ),
                      ],
                    ),
                  ),
                );
              },
            ),
    );
  }
}

class _AuthorityManagementPageState extends State<AuthorityManagementPage> {
  List<Map<String, dynamic>>? _authorities;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final values = await widget.api.adminAuthorities();
      if (mounted) {
        setState(() {
          _authorities = values;
          _error = null;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  Future<void> _create() async {
    final authorities = _authorities ?? [];
    final result = await showDialog<Map<String, dynamic>>(
      context: context,
      builder: (_) => _AuthorityForm(authorities: authorities),
    );
    if (result == null) return;
    try {
      final created = await widget.api.createAccount(result);
      await _load();
      if (result['role'] == 'authority' && mounted) {
        final matches =
            _authorities
                ?.where((item) => item['id'] == created['id'])
                .toList() ??
            [];
        if (matches.isNotEmpty) await _managePermissions(matches.first);
      }
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  Future<void> _createTeam() async {
    final result = await showDialog<Map<String, dynamic>>(
      context: context,
      builder: (_) => _AuthorityTeamForm(authorities: _authorities ?? []),
    );
    if (result == null) return;
    try {
      await widget.api.createAuthorityTeam(
        displayName: result['displayName'] as String,
        departmentName: result['departmentName'] as String,
        authorityLevel: result['authorityLevel'] as int,
        parentAuthorityId: result['parentAuthorityId'] as String?,
        memberAccountIds: (result['memberAccountIds'] as List<String>),
      );
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  Future<void> _manageTeamMembers(Map<String, dynamic> team) async {
    final teamId = team['id'] as String;
    try {
      final current = await widget.api.authorityTeamMembers(teamId);
      if (!mounted) return;
      final selected = current.map((member) => member['id'] as String).toSet();
      final candidates = (_authorities ?? [])
          .where((authority) => authority['isTeam'] != true)
          .toList();
      final result = await showDialog<Set<String>>(
        context: context,
        builder: (dialogContext) => StatefulBuilder(
          builder: (context, setDialogState) => AlertDialog(
            title: Text('${team['displayName']} members'),
            content: SizedBox(
              width: 420,
              height: 360,
              child: ListView(
                children: [
                  for (final authority in candidates)
                    CheckboxListTile(
                      value: selected.contains(authority['id']),
                      title: Text(authority['displayName'] as String),
                      subtitle: Text(authority['department'] as String),
                      onChanged: (value) => setDialogState(() {
                        final id = authority['id'] as String;
                        if (value == true) {
                          selected.add(id);
                        } else {
                          selected.remove(id);
                        }
                      }),
                    ),
                ],
              ),
            ),
            actions: [
              TextButton(
                onPressed: () => Navigator.pop(dialogContext),
                child: const Text('Cancel'),
              ),
              FilledButton(
                onPressed: selected.isEmpty
                    ? null
                    : () => Navigator.pop(dialogContext, selected),
                child: const Text('Save members'),
              ),
            ],
          ),
        ),
      );
      if (result == null) return;
      await widget.api.setAuthorityTeamMembers(teamId, result.toList());
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  Future<void> _editHierarchy(Map<String, dynamic> authority) async {
    final authorities = _authorities ?? [];
    final id = authority['id'] as String;
    final result = await showDialog<Map<String, dynamic>>(
      context: context,
      builder: (_) => _AuthorityHierarchyForm(
        authority: authority,
        authorities: authorities.where((item) => item['id'] != id).toList(),
      ),
    );
    if (result == null) return;
    try {
      await widget.api.setAuthorityHierarchy(
        accountId: id,
        authorityLevel: result['authorityLevel'] as int,
        parentAuthorityId: result['parentAuthorityId'] as String?,
      );
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  Future<void> _managePermissions(Map<String, dynamic> authority) async {
    final saved = await showDialog<bool>(
      context: context,
      builder: (_) => _AuthorityPermissionDialog(
        api: widget.api,
        accountId: authority['id'] as String,
        department: authority['department'] as String,
      ),
    );
    if (saved == true) await _load();
  }

  @override
  Widget build(BuildContext context) {
    if (_error != null) {
      return AdminErrorPanel(message: _error!, onRetry: _load);
    }
    final authorities = _authorities;
    if (authorities == null) {
      return const Center(child: CircularProgressIndicator());
    }
    final tree = _buildAuthorityTree(authorities);
    final numbers = {
      for (final entry in tree) entry.authority['id'] as String: entry.number,
    };
    return ListView(
      children: [
        Padding(
          padding: const EdgeInsets.all(12),
          child: FilledButton.icon(
            onPressed: _create,
            icon: const Icon(Icons.person_add_alt),
            label: const Text('Create user or authority'),
          ),
        ),
        Padding(
          padding: const EdgeInsets.fromLTRB(12, 0, 12, 8),
          child: OutlinedButton.icon(
            onPressed: _createTeam,
            icon: const Icon(Icons.groups_outlined),
            label: const Text('Create office or team queue'),
          ),
        ),
        if (authorities.isEmpty)
          const AdminEmptyCard(
            'Create the first authority as the top-level account. You can choose the institutional title.',
          ),
        for (final entry in tree)
          Builder(
            builder: (context) {
              final authority = entry.authority;
              final parentId = authority['parentId'] as String?;
              final path = _authorityPath(authorities, parentId, numbers);
              return Card(
                margin: EdgeInsets.fromLTRB(12 + entry.depth * 18, 5, 12, 5),
                child: ExpansionTile(
                  leading: CircleAvatar(
                    radius: 19,
                    backgroundColor: const Color(0xFFE5F0E7),
                    child: Text(
                      entry.number,
                      style: const TextStyle(
                        color: campusGreen,
                        fontSize: 11,
                        fontWeight: FontWeight.w800,
                      ),
                    ),
                  ),
                  title: Row(
                    children: [
                      Flexible(child: Text(authority['displayName'] as String)),
                      if (authority['isTeam'] == true) ...[
                        const SizedBox(width: 8),
                        const Chip(
                          visualDensity: VisualDensity.compact,
                          label: Text('Team'),
                        ),
                      ],
                    ],
                  ),
                  subtitle: Text(
                    '${authority['department']} · level ${authority['level']} · ${authority['email']}',
                  ),
                  children: [
                    ListTile(
                      leading: const Icon(Icons.account_tree_outlined),
                      title: const Text('Superior chain'),
                      subtitle: Text(path.isEmpty ? 'Top of hierarchy' : path),
                      trailing: IconButton(
                        tooltip: 'Change reporting line',
                        onPressed: () => _editHierarchy(authority),
                        icon: const Icon(Icons.edit_outlined),
                      ),
                    ),
                    ListTile(
                      leading: const Icon(Icons.security_outlined),
                      title: const Text('Access and permissions'),
                      subtitle: const Text(
                        'Configure explicit capabilities and their scope.',
                      ),
                      trailing: const Icon(Icons.chevron_right),
                      onTap: () => _managePermissions(authority),
                    ),
                    if (authority['isTeam'] == true)
                      ListTile(
                        leading: const Icon(Icons.groups_outlined),
                        title: const Text('Team membership'),
                        subtitle: Text(
                          '${authority['memberCount'] ?? 0} members',
                        ),
                        trailing: const Icon(Icons.chevron_right),
                        onTap: () => _manageTeamMembers(authority),
                      ),
                  ],
                ),
              );
            },
          ),
      ],
    );
  }
}

class _AuthorityTeamForm extends StatefulWidget {
  const _AuthorityTeamForm({required this.authorities});
  final List<Map<String, dynamic>> authorities;

  @override
  State<_AuthorityTeamForm> createState() => _AuthorityTeamFormState();
}

class _AuthorityTeamFormState extends State<_AuthorityTeamForm> {
  final _name = TextEditingController();
  final _department = TextEditingController();
  final _level = TextEditingController(text: '1');
  final Set<String> _members = {};
  String? _parentId;
  String? _error;

  @override
  void initState() {
    super.initState();
    final root = widget.authorities.where((item) => item['parentId'] == null);
    if (root.isNotEmpty) {
      _parentId = root.first['id'] as String;
      final level = root.first['level'] as int? ?? 1;
      _level.text = (level - 1).clamp(1, 999).toString();
    }
  }

  @override
  void dispose() {
    _name.dispose();
    _department.dispose();
    _level.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: const Text('Create office or team queue'),
    content: SizedBox(
      width: 440,
      child: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            TextField(
              controller: _name,
              decoration: const InputDecoration(
                labelText: 'Office or team name',
              ),
            ),
            TextField(
              controller: _department,
              decoration: const InputDecoration(labelText: 'Department'),
            ),
            TextField(
              controller: _level,
              keyboardType: TextInputType.number,
              decoration: const InputDecoration(
                labelText: 'Seniority number',
                helperText: 'Used for sorting and labels only; reporting links define the hierarchy.',
              ),
            ),
            DropdownButtonFormField<String>(
              initialValue: _parentId,
              decoration: const InputDecoration(labelText: 'Reports to'),
              items: [
                if (widget.authorities.isEmpty)
                  const DropdownMenuItem(
                    value: null,
                    child: Text('Top of reporting tree'),
                  ),
                for (final authority in widget.authorities)
                  DropdownMenuItem(
                    value: authority['id'] as String,
                    child: Text(authority['displayName'] as String),
                  ),
              ],
              onChanged: (value) => setState(() => _parentId = value),
            ),
            const SizedBox(height: 8),
            Align(
              alignment: Alignment.centerLeft,
              child: Text(
                'Team members',
                style: Theme.of(context).textTheme.titleSmall,
              ),
            ),
            for (final authority in widget.authorities.where(
              (item) => item['isTeam'] != true,
            ))
              CheckboxListTile(
                contentPadding: EdgeInsets.zero,
                value: _members.contains(authority['id']),
                title: Text(authority['displayName'] as String),
                subtitle: Text(authority['department'] as String),
                onChanged: (value) => setState(() {
                  final id = authority['id'] as String;
                  if (value == true) {
                    _members.add(id);
                  } else {
                    _members.remove(id);
                  }
                }),
              ),
            if (_error != null)
              Padding(
                padding: const EdgeInsets.only(top: 8),
                child: Text(
                  _error!,
                  style: TextStyle(color: Theme.of(context).colorScheme.error),
                ),
              ),
          ],
        ),
      ),
    ),
    actions: [
      TextButton(
        onPressed: () => Navigator.pop(context),
        child: const Text('Cancel'),
      ),
      FilledButton(
        onPressed: () {
          final level = int.tryParse(_level.text);
          if (_name.text.trim().isEmpty ||
              _department.text.trim().isEmpty ||
              level == null ||
              level < 1 ||
              _members.isEmpty ||
              (widget.authorities.isNotEmpty && _parentId == null)) {
            setState(
              () => _error = 'Enter team details, select a reporting parent and at least one member.',
            );
            return;
          }
          Navigator.pop(context, {
            'displayName': _name.text.trim(),
            'departmentName': _department.text.trim(),
            'authorityLevel': level,
            'parentAuthorityId': _parentId,
            'memberAccountIds': _members.toList(),
          });
        },
        child: const Text('Create team'),
      ),
    ],
  );
}

class _AuthorityPermissionDialog extends StatefulWidget {
  const _AuthorityPermissionDialog({
    required this.api,
    required this.accountId,
    required this.department,
  });

  final CampusApiClient api;
  final String accountId;
  final String department;

  @override
  State<_AuthorityPermissionDialog> createState() =>
      _AuthorityPermissionDialogState();
}

class _AuthorityPermissionDialogState
    extends State<_AuthorityPermissionDialog> {
  static const _scopeOptions = <String, List<String>>{
    'complaint.view_assigned': ['assigned'],
    'complaint.view_department': ['department'],
    'complaint.view_branch': ['branch'],
    'complaint.update_assigned': ['assigned'],
    'complaint.reassign_department': ['department', 'branch'],
    'complaint.merge_assigned': ['assigned'],
    'complaint.view_sensitive': ['assigned', 'department', 'branch'],
    'announcement.publish': ['global'],
    'leaderboard.view': ['global'],
    'analytics.view_branch': ['branch', 'global'],
  };

  static const _labels = <String, String>{
    'complaint.view_assigned': 'View assigned complaints',
    'complaint.view_department': 'View department complaints',
    'complaint.view_branch': 'View branch complaints',
    'complaint.update_assigned': 'Update complaints',
    'complaint.reassign_department': 'Reassign complaints',
    'complaint.merge_assigned': 'Merge complaints',
    'complaint.view_sensitive': 'View sensitive complaints',
    'announcement.publish': 'Publish official announcements',
    'leaderboard.view': 'View authority leaderboard',
    'analytics.view_branch': 'View branch analytics',
  };

  final Set<String> _enabled = {};
  final Map<String, String> _scopes = {
    'complaint.view_assigned': 'assigned',
    'complaint.view_department': 'department',
    'complaint.view_branch': 'branch',
    'complaint.update_assigned': 'assigned',
    'complaint.reassign_department': 'department',
    'complaint.merge_assigned': 'assigned',
    'complaint.view_sensitive': 'assigned',
    'announcement.publish': 'global',
    'leaderboard.view': 'global',
    'analytics.view_branch': 'branch',
  };
  late final _department = TextEditingController(text: widget.department);
  String? _error;
  bool _loading = true;
  bool _saving = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final grants = await widget.api.authorityPermissions(widget.accountId);
      if (!mounted) return;
      setState(() {
        for (final grant in grants) {
          final key = grant['permissionKey'] as String;
          if (!_scopeOptions.containsKey(key)) continue;
          _enabled.add(key);
          _scopes[key] = grant['scopeType'] as String;
          if (grant['scopeDepartment'] is String) {
            _department.text = grant['scopeDepartment'] as String;
          }
        }
        _loading = false;
        _error = null;
      });
    } on CampusApiException catch (error) {
      if (mounted) {
        setState(() {
          _loading = false;
          _error = error.message;
        });
      }
    }
  }

  Future<void> _save() async {
    setState(() {
      _saving = true;
      _error = null;
    });
    try {
      await widget.api.setAuthorityPermissions(widget.accountId, [
        for (final key in _enabled)
          {
            'permissionKey': key,
            'scopeType': _scopes[key],
            if (_scopes[key] == 'department')
              'scopeDepartment': _department.text.trim(),
          },
      ]);
      if (mounted) Navigator.pop(context, true);
    } on CampusApiException catch (error) {
      if (mounted) {
        setState(() {
          _saving = false;
          _error = error.message;
        });
      }
    }
  }

  @override
  void dispose() {
    _department.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: const Text('Authority access'),
    content: SizedBox(
      width: 460,
      height: 500,
      child: _loading
          ? const Center(child: CircularProgressIndicator())
          : Column(
              children: [
                if (_error != null)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 8),
                    child: Text(
                      _error!,
                      style: TextStyle(
                        color: Theme.of(context).colorScheme.error,
                      ),
                    ),
                  ),
                TextField(
                  controller: _department,
                  decoration: const InputDecoration(
                    labelText: 'Department scope',
                    helperText: 'Used only by grants scoped to a department.',
                  ),
                ),
                const SizedBox(height: 8),
                Expanded(
                  child: ListView(
                    children: [
                      for (final entry in _labels.entries)
                        Card(
                          child: Column(
                            children: [
                              SwitchListTile(
                                title: Text(entry.value),
                                value: _enabled.contains(entry.key),
                                onChanged: _saving
                                    ? null
                                    : (enabled) => setState(() {
                                        if (enabled) {
                                          _enabled.add(entry.key);
                                        } else {
                                          _enabled.remove(entry.key);
                                        }
                                      }),
                              ),
                              if (_enabled.contains(entry.key))
                                Padding(
                                  padding: const EdgeInsets.fromLTRB(
                                    16,
                                    0,
                                    16,
                                    12,
                                  ),
                                  child: DropdownButtonFormField<String>(
                                    initialValue: _scopes[entry.key],
                                    decoration: const InputDecoration(
                                      labelText: 'Scope',
                                    ),
                                    items: [
                                      for (final scope
                                          in _scopeOptions[entry.key]!)
                                        DropdownMenuItem(
                                          value: scope,
                                          child: Text(adminCapitalize(scope)),
                                        ),
                                    ],
                                    onChanged: _saving
                                        ? null
                                        : (scope) {
                                            if (scope != null) {
                                              setState(
                                                () =>
                                                    _scopes[entry.key] = scope,
                                              );
                                            }
                                          },
                                  ),
                                ),
                            ],
                          ),
                        ),
                    ],
                  ),
                ),
              ],
            ),
    ),
    actions: [
      TextButton(
        onPressed: _saving ? null : () => Navigator.pop(context, false),
        child: const Text('Cancel'),
      ),
      FilledButton(
        onPressed: _loading || _saving ? null : _save,
        child: Text(_saving ? 'Saving…' : 'Save access'),
      ),
    ],
  );
}

class _AuthorityTreeEntry {
  const _AuthorityTreeEntry(this.authority, this.number, this.depth);
  final Map<String, dynamic> authority;
  final String number;
  final int depth;
}

List<_AuthorityTreeEntry> _buildAuthorityTree(
  List<Map<String, dynamic>> authorities,
) {
  final byId = {
    for (final authority in authorities) authority['id'] as String: authority,
  };
  final children = <String, List<Map<String, dynamic>>>{};
  final roots = <Map<String, dynamic>>[];
  for (final authority in authorities) {
    final parentId = authority['parentId'] as String?;
    if (parentId == null || !byId.containsKey(parentId)) {
      roots.add(authority);
    } else {
      children.putIfAbsent(parentId, () => []).add(authority);
    }
  }
  int compareNames(Map<String, dynamic> a, Map<String, dynamic> b) =>
      (a['displayName'] as String).compareTo(b['displayName'] as String);
  roots.sort(compareNames);
  for (final values in children.values) {
    values.sort(compareNames);
  }

  final result = <_AuthorityTreeEntry>[];
  final visited = <String>{};
  void visit(Map<String, dynamic> authority, String number, int depth) {
    final id = authority['id'] as String;
    if (!visited.add(id)) return;
    result.add(_AuthorityTreeEntry(authority, number, depth));
    final descendants = children[id] ?? [];
    for (var index = 0; index < descendants.length; index++) {
      visit(descendants[index], '$number.${index + 1}', depth + 1);
    }
  }

  for (var index = 0; index < roots.length; index++) {
    visit(roots[index], '${index + 1}', 0);
  }
  for (final authority in authorities) {
    if (!visited.contains(authority['id'])) {
      visit(authority, '${result.length + 1}', 0);
    }
  }
  return result;
}

String _authorityPath(
  List<Map<String, dynamic>> authorities,
  String? parentId,
  Map<String, String> numbers,
) {
  final byId = {for (final item in authorities) item['id'] as String: item};
  final chain = <String>[];
  final visited = <String>{};
  var currentId = parentId;
  while (currentId != null && visited.add(currentId)) {
    final authority = byId[currentId];
    if (authority == null) break;
    chain.add(
      '${numbers[currentId] ?? '?'} · ${authority['displayName'] as String}',
    );
    currentId = authority['parentId'] as String?;
  }
  return chain.reversed.join('  ›  ');
}

class _AuthorityForm extends StatefulWidget {
  const _AuthorityForm({required this.authorities});
  final List<Map<String, dynamic>> authorities;

  @override
  State<_AuthorityForm> createState() => _AuthorityFormState();
}

class _AuthorityFormState extends State<_AuthorityForm> {
  final _email = TextEditingController();
  final _username = TextEditingController();
  final _displayName = TextEditingController();
  final _department = TextEditingController();
  final _password = TextEditingController();
  final _registration = TextEditingController();
  final _societySlug = TextEditingController();
  final _societyType = TextEditingController(text: 'General');
  final _societyDescription = TextEditingController();
  final _societyWebsite = TextEditingController();
  final _level = TextEditingController(text: '1');
  String _role = 'authority';
  String? _parentId;
  String? _error;

  @override
  void initState() {
    super.initState();
    final root = widget.authorities.where((item) => item['parentId'] == null);
    if (root.isNotEmpty) _parentId = root.first['id'] as String;
  }

  @override
  void dispose() {
    _email.dispose();
    _username.dispose();
    _displayName.dispose();
    _department.dispose();
    _password.dispose();
    _registration.dispose();
    _level.dispose();
    _societySlug.dispose();
    _societyType.dispose();
    _societyDescription.dispose();
    _societyWebsite.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final numbers = {
      for (final entry in _buildAuthorityTree(widget.authorities))
        entry.authority['id'] as String: entry.number,
    };
    final superiorPath = _authorityPath(widget.authorities, _parentId, numbers);
    final childIndex =
        widget.authorities
            .where((item) => item['parentId'] == _parentId)
            .length +
        1;
    final proposedNumber = _parentId == null
        ? '1'
        : '${numbers[_parentId] ?? '?'}.$childIndex';
    final hasRoot = widget.authorities.any((item) => item['parentId'] == null);

    return AlertDialog(
      title: const Text('Create user account'),
      content: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            DropdownButtonFormField<String>(
              initialValue: _role,
              decoration: const InputDecoration(labelText: 'Account role'),
              items: const [
                DropdownMenuItem(value: 'student', child: Text('Student')),
                DropdownMenuItem(value: 'authority', child: Text('Authority')),
                DropdownMenuItem(
                  value: 'society',
                  child: Text('Society account'),
                ),
                DropdownMenuItem(value: 'admin', child: Text('System admin')),
              ],
              onChanged: (value) {
                if (value != null) setState(() => _role = value);
              },
            ),
            const SizedBox(height: 12),
            TextField(
              controller: _email,
              keyboardType: TextInputType.emailAddress,
              decoration: const InputDecoration(
                labelText: 'Email',
                helperText: 'Any valid email domain is allowed.',
              ),
            ),
            const SizedBox(height: 12),
            TextField(
              controller: _username,
              decoration: const InputDecoration(labelText: 'Username'),
            ),
            const SizedBox(height: 12),
            TextField(
              controller: _displayName,
              decoration: const InputDecoration(labelText: 'Display name'),
            ),
            const SizedBox(height: 12),
            TextField(
              controller: _department,
              decoration: const InputDecoration(
                labelText: 'Department / office',
              ),
            ),
            if (_role == 'student') ...[
              const SizedBox(height: 12),
              TextField(
                controller: _registration,
                decoration: const InputDecoration(
                  labelText: 'Registration number (optional)',
                ),
              ),
            ],
            if (_role == 'society') ...[
              const SizedBox(height: 12),
              TextField(
                controller: _societySlug,
                decoration: const InputDecoration(
                  labelText: 'Public profile URL name',
                  helperText: 'Lowercase letters, numbers, and hyphens.',
                ),
              ),
              const SizedBox(height: 12),
              TextField(
                controller: _societyType,
                decoration: const InputDecoration(
                  labelText: 'Society category',
                ),
              ),
              const SizedBox(height: 12),
              TextField(
                controller: _societyDescription,
                minLines: 2,
                maxLines: 4,
                decoration: const InputDecoration(
                  labelText: 'Society description',
                ),
              ),
              const SizedBox(height: 12),
              TextField(
                controller: _societyWebsite,
                keyboardType: TextInputType.url,
                decoration: const InputDecoration(
                  labelText: 'Website (optional)',
                ),
              ),
              const SizedBox(height: 6),
              const Text(
                'This account becomes the society profile and initial owner. Add other staff from its Society dashboard.',
              ),
            ],
            const SizedBox(height: 12),
            TextField(
              controller: _password,
              obscureText: true,
              decoration: const InputDecoration(
                labelText: 'Initial password',
                helperText: 'At least 8 characters. Give it to the new user.',
              ),
            ),
            if (_role == 'authority') ...[
              const SizedBox(height: 12),
              TextField(
                controller: _level,
                keyboardType: TextInputType.number,
                decoration: const InputDecoration(
                  labelText: 'Tree display level',
                  helperText: 'Used for sorting and labels only.',
                ),
              ),
              const SizedBox(height: 12),
              DropdownButtonFormField<String>(
                initialValue: _parentId,
                decoration: const InputDecoration(labelText: 'Reports to'),
                items: [
                  if (!hasRoot)
                    const DropdownMenuItem(
                      value: null,
                      child: Text('Top of reporting tree'),
                    ),
                  for (final entry in _buildAuthorityTree(widget.authorities))
                    DropdownMenuItem(
                      value: entry.authority['id'] as String,
                      child: Text(
                        '${entry.number} · ${entry.authority['displayName']}',
                      ),
                    ),
                ],
                onChanged: (value) => setState(() => _parentId = value),
              ),
              if (superiorPath.isNotEmpty || !hasRoot) ...[
                const SizedBox(height: 8),
                Container(
                  width: double.infinity,
                  padding: const EdgeInsets.all(12),
                  decoration: BoxDecoration(
                    color: const Color(0xFFEAF4ED),
                    borderRadius: BorderRadius.circular(14),
                  ),
                  child: Text(
                    _parentId == null
                        ? 'Proposed position: reporting tree root'
                        : 'Superior chain: $superiorPath\n'
                              'New authority number: $proposedNumber',
                    style: const TextStyle(
                      color: Color(0xFF245D43),
                      fontSize: 12,
                      height: 1.4,
                      fontWeight: FontWeight.w600,
                    ),
                  ),
                ),
              ],
            ],
            if (_error != null) ...[
              const SizedBox(height: 8),
              Text(
                _error!,
                style: TextStyle(color: Theme.of(context).colorScheme.error),
              ),
            ],
          ],
        ),
      ),
      actions: [
        TextButton(
          onPressed: () => Navigator.pop(context),
          child: const Text('Cancel'),
        ),
        FilledButton(
          onPressed: () {
            final level = _role == 'authority'
                ? int.tryParse(_level.text)
                : null;
            if (_email.text.trim().isEmpty ||
                _username.text.trim().isEmpty ||
                _displayName.text.trim().isEmpty ||
                _department.text.trim().isEmpty ||
                _password.text.length < 8 ||
                (_role == 'authority' && (level == null || level < 1))) {
              setState(() => _error = 'Complete all required fields.');
              return;
            }
            Navigator.pop(context, {
              'email': _email.text.trim(),
              'username': _username.text.trim(),
              'displayName': _displayName.text.trim(),
              'departmentName': _department.text.trim(),
              'role': _role,
              'password': _password.text,
              'registrationNumber': _role == 'student'
                  ? _registration.text.trim()
                  : null,
              'authorityLevel': level,
              'parentAuthorityId': _role == 'authority' ? _parentId : null,
              'societySlug': _role == 'society'
                  ? _societySlug.text.trim()
                  : null,
              'societyType': _role == 'society'
                  ? _societyType.text.trim()
                  : null,
              'societyDescription': _role == 'society'
                  ? _societyDescription.text.trim()
                  : null,
              'societyWebsiteUrl': _role == 'society'
                  ? _societyWebsite.text.trim()
                  : null,
            });
          },
          child: const Text('Create account'),
        ),
      ],
    );
  }
}

class _AuthorityHierarchyForm extends StatefulWidget {
  const _AuthorityHierarchyForm({
    required this.authority,
    required this.authorities,
  });

  final Map<String, dynamic> authority;
  final List<Map<String, dynamic>> authorities;

  @override
  State<_AuthorityHierarchyForm> createState() =>
      _AuthorityHierarchyFormState();
}

class _AuthorityHierarchyFormState extends State<_AuthorityHierarchyForm> {
  late final TextEditingController _level = TextEditingController(
    text: '${widget.authority['level']}',
  );
  late String? _parentId = widget.authority['parentId'] as String?;
  String? _error;

  @override
  void dispose() {
    _level.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final numbers = {
      for (final entry in _buildAuthorityTree(widget.authorities))
        entry.authority['id'] as String: entry.number,
    };
    final path = _authorityPath(widget.authorities, _parentId, numbers);
    final childIndex =
        widget.authorities
            .where((item) => item['parentId'] == _parentId)
            .length +
        1;
    final proposedNumber = _parentId == null
        ? '1'
        : '${numbers[_parentId] ?? '?'}.$childIndex';
    final isRoot = widget.authority['parentId'] == null;

    return AlertDialog(
      title: const Text('Change reporting line'),
      content: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            TextField(
              controller: _level,
              keyboardType: TextInputType.number,
              decoration: const InputDecoration(
                labelText: 'Tree display level',
                helperText: 'Used for sorting and labels only.',
              ),
            ),
            const SizedBox(height: 12),
            DropdownButtonFormField<String>(
              initialValue: _parentId,
              decoration: const InputDecoration(labelText: 'Reports to'),
              items: [
                if (isRoot)
                  const DropdownMenuItem(
                    value: null,
                    child: Text('Top of reporting tree'),
                  ),
                for (final entry in _buildAuthorityTree(widget.authorities))
                  DropdownMenuItem(
                    value: entry.authority['id'] as String,
                    child: Text(
                      '${entry.number} · ${entry.authority['displayName']}',
                    ),
                  ),
              ],
              onChanged: (value) => setState(() => _parentId = value),
            ),
            if (path.isNotEmpty) ...[
              const SizedBox(height: 8),
              Container(
                width: double.infinity,
                padding: const EdgeInsets.all(12),
                decoration: BoxDecoration(
                  color: const Color(0xFFEAF4ED),
                  borderRadius: BorderRadius.circular(14),
                ),
                child: Text(
                  'Superior chain: $path\n'
                  'Tree number: $proposedNumber',
                  style: const TextStyle(
                    color: Color(0xFF245D43),
                    fontSize: 12,
                    height: 1.4,
                    fontWeight: FontWeight.w600,
                  ),
                ),
              ),
            ],
            if (_error != null) ...[
              const SizedBox(height: 8),
              Text(
                _error!,
                style: TextStyle(color: Theme.of(context).colorScheme.error),
              ),
            ],
          ],
        ),
      ),
      actions: [
        TextButton(
          onPressed: () => Navigator.pop(context),
          child: const Text('Cancel'),
        ),
        FilledButton(
          onPressed: () {
            final level = int.tryParse(_level.text);
            if (level == null || level < 1) {
              setState(() => _error = 'Enter a positive seniority level.');
              return;
            }
            if (isRoot && _parentId != null) {
              setState(
                () => _error = 'The root account must remain at the top.',
              );
              return;
            }
            Navigator.pop(context, {
              'authorityLevel': level,
              'parentAuthorityId': _parentId,
            });
          },
          child: const Text('Save hierarchy'),
        ),
      ],
    );
  }
}

class ComplaintRoutesPage extends StatefulWidget {
  const ComplaintRoutesPage({required this.api, super.key});
  final CampusApiClient api;

  @override
  State<ComplaintRoutesPage> createState() => _ComplaintRoutesPageState();
}

class _ComplaintRoutesPageState extends State<ComplaintRoutesPage> {
  List<Map<String, dynamic>>? _routes;
  List<Map<String, dynamic>> _authorities = [];
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final results = await Future.wait([
        widget.api.complaintRoutes(),
        widget.api.adminAuthorities(),
      ]);
      if (mounted) {
        setState(() {
          _routes = results[0];
          _authorities = results[1];
          _error = null;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  Future<void> _configure(Map<String, dynamic>? route) async {
    final data = await showDialog<Map<String, dynamic>>(
      context: context,
      builder: (_) => _RouteForm(authorities: _authorities, route: route),
    );
    if (data == null) return;
    try {
      await widget.api.setComplaintRoute(
        category: data['category'] as String,
        authorityId: data['authorityId'] as String,
        backupAuthorityId: data['backupAuthorityId'] as String?,
        isActive: data['isActive'] as bool,
        acknowledgementDays: data['acknowledgementDays'] as int,
        responseDays: data['responseDays'] as int,
        reason: data['reason'] as String,
      );
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(error.message)));
      }
    }
  }

  Future<void> _showRouteHistory(String category) async {
    try {
      final history = await widget.api.complaintRouteHistory(category);
      if (!mounted) return;
      await showDialog<void>(
        context: context,
        builder: (context) => AlertDialog(
          title: Text('$category route history'),
          content: SizedBox(
            width: 420,
            height: 360,
            child: history.isEmpty
                ? const Center(child: Text('No route changes recorded.'))
                : ListView(
                    children: [
                      for (final event in history)
                        ListTile(
                          title: Text(
                            '${event['previousAuthority'] ?? 'None'} → '
                            '${event['authority'] ?? 'None'}'
                            ' · backup ${event['previousBackup'] ?? 'None'} → '
                            '${event['backupAuthority'] ?? 'None'}',
                          ),
                          subtitle: Text(
                            '${event['reason']} · ${event['actor'] ?? 'System'} · ${event['changedAt']}',
                          ),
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

  @override
  Widget build(BuildContext context) {
    if (_error != null) {
      return AdminErrorPanel(message: _error!, onRetry: _load);
    }
    final routes = _routes;
    if (routes == null) return const Center(child: CircularProgressIndicator());
    return ListView(
      children: [
        Padding(
          padding: const EdgeInsets.all(12),
          child: FilledButton.icon(
            onPressed: () => _configure(null),
            icon: const Icon(Icons.add),
            label: const Text('Add complaint category route'),
          ),
        ),
        for (final route in routes)
          ListTile(
            title: Text(route['category'] as String),
            subtitle: Text(
              '${route['authority']} · ${route['department']}'
              '${route['backupAuthority'] == null ? '' : ' · backup: ${route['backupAuthority']}'}'
              ' · ${route['isActive'] == true ? 'active' : 'inactive'}'
              ' · ${route['responseDays']} weekdays',
            ),
            trailing: Row(
              mainAxisSize: MainAxisSize.min,
              children: [
                IconButton(
                  tooltip: 'View route history',
                  onPressed: () =>
                      _showRouteHistory(route['category'] as String),
                  icon: const Icon(Icons.history),
                ),
                const Icon(Icons.edit_outlined),
              ],
            ),
            onTap: () => _configure(route),
          ),
        if (routes.isEmpty)
          const AdminEmptyCard(
            'No complaint routes. Create authorities first, then add categories.',
          ),
      ],
    );
  }
}

class _RouteForm extends StatefulWidget {
  const _RouteForm({required this.authorities, required this.route});
  final List<Map<String, dynamic>> authorities;
  final Map<String, dynamic>? route;

  @override
  State<_RouteForm> createState() => _RouteFormState();
}

class _RouteFormState extends State<_RouteForm> {
  late final _category = TextEditingController(
    text: widget.route?['category'] as String? ?? '',
  );
  late final _responseDays = TextEditingController(
    text: (widget.route?['responseDays'] ?? 5).toString(),
  );
  late final _acknowledgementDays = TextEditingController(
    text: (widget.route?['acknowledgementDays'] ?? 2).toString(),
  );
  final _reason = TextEditingController();
  String? _authorityId;
  String? _backupAuthorityId;
  late bool _isActive = widget.route?['isActive'] as bool? ?? true;

  @override
  void dispose() {
    _category.dispose();
    _responseDays.dispose();
    _acknowledgementDays.dispose();
    _reason.dispose();
    super.dispose();
  }

  @override
  void initState() {
    super.initState();
    _authorityId = widget.route?['authorityId'] as String?;
    _backupAuthorityId = widget.route?['backupAuthorityId'] as String?;
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: const Text('Configure complaint route'),
    content: Column(
      mainAxisSize: MainAxisSize.min,
      children: [
        TextField(
          controller: _category,
          enabled: widget.route == null,
          onChanged: (_) => setState(() {}),
          decoration: const InputDecoration(labelText: 'Category'),
        ),
        DropdownButtonFormField<String>(
          initialValue: _authorityId,
          decoration: const InputDecoration(labelText: 'Primary authority'),
          items: [
            for (final authority in widget.authorities)
              DropdownMenuItem(
                value: authority['id'] as String,
                child: Text(authority['displayName'] as String),
              ),
          ],
          onChanged: (value) => setState(() => _authorityId = value),
        ),
        DropdownButtonFormField<String?>(
          initialValue: _backupAuthorityId,
          decoration: const InputDecoration(
            labelText: 'Backup authority (optional)',
          ),
          items: [
            const DropdownMenuItem<String?>(value: null, child: Text('None')),
            for (final authority in widget.authorities)
              if (authority['id'] != _authorityId)
                DropdownMenuItem(
                  value: authority['id'] as String,
                  child: Text(authority['displayName'] as String),
                ),
          ],
          onChanged: (value) => setState(() => _backupAuthorityId = value),
        ),
        TextField(
          controller: _acknowledgementDays,
          keyboardType: TextInputType.number,
          onChanged: (_) => setState(() {}),
          decoration: const InputDecoration(
            labelText: 'Initial acknowledgement target (weekdays)',
          ),
        ),
        TextField(
          controller: _responseDays,
          keyboardType: TextInputType.number,
          onChanged: (_) => setState(() {}),
          decoration: const InputDecoration(
            labelText: 'Escalation after weekdays',
          ),
        ),
        TextField(
          controller: _reason,
          onChanged: (_) => setState(() {}),
          decoration: const InputDecoration(labelText: 'Change reason'),
        ),
        SwitchListTile(
          contentPadding: EdgeInsets.zero,
          title: const Text('Route active'),
          value: _isActive,
          onChanged: (value) => setState(() => _isActive = value),
        ),
      ],
    ),
    actions: [
      TextButton(
        onPressed: () => Navigator.pop(context),
        child: const Text('Cancel'),
      ),
      FilledButton(
        onPressed:
            _authorityId == null ||
                _authorityId == _backupAuthorityId ||
                _category.text.trim().isEmpty ||
                (int.tryParse(_acknowledgementDays.text) ?? 0) < 1 ||
                (int.tryParse(_acknowledgementDays.text) ?? 31) > 30 ||
                (int.tryParse(_responseDays.text) ?? 0) < 1 ||
                (int.tryParse(_responseDays.text) ?? 31) > 30 ||
                (int.tryParse(_acknowledgementDays.text) ?? 0) >=
                    (int.tryParse(_responseDays.text) ?? 0) ||
                _reason.text.trim().isEmpty
            ? null
            : () => Navigator.pop(context, {
                'category': _category.text.trim(),
                'authorityId': _authorityId!,
                'backupAuthorityId': _backupAuthorityId,
                'isActive': _isActive,
                'acknowledgementDays': int.parse(_acknowledgementDays.text),
                'responseDays': int.parse(_responseDays.text),
                'reason': _reason.text.trim(),
              }),
        child: const Text('Save route'),
      ),
    ],
  );
}
