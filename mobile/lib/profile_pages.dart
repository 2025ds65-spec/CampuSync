import 'dart:async';

import 'package:cached_network_image/cached_network_image.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:image_picker/image_picker.dart';

import 'api_client.dart';
import 'feed_page.dart';

class ProfilePage extends StatefulWidget {
  const ProfilePage({
    required this.api,
    required this.account,
    this.onLogout,
    this.profileId,
    super.key,
  });

  final CampusApiClient api;
  final Map<String, dynamic> account;
  final Future<void> Function()? onLogout;
  final String? profileId;

  @override
  State<ProfilePage> createState() => _ProfilePageState();
}

class _ProfilePageState extends State<ProfilePage> {
  Map<String, dynamic>? _profile;
  List<Map<String, dynamic>> _posts = [];
  bool _loading = true;
  String? _error;
  String? _postsError;

  String get _accountId => widget.profileId ?? widget.account['id'] as String;
  bool get _isSelf => _accountId == widget.account['id'];

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    if (!mounted) return;
    setState(() {
      _loading = true;
      _error = null;
      _postsError = null;
    });
    final profileFuture = widget.api.account(_accountId);
    final postsFuture = () async {
      try {
        return (posts: await widget.api.accountPosts(_accountId), error: null);
      } catch (error) {
        return (posts: null, error: error);
      }
    }();
    try {
      final profile = await profileFuture;
      if (!mounted) return;
      setState(() {
        _profile = profile;
      });
    } catch (error) {
      if (mounted) {
        setState(() {
          _error = error is CampusApiException
              ? error.message
              : 'Could not load this profile: $error';
          _loading = false;
        });
      }
      return;
    }

    final postsResult = await postsFuture;
    if (!mounted) return;
    setState(() {
      _posts = postsResult.posts ?? [];
      final postsError = postsResult.error;
      _postsError = postsError == null
          ? null
          : postsError is CampusApiException
          ? postsError.message
          : 'Could not load posts: $postsError';
      _loading = false;
    });
  }

  Future<void> _editProfile() async {
    final profile = _profile;
    if (profile == null) return;
    final username = TextEditingController(text: profile['username'] as String);
    final displayName = TextEditingController(
      text: profile['displayName'] as String,
    );
    final bio = TextEditingController(text: profile['bio'] as String? ?? '');
    final save = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Edit profile'),
        content: SingleChildScrollView(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              TextField(
                controller: username,
                decoration: const InputDecoration(labelText: 'Username'),
              ),
              TextField(
                controller: displayName,
                decoration: const InputDecoration(
                  labelText: 'Public display name',
                ),
              ),
              TextField(
                controller: bio,
                maxLines: 3,
                decoration: const InputDecoration(labelText: 'Bio'),
              ),
            ],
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
    if (save == true) {
      try {
        await widget.api.updateProfile(
          username: username.text.trim(),
          displayName: displayName.text.trim(),
          bio: bio.text.trim(),
        );
        await _load();
      } on CampusApiException catch (error) {
        if (mounted) _showError(error.message);
      }
    }
    username.dispose();
    displayName.dispose();
    bio.dispose();
  }

  Future<void> _setAvatar() async {
    try {
      final file = await ImagePicker().pickImage(
        source: ImageSource.gallery,
        maxWidth: 1024,
        maxHeight: 1024,
        imageQuality: 80,
      );
      if (file == null) return;
      final mediaId = await widget.api.uploadMedia(file);
      await widget.api.setAvatar(mediaId);
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) _showError(error.message);
    } on PlatformException catch (error) {
      if (mounted) {
        _showError(error.message ?? 'Could not open the media picker.');
      }
    }
  }

  Future<void> _manageAvatar({required bool hasAvatar}) async {
    final action = await showModalBottomSheet<String>(
      context: context,
      builder: (context) => SafeArea(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            ListTile(
              leading: const Icon(Icons.photo_library_outlined),
              title: const Text('Choose a new profile photo'),
              onTap: () => Navigator.pop(context, 'change'),
            ),
            if (hasAvatar)
              ListTile(
                leading: const Icon(Icons.delete_outline),
                title: const Text('Remove profile photo'),
                onTap: () => Navigator.pop(context, 'remove'),
              ),
          ],
        ),
      ),
    );
    if (action == 'change') {
      await _setAvatar();
    } else if (action == 'remove') {
      try {
        await widget.api.removeAvatar();
        await _load();
      } on CampusApiException catch (error) {
        if (mounted) _showError(error.message);
      }
    }
  }

  Future<void> _changePassword() async {
    final changed = await showDialog<bool>(
      context: context,
      builder: (_) => _ChangePasswordDialog(api: widget.api),
    );
    if (changed == true && mounted) {
      _showError('Password updated. Other signed-in sessions were logged out.');
    }
  }

  void _openConnections({required bool followers}) {
    Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (_) => Scaffold(
          appBar: AppBar(title: Text(followers ? 'Followers' : 'Following')),
          body: _AccountConnectionsPage(
            api: widget.api,
            accountId: _accountId,
            currentAccount: widget.account,
            followers: followers,
          ),
        ),
      ),
    );
  }

  void _openSavedPosts() {
    Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (_) => Scaffold(
          appBar: AppBar(title: const Text('Saved posts')),
          body: FeedPage(
            api: widget.api,
            account: widget.account,
            savedOnly: true,
          ),
        ),
      ),
    );
  }

  Future<void> _toggleFollow() async {
    final profile = _profile;
    if (profile == null) return;
    try {
      await widget.api.follow(
        profile['id'] as String,
        value: profile['isFollowing'] != true,
      );
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) _showError(error.message);
    }
  }

  void _showError(String message) {
    ScaffoldMessenger.of(context)
        .showSnackBar(SnackBar(content: Text(message)));
  }

  @override
  Widget build(BuildContext context) {
    if (_loading) return const Center(child: CircularProgressIndicator());
    if (_error != null) {
      return Center(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(_error!, textAlign: TextAlign.center),
            const SizedBox(height: 12),
            OutlinedButton(onPressed: _load, child: const Text('Retry')),
          ],
        ),
      );
    }
    final profile = _profile!;
    final avatar = profile['avatarUrl'] as String?;
    return RefreshIndicator(
      onRefresh: _load,
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.all(20),
        children: [
          Center(
            child: Stack(
              children: [
                CircleAvatar(
                  radius: 48,
                  backgroundColor: const Color(0xFFEAF4ED),
                  backgroundImage: avatar == null
                      ? null
                      : CachedNetworkImageProvider(
                          widget.api
                              .mediaUri(avatar.split('/').last, thumbnail: true)
                              .toString(),
                          headers: widget.api.mediaHeaders(),
                          cacheKey: widget.api.mediaCacheKey(
                            avatar.split('/').last,
                            thumbnail: true,
                          ),
                        ),
                  child: avatar == null
                      ? Text(
                          (() {
                            final name =
                                profile['displayName'] as String? ?? '?';
                            return name.isEmpty
                                ? '?'
                                : name.characters.first.toUpperCase();
                          })(),
                          style: const TextStyle(
                            color: Color(0xFF176B4D),
                            fontSize: 32,
                            fontWeight: FontWeight.w800,
                          ),
                        )
                      : null,
                ),
                if (_isSelf)
                  Positioned(
                    right: 0,
                    bottom: 0,
                    child: IconButton.filled(
                      tooltip: 'Change profile picture',
                      onPressed: () => _manageAvatar(hasAvatar: avatar != null),
                      icon: const Icon(Icons.edit, size: 16),
                    ),
                  ),
              ],
            ),
          ),
          const SizedBox(height: 12),
          Text(
            profile['displayName'] as String,
            textAlign: TextAlign.center,
            style: Theme.of(context).textTheme.headlineSmall
                ?.copyWith(fontWeight: FontWeight.w800),
          ),
          Text(
            '@${profile['username']} · ${profile['department']}',
            textAlign: TextAlign.center,
            style: TextStyle(
              color: Theme.of(context).colorScheme.onSurfaceVariant,
            ),
          ),
          if (profile['role'] == 'society') ...[
            const SizedBox(height: 6),
            Row(
              mainAxisAlignment: MainAxisAlignment.center,
              children: [
                Icon(
                  profile['societyVerifiedAt'] != null
                      ? Icons.verified
                      : Icons.groups_outlined,
                  size: 17,
                  color: const Color(0xFF176B4D),
                ),
                const SizedBox(width: 5),
                Text(
                  '${profile['societyType'] ?? 'University society'}'
                  '${profile['societyVerifiedAt'] != null ? ' · Verified' : ''}',
                  style: const TextStyle(color: Color(0xFF176B4D)),
                ),
              ],
            ),
            if ((profile['societyDescription'] as String? ?? '')
                .isNotEmpty) ...[
              const SizedBox(height: 10),
              Text(
                profile['societyDescription'] as String,
                textAlign: TextAlign.center,
              ),
            ],
            if ((profile['societyWebsiteUrl'] as String? ?? '').isNotEmpty ||
                (profile['societyContactEmail'] as String? ?? '')
                    .isNotEmpty) ...[
              const SizedBox(height: 8),
              Text(
                [profile['societyWebsiteUrl'], profile['societyContactEmail']]
                    .whereType<String>()
                    .where((value) => value.isNotEmpty)
                    .join(' · '),
                textAlign: TextAlign.center,
                style: const TextStyle(color: Color(0xFF176B4D)),
              ),
            ],
          ],
          if ((profile['bio'] as String? ?? '').isNotEmpty) ...[
            const SizedBox(height: 10),
            Text(profile['bio'] as String, textAlign: TextAlign.center),
          ],
          const SizedBox(height: 12),
          Row(
            mainAxisAlignment: MainAxisAlignment.center,
            children: [
              TextButton(
                onPressed: () => _openConnections(followers: true),
                child: Text('${profile['followers']} followers'),
              ),
              const SizedBox(width: 8),
              TextButton(
                onPressed: () => _openConnections(followers: false),
                child: Text('${profile['following']} following'),
              ),
            ],
          ),
          const SizedBox(height: 12),
          if (_isSelf)
            OutlinedButton.icon(
              onPressed: _editProfile,
              icon: const Icon(Icons.edit_outlined),
              label: const Text('Edit profile'),
            )
          else
            FilledButton(
              onPressed: _toggleFollow,
              child: Text(
                profile['isFollowing'] == true ? 'Following' : 'Follow',
              ),
            ),
          if (_isSelf)
            OutlinedButton.icon(
              onPressed: _changePassword,
              icon: const Icon(Icons.lock_outline),
              label: const Text('Change password'),
            ),
          if (_isSelf)
            OutlinedButton.icon(
              onPressed: _openSavedPosts,
              icon: const Icon(Icons.bookmarks_outlined),
              label: const Text('Saved posts'),
            ),
          if (_isSelf && widget.onLogout != null)
            TextButton.icon(
              onPressed: widget.onLogout,
              icon: const Icon(Icons.logout),
              label: const Text('Sign out'),
            ),
          const Divider(height: 32),
          Text(
            _isSelf ? 'Your posts' : 'Posts',
            style: Theme.of(context).textTheme.titleMedium
                ?.copyWith(fontWeight: FontWeight.w800),
          ),
          if (_postsError != null)
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 22),
              child: Text(
                'Your profile loaded, but posts could not be loaded: $_postsError',
                style: TextStyle(color: Theme.of(context).colorScheme.error),
              ),
            )
          else if (_posts.isEmpty)
            const Padding(
              padding: EdgeInsets.symmetric(vertical: 22),
              child: Text('No posts to show yet.'),
            ),
          for (final post in _posts)
            Card(
              child: ListTile(
                leading: Icon(
                  post['type'] == 'complaint'
                      ? Icons.campaign_outlined
                      : Icons.article_outlined,
                ),
                title: Text(post['title'] as String),
                subtitle: Text(
                  '${post['type']} · ${post['category']} · ${post['status']}\n${post['body']}',
                  maxLines: 3,
                  overflow: TextOverflow.ellipsis,
                ),
                isThreeLine: true,
                trailing: post['visibility'] == 'private'
                    ? const Icon(Icons.lock_outline)
                    : null,
                onTap: () => showDialog<void>(
                  context: context,
                  builder: (context) => AlertDialog(
                    title: Text(post['title'] as String),
                    content: SingleChildScrollView(
                      child: Text(post['body'] as String),
                    ),
                    actions: [
                      TextButton(
                        onPressed: () => Navigator.pop(context),
                        child: const Text('Close'),
                      ),
                    ],
                  ),
                ),
              ),
            ),
        ],
      ),
    );
  }
}

class _ChangePasswordDialog extends StatefulWidget {
  const _ChangePasswordDialog({required this.api});

  final CampusApiClient api;

  @override
  State<_ChangePasswordDialog> createState() => _ChangePasswordDialogState();
}

class _ChangePasswordDialogState extends State<_ChangePasswordDialog> {
  final _currentPassword = TextEditingController();
  final _newPassword = TextEditingController();
  final _confirmation = TextEditingController();
  String? _error;
  bool _saving = false;

  @override
  void dispose() {
    _currentPassword.dispose();
    _newPassword.dispose();
    _confirmation.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    final currentPassword = _currentPassword.text;
    final newPassword = _newPassword.text;
    if (currentPassword.isEmpty ||
        currentPassword.length > 256 ||
        newPassword.trim().isEmpty ||
        newPassword.length < 8 ||
        newPassword.length > 256) {
      setState(
        () => _error = 'Use your current password and a new password of 8 to 256 characters.',
      );
      return;
    }
    if (newPassword != _confirmation.text) {
      setState(() => _error = 'The new password confirmation does not match.');
      return;
    }
    if (newPassword == currentPassword) {
      setState(
        () => _error =
            'Choose a new password different from your current password.',
      );
      return;
    }

    setState(() {
      _saving = true;
      _error = null;
    });
    try {
      await widget.api.changePassword(
        currentPassword: currentPassword,
        newPassword: newPassword,
      );
      if (mounted) Navigator.pop(context, true);
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: const Text('Change password'),
    content: SingleChildScrollView(
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          TextField(
            controller: _currentPassword,
            obscureText: true,
            autofillHints: const [AutofillHints.password],
            decoration: const InputDecoration(labelText: 'Current password'),
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _newPassword,
            obscureText: true,
            autofillHints: const [AutofillHints.newPassword],
            decoration: const InputDecoration(
              labelText: 'New password',
              helperText: 'Use at least 8 characters.',
            ),
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _confirmation,
            obscureText: true,
            autofillHints: const [AutofillHints.newPassword],
            decoration: const InputDecoration(
              labelText: 'Confirm new password',
            ),
            onSubmitted: (_) => _saving ? null : _submit(),
          ),
          if (_error != null) ...[
            const SizedBox(height: 12),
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
        onPressed: _saving ? null : () => Navigator.pop(context, false),
        child: const Text('Cancel'),
      ),
      FilledButton(
        onPressed: _saving ? null : _submit,
        child: _saving
            ? const SizedBox(
                width: 18,
                height: 18,
                child: CircularProgressIndicator(strokeWidth: 2),
              )
            : const Text('Update password'),
      ),
    ],
  );
}

class _AccountConnectionsPage extends StatefulWidget {
  const _AccountConnectionsPage({
    required this.api,
    required this.accountId,
    required this.currentAccount,
    required this.followers,
  });

  final CampusApiClient api;
  final String accountId;
  final Map<String, dynamic> currentAccount;
  final bool followers;

  @override
  State<_AccountConnectionsPage> createState() =>
      _AccountConnectionsPageState();
}

class _AccountConnectionsPageState extends State<_AccountConnectionsPage> {
  List<Map<String, dynamic>>? _accounts;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final accounts = await widget.api.accountConnections(
        widget.accountId,
        followers: widget.followers,
      );
      if (mounted) {
        setState(() {
          _accounts = accounts;
          _error = null;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  void _openProfile(Map<String, dynamic> account) {
    Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (_) => Scaffold(
          appBar: AppBar(title: const Text('Profile')),
          body: ProfilePage(
            api: widget.api,
            account: widget.currentAccount,
            profileId: account['id'] as String,
          ),
        ),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    if (_error != null) {
      return Center(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            Text(_error!, textAlign: TextAlign.center),
            const SizedBox(height: 12),
            OutlinedButton(onPressed: _load, child: const Text('Retry')),
          ],
        ),
      );
    }
    final accounts = _accounts;
    if (accounts == null) {
      return const Center(child: CircularProgressIndicator());
    }
    if (accounts.isEmpty) {
      return Center(
        child: Text(
          widget.followers ? 'No followers yet.' : 'Not following anyone yet.',
        ),
      );
    }
    return ListView.builder(
      itemCount: accounts.length,
      itemBuilder: (context, index) {
        final account = accounts[index];
        final avatarUrl = account['avatarUrl'] as String?;
        final name = account['displayName'] as String;
        return ListTile(
          leading: CircleAvatar(
            backgroundColor: const Color(0xFFEAF4ED),
            backgroundImage: avatarUrl == null
                ? null
                : CachedNetworkImageProvider(
                    widget.api
                        .mediaUri(avatarUrl.split('/').last, thumbnail: true)
                        .toString(),
                    headers: widget.api.mediaHeaders(),
                    cacheKey: widget.api.mediaCacheKey(
                      avatarUrl.split('/').last,
                      thumbnail: true,
                    ),
                  ),
            child: avatarUrl == null
                ? Text(name.isEmpty ? '?' : name.characters.first.toUpperCase())
                : null,
          ),
          title: Text(name),
          subtitle: Text('@${account['username']} · ${account['department']}'),
          onTap: () => _openProfile(account),
        );
      },
    );
  }
}

class SearchPage extends StatefulWidget {
  const SearchPage({required this.api, required this.account, super.key});

  final CampusApiClient api;
  final Map<String, dynamic> account;

  @override
  State<SearchPage> createState() => _SearchPageState();
}

class _SearchPageState extends State<SearchPage> {
  final _query = TextEditingController();
  List<Map<String, dynamic>> _accounts = [];
  List<Map<String, dynamic>> _complaints = [];
  List<String> _categories = [];
  String? _category;
  String _mode = 'Accounts';
  bool _loading = false;
  String? _error;

  @override
  void initState() {
    super.initState();
    _loadCategories();
  }

  @override
  void dispose() {
    _query.dispose();
    super.dispose();
  }

  Future<void> _loadCategories() async {
    try {
      final categories = await widget.api.complaintCategories();
      if (mounted) setState(() => _categories = categories);
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  Future<void> _search() async {
    if (_mode == 'Accounts' && _query.text.trim().length < 2 ||
        _mode == 'Complaints' &&
            _query.text.trim().length < 2 &&
            _category == null) {
      setState(() => _error = 'Enter at least two characters to search.');
      return;
    }
    setState(() {
      _loading = true;
      _error = null;
    });
    try {
      if (_mode == 'Accounts') {
        final results = await widget.api.searchAccounts(_query.text.trim());
        if (mounted) {
          setState(() {
            _accounts = results;
            _loading = false;
          });
        }
      } else {
        final results = await widget.api.posts(
          type: 'complaint',
          category: _category,
          query: _query.text.trim().length >= 2 ? _query.text.trim() : null,
        );
        if (mounted) {
          setState(() {
            _complaints = results;
            _loading = false;
          });
        }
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

  Future<void> _follow(Map<String, dynamic> account, bool value) async {
    try {
      await widget.api.follow(account['id'] as String, value: value);
      await _search();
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
        padding: const EdgeInsets.fromLTRB(16, 8, 16, 0),
        child: SegmentedButton<String>(
          segments: const [
            ButtonSegment(value: 'Accounts', label: Text('People')),
            ButtonSegment(value: 'Complaints', label: Text('Complaints')),
          ],
          selected: {_mode},
          onSelectionChanged: (selection) {
            setState(() {
              _mode = selection.first;
              _error = null;
            });
            if (_query.text.trim().length >= 2 ||
                (_mode == 'Complaints' && _category != null)) {
              _search();
            }
          },
        ),
      ),
      Padding(
        padding: const EdgeInsets.fromLTRB(16, 8, 16, 4),
        child: TextField(
          controller: _query,
          textInputAction: TextInputAction.search,
          onSubmitted: (_) => _search(),
          decoration: InputDecoration(
            hintText: _mode == 'Accounts'
                ? 'Department, registration number, or username'
                : 'Complaint category or keywords',
            prefixIcon: const Icon(Icons.search),
            suffixIcon: IconButton(
              onPressed: _search,
              icon: const Icon(Icons.arrow_forward),
            ),
            border: OutlineInputBorder(borderRadius: BorderRadius.circular(14)),
          ),
        ),
      ),
      if (_mode == 'Complaints')
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
          child: DropdownButtonFormField<String>(
            initialValue: _category,
            decoration: const InputDecoration(
              labelText: 'Complaint category',
              border: OutlineInputBorder(),
            ),
            items: [
              const DropdownMenuItem<String>(
                value: null,
                child: Text('All categories'),
              ),
              for (final category in _categories)
                DropdownMenuItem(value: category, child: Text(category)),
            ],
            onChanged: (value) {
              setState(() => _category = value);
              if (_query.text.trim().length >= 2 || value != null) {
                _search();
              }
            },
          ),
        ),
      if (_error != null)
        Padding(
          padding: const EdgeInsets.all(12),
          child: Text(
            _error!,
            style: TextStyle(color: Theme.of(context).colorScheme.error),
          ),
        ),
      if (_loading) const LinearProgressIndicator(),
      Expanded(
        child: _mode == 'Accounts'
            ? ListView.builder(
                itemCount: _accounts.length,
                itemBuilder: (context, index) {
                  final item = _accounts[index];
                  return ListTile(
                    leading: CircleAvatar(
                      child: Text(
                        (() {
                          final name = item['displayName'] as String? ?? '?';
                          return name.isEmpty
                              ? '?'
                              : name.characters.first.toUpperCase();
                        })(),
                      ),
                    ),
                    title: Text(item['displayName'] as String),
                    subtitle: Text(
                      '@${item['username']} · ${item['department']}',
                    ),
                    trailing: item['id'] == widget.account['id']
                        ? null
                        : TextButton(
                            onPressed: () =>
                                _follow(item, item['isFollowing'] != true),
                            child: Text(
                              item['isFollowing'] == true
                                  ? 'Following'
                                  : 'Follow',
                            ),
                          ),
                    onTap: () => Navigator.of(context).push(
                      MaterialPageRoute<void>(
                        builder: (_) => Scaffold(
                          appBar: AppBar(title: const Text('Profile')),
                          body: ProfilePage(
                            api: widget.api,
                            account: widget.account,
                            profileId: item['id'] as String,
                          ),
                        ),
                      ),
                    ),
                  );
                },
              )
            : ListView(
                children: [
                  for (final complaint in _complaints)
                    ListTile(
                      leading: const Icon(Icons.report_outlined),
                      title: Text(complaint['title'] as String),
                      subtitle: Text(
                        '${complaint['category']} · ${complaint['status']}',
                      ),
                      trailing: complaint['mergedGroupId'] == null
                          ? null
                          : const Icon(
                              Icons.merge_type,
                              color: Color(0xFF77549A),
                            ),
                      onTap: () => showDialog<void>(
                        context: context,
                        builder: (context) => AlertDialog(
                          title: Text(complaint['title'] as String),
                          content: SingleChildScrollView(
                            child: Text(complaint['body'] as String),
                          ),
                          actions: [
                            TextButton(
                              onPressed: () => Navigator.pop(context),
                              child: const Text('Close'),
                            ),
                          ],
                        ),
                      ),
                    ),
                  if (_complaints.isEmpty && _query.text.length >= 2)
                    const Padding(
                      padding: EdgeInsets.all(24),
                      child: Text('No public complaints matched that search.'),
                    ),
                ],
              ),
      ),
    ],
  );
}

class UserNotificationsPage extends StatefulWidget {
  const UserNotificationsPage({required this.api, super.key});

  final CampusApiClient api;

  @override
  State<UserNotificationsPage> createState() => _UserNotificationsPageState();
}

class _UserNotificationsPageState extends State<UserNotificationsPage> {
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
      final result = await widget.api.notifications();
      if (mounted) {
        final fresh = result['notifications'] as List<dynamic>? ?? [];
        final existing = _data?['notifications'] as List<dynamic>? ?? [];
        final seen = fresh
            .map((item) => (item as Map<String, dynamic>)['id'])
            .toSet();
        setState(() {
          _data = {
            ...result,
            'nextCursor': _data?['nextCursor'] ?? result['nextCursor'],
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
      final page = await widget.api.notifications(cursor: cursor);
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
    final notifications = _data?['notifications'] as List<dynamic>? ?? [];
    if (_data == null) return const Center(child: CircularProgressIndicator());
    final hasMore = _data?['nextCursor'] is String;
    final showFooter =
        hasMore || _loadingMore || (_error != null && notifications.isNotEmpty);
    return RefreshIndicator(
      onRefresh: _load,
      child: Material(
        color: Theme.of(context).scaffoldBackgroundColor,
        child: ListView.builder(
          controller: _scrollController,
          physics: const AlwaysScrollableScrollPhysics(),
          itemCount:
              1 +
              (notifications.isEmpty ? 1 : notifications.length) +
              (showFooter ? 1 : 0),
          itemBuilder: (context, index) {
            if (index == 0) {
              return ListTile(
                title: Text(
                  '${_data?['unreadCount'] ?? 0} unread notifications',
                ),
              );
            }
            if (notifications.isEmpty) {
              return const Padding(
                padding: EdgeInsets.all(24),
                child: Center(child: Text('No notifications yet.')),
              );
            }
            if (index > notifications.length) {
              return Padding(
                padding: const EdgeInsets.all(16),
                child: Center(
                  child: _loadingMore
                      ? const CircularProgressIndicator()
                      : Text(_error ?? 'Scroll to load more'),
                ),
              );
            }
            final raw = notifications[index - 1] as Map<String, dynamic>;
            return ListTile(
              leading: Icon(
                raw['isRead'] == true
                    ? Icons.notifications_none
                    : Icons.notifications_active,
                color: const Color(0xFF176B4D),
              ),
              title: Text(raw['body'] as String),
              subtitle: Text(raw['createdAt'].toString()),
              onTap: raw['isRead'] == true
                  ? null
                  : () async {
                      try {
                        await widget.api.markNotificationRead(
                          raw['id'] as String,
                        );
                        await _load();
                      } on CampusApiException catch (error) {
                        if (context.mounted) {
                          ScaffoldMessenger.of(context).showSnackBar(
                            SnackBar(content: Text(error.message)),
                          );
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
