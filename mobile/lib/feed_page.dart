import 'dart:async';

import 'package:cached_network_image/cached_network_image.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:image_picker/image_picker.dart';
import 'package:video_player/video_player.dart';

import 'api_client.dart';

const _green = Color(0xFF176B4D);
const _muted = Color(0xFF536158);

class FeedPage extends StatefulWidget {
  const FeedPage({
    required this.api,
    required this.account,
    this.type,
    this.savedOnly = false,
    super.key,
  });

  final CampusApiClient api;
  final Map<String, dynamic> account;
  final String? type;
  final bool savedOnly;

  @override
  State<FeedPage> createState() => _FeedPageState();
}

class _FeedPageState extends State<FeedPage> {
  List<Map<String, dynamic>> _posts = [];
  String _filter = 'Latest';
  String _typeFilter = 'question';
  String? _eventCategoryFilter;
  DateTime? _eventDate;
  final TextEditingController _eventVenueFilter = TextEditingController();
  final TextEditingController _eventDepartmentFilter = TextEditingController();
  bool _loading = true;
  bool _loadingMore = false;
  bool _hasMore = true;
  String? _nextCursor;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  @override
  void dispose() {
    _eventVenueFilter.dispose();
    _eventDepartmentFilter.dispose();
    super.dispose();
  }

  Future<void> _pickEventFilterDate() async {
    final selected = await showDatePicker(
      context: context,
      initialDate: _eventDate ?? DateTime.now(),
      firstDate: DateTime.now(),
      lastDate: DateTime.now().add(const Duration(days: 730)),
    );
    if (selected == null || !mounted) return;
    setState(() {
      _eventDate = DateTime(selected.year, selected.month, selected.day);
    });
  }

  Future<void> _applyEventFilters() async {
    setState(() {
      _nextCursor = null;
      _hasMore = true;
    });
    await _load();
  }

  Future<void> _load() async {
    if (!mounted) return;
    setState(() {
      _loading = _posts.isEmpty;
      _error = null;
      _nextCursor = null;
      _hasMore = true;
      _loadingMore = false;
    });
    try {
      final hotTopics = _filter == 'Hot topics' && !widget.savedOnly;
      final postType = widget.type ?? _typeFilter;
      final page = hotTopics
          ? null
          : await widget.api.postsPage(
              type: postType,
              category: postType == 'event' ? _eventCategoryFilter : null,
              eventVenue: postType == 'event'
                  ? _eventVenueFilter.text.trim()
                  : null,
              eventDepartment: postType == 'event'
                  ? _eventDepartmentFilter.text.trim()
                  : null,
              eventFrom: postType == 'event' ? _eventDate : null,
              eventTo: postType == 'event' && _eventDate != null
                  ? _eventDate!.add(const Duration(days: 1))
                  : null,
              followingOnly: _filter == 'Following',
              savedOnly: widget.savedOnly,
            );
      final topicPosts = hotTopics ? await widget.api.hotTopics() : null;
      final posts = topicPosts == null
          ? page!.posts
          : topicPosts.where((post) => post['type'] == postType).toList();
      if (!mounted) return;
      setState(() {
        _posts = posts;
        _nextCursor = page?.nextCursor;
        _hasMore = page?.nextCursor != null;
        _loading = false;
      });
      try {
        await widget.api.trackPostViews(
          posts.map((post) => post['id'] as String).toList(),
        );
      } on CampusApiException {
        // View tracking is telemetry and must not invalidate the loaded feed.
      }
    } on CampusApiException catch (error) {
      if (!mounted) return;
      setState(() {
        _posts = [];
        _error = error.message;
        _loading = false;
      });
    } catch (_) {
      if (!mounted) return;
      setState(() {
        _posts = [];
        _error = 'Connection failed. Check your network and try again.';
        _loading = false;
      });
    }
  }

  Future<void> _loadMore() async {
    final cursor = _nextCursor;
    if (_loading || _loadingMore || !_hasMore || cursor == null) return;
    setState(() => _loadingMore = true);
    try {
      final page = await widget.api.postsPage(
        type: widget.type ?? _typeFilter,
        category: (widget.type ?? _typeFilter) == 'event'
            ? _eventCategoryFilter
            : null,
        eventVenue: (widget.type ?? _typeFilter) == 'event'
            ? _eventVenueFilter.text.trim()
            : null,
        eventDepartment: (widget.type ?? _typeFilter) == 'event'
            ? _eventDepartmentFilter.text.trim()
            : null,
        eventFrom: (widget.type ?? _typeFilter) == 'event' ? _eventDate : null,
        eventTo: (widget.type ?? _typeFilter) == 'event' && _eventDate != null
            ? _eventDate!.add(const Duration(days: 1))
            : null,
        followingOnly: _filter == 'Following',
        savedOnly: widget.savedOnly,
        cursor: cursor,
      );
      if (!mounted) return;
      setState(() {
        _posts = [..._posts, ...page.posts];
        _nextCursor = page.nextCursor;
        _hasMore = page.nextCursor != null;
        _loadingMore = false;
      });
      try {
        await widget.api.trackPostViews(
          page.posts.map((post) => post['id'] as String).toList(),
        );
      } on CampusApiException {
        // View tracking is telemetry and must not invalidate the loaded feed.
      }
    } on CampusApiException catch (error) {
      if (!mounted) return;
      setState(() => _loadingMore = false);
      _message(error.message, isError: true);
    }
  }

  Future<bool> _runAction(Future<void> Function() action) async {
    try {
      await action();
      if (mounted) await _load();
      return true;
    } on CampusApiException catch (error) {
      if (mounted) _message(error.message, isError: true);
      return false;
    }
  }

  Future<void> _toggleInteraction(String postId, String kind) async {
    await widget.api.toggleInteraction(postId, kind);
  }

  void _message(String message, {bool isError = false}) {
    ScaffoldMessenger.of(context).showSnackBar(
      SnackBar(
        content: Text(message),
        backgroundColor: isError ? Theme.of(context).colorScheme.error : null,
      ),
    );
  }

  Future<void> _editEvent(Map<String, dynamic> post) async {
    final update = await showDialog<Map<String, dynamic>>(
      context: context,
      builder: (_) => EventEditDialog(event: post),
    );
    if (update == null) return;
    try {
      await widget.api.updateEvent(
        postId: post['id'] as String,
        title: update['title'] as String,
        body: update['body'] as String,
        venue: update['venue'] as String,
        startsAt: update['startsAt'] as DateTime,
        endsAt: update['endsAt'] as DateTime,
        category: update['category'] as String,
      );
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) _message(error.message, isError: true);
    }
  }

  Future<void> _cancelEvent(Map<String, dynamic> post) async {
    final reason = TextEditingController();
    final cancellationReason = await showDialog<String>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Cancel this event?'),
        content: TextField(
          controller: reason,
          minLines: 2,
          maxLines: 4,
          maxLength: 1000,
          decoration: const InputDecoration(
            labelText: 'Reason to share with followers',
          ),
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(context),
            child: const Text('Keep event'),
          ),
          FilledButton(
            onPressed: () {
              if (reason.text.trim().isNotEmpty) {
                Navigator.pop(context, reason.text.trim());
              }
            },
            child: const Text('Cancel event'),
          ),
        ],
      ),
    );
    reason.dispose();
    if (cancellationReason == null) return;
    try {
      await widget.api.cancelEvent(
        post['id'] as String,
        reason: cancellationReason,
      );
      await _load();
    } on CampusApiException catch (error) {
      if (mounted) _message(error.message, isError: true);
    }
  }

  Future<void> _showHistory(Map<String, dynamic> post) =>
      showModalBottomSheet<void>(
        context: context,
        isScrollControlled: true,
        builder: (_) => ComplaintHistorySheet(
          api: widget.api,
          postId: post['id'] as String,
        ),
      );

  Future<void> _reopenComplaint(Map<String, dynamic> post) async {
    final controller = TextEditingController();
    final reason = await showDialog<String>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Reopen complaint'),
        content: TextField(
          controller: controller,
          autofocus: true,
          maxLength: 1000,
          maxLines: 4,
          decoration: const InputDecoration(
            labelText: 'What still needs to be addressed?',
            border: OutlineInputBorder(),
          ),
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(context),
            child: const Text('Cancel'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(context, controller.text.trim()),
            child: const Text('Reopen'),
          ),
        ],
      ),
    );
    controller.dispose();
    if (reason == null || reason.length < 10) {
      if (reason != null && mounted) {
        _message(
          'Please explain the remaining issue in at least 10 characters.',
          isError: true,
        );
      }
      return;
    }
    if (await _runAction(
      () => widget.api.reopenComplaint(
        postId: post['id'] as String,
        reason: reason,
      ),
    )) {
      if (mounted) {
        _message('Complaint reopened and returned to the action queue.');
      }
    }
  }

  Widget _buildPostCard(Map<String, dynamic> post) => PostCard(
    post: post,
    api: widget.api,
    currentAccount: widget.account,
    onReport: () => _showReport(post),
    onMerged: () => _showMerged(post),
    onComment: () => _showComments(post),
    onLike: () =>
        _runAction(() => _toggleInteraction(post['id'] as String, 'like')),
    onReshare: () => _runAction(
      () => widget.api.setPostReshared(
        post['id'] as String,
        value: post['reshared'] != true,
      ),
    ),
    onSeverity: () =>
        _runAction(() => _toggleInteraction(post['id'] as String, 'severity')),
    onFollow: () => _runAction(
      () => widget.api.follow(
        post['authorId'] as String,
        value: !(post['authorFollowed'] as bool),
      ),
    ),
    onSave: () => _runAction(
      () => widget.api.setPostSaved(
        post['id'] as String,
        value: post['saved'] != true,
      ),
    ),
    onDelete: () =>
        _runAction(() => widget.api.deletePost(post['id'] as String)),
    onRate: (score) => _rateAuthority(post, score),
    onEditEvent: () => _editEvent(post),
    onCancelEvent: () => _cancelEvent(post),
    onHistory: () => _showHistory(post),
    onReopenComplaint: () => _reopenComplaint(post),
    onEventRsvp: (response) => _runAction(
      () => widget.api.setEventRsvp(post['id'] as String, response: response),
    ),
    onEventFollow: () => _runAction(
      () => widget.api.setEventFollow(
        post['id'] as String,
        value: post['eventFollowed'] != true,
      ),
    ),
  );

  Future<void> _showReport(Map<String, dynamic> post) async {
    final reason = await showModalBottomSheet<String>(
      context: context,
      showDragHandle: true,
      builder: (context) => SafeArea(
        child: ListView(
          shrinkWrap: true,
          padding: const EdgeInsets.all(16),
          children: [
            Text('Report post', style: Theme.of(context).textTheme.titleLarge),
            for (final option in [
              'Harassment or bullying',
              'Inappropriate content',
              'Spam or misleading',
              'Something else',
            ])
              ListTile(
                title: Text(option),
                trailing: const Icon(Icons.chevron_right),
                onTap: () => Navigator.pop(context, option),
              ),
          ],
        ),
      ),
    );
    if (reason == null) return;
    if (await _runAction(
      () => widget.api.reportPost(post['id'] as String, reason),
    )) {
      if (mounted) _message('Report sent to the administrator for review.');
    }
  }

  Future<void> _showMerged(Map<String, dynamic> post) async {
    try {
      final complaints = await widget.api.mergedComplaints(
        post['id'] as String,
      );
      if (!mounted) return;
      await showModalBottomSheet<void>(
        context: context,
        showDragHandle: true,
        builder: (context) => SafeArea(
          child: ListView(
            shrinkWrap: true,
            padding: const EdgeInsets.all(16),
            children: [
              Text(
                'Related complaints (${complaints.length})',
                style: Theme.of(context).textTheme.titleLarge,
              ),
              for (final complaint in complaints)
                ListTile(
                  title: Text(complaint['title'] as String),
                  subtitle: Text(
                    '${complaint['author']} · ${complaint['status']}',
                  ),
                ),
            ],
          ),
        ),
      );
    } on CampusApiException catch (error) {
      if (mounted) _message(error.message, isError: true);
    }
  }

  Future<void> _showComments(Map<String, dynamic> post) async {
    final controller = TextEditingController();
    var disposed = false;
    try {
      var comments = await widget.api.comments(post['id'] as String);
      if (!mounted) {
        controller.dispose();
        disposed = true;
        return;
      }
      await showModalBottomSheet<void>(
        context: context,
        isScrollControlled: true,
        showDragHandle: true,
        builder: (context) => StatefulBuilder(
          builder: (context, setSheetState) => Padding(
            padding: EdgeInsets.fromLTRB(
              16,
              8,
              16,
              16 + MediaQuery.viewInsetsOf(context).bottom,
            ),
            child: Column(
              mainAxisSize: MainAxisSize.min,
              children: [
                Text('Comments', style: Theme.of(context).textTheme.titleLarge),
                Flexible(
                  child: ListView(
                    shrinkWrap: true,
                    children: [
                      for (final comment in comments)
                        ListTile(
                          title: Text(comment['author'] as String),
                          subtitle: Text(comment['body'] as String),
                          trailing: comment['authorId'] != widget.account['id']
                              ? IconButton(
                                  tooltip: 'Report comment',
                                  icon: const Icon(Icons.flag_outlined),
                                  onPressed: () async {
                                    try {
                                      await widget.api.reportComment(
                                        comment['id'] as String,
                                        'Inappropriate or abusive comment',
                                      );
                                      if (context.mounted) {
                                        ScaffoldMessenger.of(
                                          context,
                                        ).showSnackBar(
                                          const SnackBar(
                                            content: Text(
                                              'Comment reported for review.',
                                            ),
                                          ),
                                        );
                                      }
                                    } on CampusApiException catch (error) {
                                      if (context.mounted) {
                                        ScaffoldMessenger.of(context)
                                            .showSnackBar(
                                              SnackBar(
                                                content: Text(error.message),
                                              ),
                                            );
                                      }
                                    }
                                  },
                                )
                              : null,
                        ),
                      if (comments.isEmpty)
                        const Padding(
                          padding: EdgeInsets.all(24),
                          child: Text(
                            'No comments yet. Start the conversation.',
                          ),
                        ),
                    ],
                  ),
                ),
                Row(
                  children: [
                    Expanded(
                      child: TextField(
                        controller: controller,
                        decoration: const InputDecoration(
                          hintText: 'Write a comment',
                        ),
                      ),
                    ),
                    IconButton(
                      tooltip: 'Send comment',
                      icon: const Icon(Icons.send_rounded, color: _green),
                      onPressed: () async {
                        final body = controller.text.trim();
                        if (body.isEmpty) return;
                        try {
                          await widget.api.addComment(
                            post['id'] as String,
                            body,
                          );
                          if (!context.mounted) return;
                          comments = await widget.api.comments(
                            post['id'] as String,
                          );
                          if (!context.mounted) return;
                          controller.clear();
                          setSheetState(() {});
                        } on CampusApiException catch (error) {
                          if (context.mounted) {
                            ScaffoldMessenger.of(context).showSnackBar(
                              SnackBar(content: Text(error.message)),
                            );
                          }
                        }
                      },
                    ),
                  ],
                ),
              ],
            ),
          ),
        ),
      );
      if (mounted) await _load();
    } on CampusApiException catch (error) {
      if (mounted) _message(error.message, isError: true);
    } finally {
      if (!disposed) {
        controller.dispose();
      }
    }
  }

  Future<void> _rateAuthority(Map<String, dynamic> post, int score) async {
    final authorityId = post['responsibleAuthorityId'];
    if (authorityId is! String) return;
    if (await _runAction(
      () => widget.api.rateAuthority(
        postId: post['id'] as String,
        authorityId: authorityId,
        score: score,
      ),
    )) {
      if (mounted) _message('Your satisfaction rating was saved.');
    }
  }

  @override
  Widget build(BuildContext context) {
    final type = widget.type;
    final selectedType = type ?? _typeFilter;
    final announcements = _posts
        .where((post) => post['isOfficial'] == true)
        .toList();
    final visible = _posts.where((post) => post['isOfficial'] != true).toList();
    return RefreshIndicator(
      onRefresh: _load,
      child: NotificationListener<ScrollNotification>(
        onNotification: (notification) {
          if (notification.metrics.axis == Axis.vertical &&
              notification.metrics.pixels >=
                  notification.metrics.maxScrollExtent - 300) {
            unawaited(_loadMore());
          }
          return false;
        },
        child: _loading
            ? ListView(
                physics: const AlwaysScrollableScrollPhysics(),
                children: const [
                  SizedBox(height: 220),
                  Center(child: CircularProgressIndicator()),
                ],
              )
            : ListView(
                physics: const AlwaysScrollableScrollPhysics(),
                padding: const EdgeInsets.fromLTRB(0, 4, 0, 28),
                children: [
                  if (_error != null)
                    Container(
                      margin: const EdgeInsets.fromLTRB(14, 8, 14, 4),
                      padding: const EdgeInsets.all(14),
                      decoration: BoxDecoration(
                        color: const Color(0xFFFFF1EF),
                        borderRadius: BorderRadius.circular(16),
                        border: Border.all(color: const Color(0xFFF3D5D0)),
                      ),
                      child: Row(
                        children: [
                          const Icon(
                            Icons.cloud_off_outlined,
                            color: Color(0xFFB4493C),
                            size: 20,
                          ),
                          const SizedBox(width: 10),
                          Expanded(
                            child: Text(
                              _error!,
                              style: const TextStyle(
                                color: Color(0xFF8F382E),
                                fontWeight: FontWeight.w600,
                              ),
                            ),
                          ),
                        ],
                      ),
                    ),
                  if (widget.savedOnly) ...[
                    const _SectionTitle(
                      title: 'Saved posts',
                      icon: Icons.bookmark_outline,
                    ),
                    if (_posts.isEmpty)
                      const _EmptyNotice(
                        message:
                            'Posts you save from the feed will appear here.',
                      ),
                    for (final post in _posts) _buildPostCard(post),
                  ] else ...[
                    if (selectedType == 'event')
                      Padding(
                        padding: const EdgeInsets.fromLTRB(12, 4, 12, 10),
                        child: Card(
                          child: Padding(
                            padding: const EdgeInsets.all(12),
                            child: Column(
                              children: [
                                DropdownButtonFormField<String?>(
                                  initialValue: _eventCategoryFilter,
                                  decoration: const InputDecoration(
                                    labelText: 'Event category',
                                  ),
                                  items: [
                                    const DropdownMenuItem<String?>(
                                      value: null,
                                      child: Text('All categories'),
                                    ),
                                    for (final category in const [
                                      'Academic',
                                      'Departmental',
                                      'Society',
                                      'Sports',
                                      'Other',
                                    ])
                                      DropdownMenuItem<String?>(
                                        value: category,
                                        child: Text(category),
                                      ),
                                  ],
                                  onChanged: (value) => setState(
                                    () => _eventCategoryFilter = value,
                                  ),
                                ),
                                const SizedBox(height: 8),
                                TextField(
                                  controller: _eventVenueFilter,
                                  textInputAction: TextInputAction.search,
                                  onSubmitted: (_) => _applyEventFilters(),
                                  decoration: const InputDecoration(
                                    labelText: 'Venue',
                                    prefixIcon: Icon(Icons.place_outlined),
                                  ),
                                ),
                                const SizedBox(height: 8),
                                TextField(
                                  controller: _eventDepartmentFilter,
                                  textInputAction: TextInputAction.search,
                                  onSubmitted: (_) => _applyEventFilters(),
                                  decoration: const InputDecoration(
                                    labelText: 'Department / organizer',
                                    prefixIcon: Icon(
                                      Icons.account_balance_outlined,
                                    ),
                                  ),
                                ),
                                const SizedBox(height: 4),
                                Row(
                                  children: [
                                    TextButton.icon(
                                      onPressed: _pickEventFilterDate,
                                      icon: const Icon(Icons.calendar_today),
                                      label: Text(
                                        _eventDate == null
                                            ? 'Any date'
                                            : '${_eventDate!.year}-'
                                                  '${_eventDate!.month.toString().padLeft(2, '0')}-'
                                                  '${_eventDate!.day.toString().padLeft(2, '0')}',
                                      ),
                                    ),
                                    if (_eventDate != null)
                                      IconButton(
                                        tooltip: 'Clear date',
                                        onPressed: () =>
                                            setState(() => _eventDate = null),
                                        icon: const Icon(Icons.close),
                                      ),
                                    const Spacer(),
                                    FilledButton(
                                      onPressed: _applyEventFilters,
                                      child: const Text('Apply'),
                                    ),
                                  ],
                                ),
                              ],
                            ),
                          ),
                        ),
                      ),
                    if (type == null) ...[
                      _SectionTitle(
                        title: switch (selectedType) {
                          'complaint' => 'Complaints',
                          'event' => 'Events',
                          _ => 'Questions',
                        },
                        icon: switch (selectedType) {
                          'complaint' => Icons.assignment_outlined,
                          'event' => Icons.event_outlined,
                          _ => Icons.question_answer_outlined,
                        },
                      ),
                      if (type == null)
                        Padding(
                          padding: const EdgeInsets.symmetric(horizontal: 14),
                          child: Wrap(
                            spacing: 8,
                            children: [
                              for (final option in const {
                                'Questions': 'question',
                                'Complaints': 'complaint',
                                'Events': 'event',
                              }.entries)
                                ChoiceChip(
                                  label: Text(option.key),
                                  selected: _typeFilter == option.value,
                                  onSelected: (_) async {
                                    setState(() {
                                      _typeFilter = option.value;
                                      _filter = 'Latest';
                                      _nextCursor = null;
                                      _hasMore = true;
                                    });
                                    await _load();
                                  },
                                ),
                            ],
                          ),
                        ),
                      if (selectedType == 'complaint' &&
                          _filter == 'Hot topics')
                        const Padding(
                          padding: EdgeInsets.fromLTRB(14, 4, 14, 8),
                          child: Text(
                            'Ranked by severity votes × 3, distinct affected '
                            'students × 2, and comments from the last 7 days × 0.5.',
                            style: TextStyle(color: _muted, fontSize: 12),
                          ),
                        ),
                      Padding(
                        padding: const EdgeInsets.symmetric(horizontal: 14),
                        child: Wrap(
                          spacing: 8,
                          children: [
                            for (final filter in [
                              'Latest',
                              'Following',
                              if (selectedType == 'complaint') 'Hot topics',
                            ])
                              ChoiceChip(
                                label: Text(filter),
                                selected: _filter == filter,
                                onSelected: (_) async {
                                  setState(() => _filter = filter);
                                  await _load();
                                },
                              ),
                          ],
                        ),
                      ),
                    ],
                    if (visible.isEmpty)
                      _EmptyNotice(
                        message: selectedType == 'event'
                            ? 'No approved events are listed yet.'
                            : 'Nothing to show here yet. Pull down to refresh.',
                      ),
                    for (final post in visible) _buildPostCard(post),
                    if (type == null) ...[
                      const _SectionTitle(
                        title: 'Official updates',
                        icon: Icons.verified,
                      ),
                      if (announcements.isEmpty)
                        const _EmptyNotice(
                          message: 'No official updates have been posted.',
                        ),
                      for (final post in announcements) _buildPostCard(post),
                    ],
                  ],
                  if (_loadingMore)
                    const Padding(
                      padding: EdgeInsets.symmetric(vertical: 20),
                      child: Center(child: CircularProgressIndicator()),
                    ),
                ],
              ),
      ),
    );
  }
}

class PostCard extends StatelessWidget {
  const PostCard({
    required this.post,
    required this.api,
    required this.currentAccount,
    required this.onReport,
    required this.onMerged,
    required this.onComment,
    required this.onLike,
    required this.onReshare,
    required this.onSeverity,
    required this.onFollow,
    required this.onSave,
    required this.onDelete,
    required this.onRate,
    required this.onEventRsvp,
    required this.onEventFollow,
    required this.onEditEvent,
    required this.onCancelEvent,
    required this.onHistory,
    required this.onReopenComplaint,
    super.key,
  });

  final Map<String, dynamic> post;
  final CampusApiClient api;
  final Map<String, dynamic> currentAccount;
  final VoidCallback onReport;
  final VoidCallback onMerged;
  final VoidCallback onComment;
  final VoidCallback onLike;
  final VoidCallback onReshare;
  final VoidCallback onSeverity;
  final VoidCallback onFollow;
  final VoidCallback onSave;
  final VoidCallback onDelete;
  final ValueChanged<int> onRate;
  final ValueChanged<String?> onEventRsvp;
  final VoidCallback onEventFollow;
  final VoidCallback onEditEvent;
  final VoidCallback onCancelEvent;
  final VoidCallback onHistory;
  final VoidCallback onReopenComplaint;

  @override
  Widget build(BuildContext context) {
    final role = post['authorRole'] as String? ?? 'student';
    final mediaIds = (post['mediaIds'] as List<dynamic>? ?? []).cast<String>();
    final mediaTypes = (post['mediaTypes'] as List<dynamic>? ?? [])
        .cast<String>();
    final isMine = post['authorId'] == currentAccount['id'];
    final groupId = post['mergedGroupId'];
    final canFollow =
        post['authorId'] != null &&
        !isMine &&
        (role == 'student' || role == 'society');
    final canReport = !isMine && currentAccount['role'] != 'admin';
    final resolvedAt = DateTime.tryParse(post['resolvedAt'] as String? ?? '');
    final canReopen =
        post['type'] == 'complaint' &&
        post['status'] == 'resolved' &&
        (currentAccount['role'] == 'admin' ||
            (isMine &&
                resolvedAt != null &&
                !resolvedAt.isBefore(
                  DateTime.now().toUtc().subtract(const Duration(days: 7)),
                )));
    return Card(
      margin: const EdgeInsets.fromLTRB(12, 7, 12, 5),
      elevation: 0,
      color: Colors.white,
      shape: RoundedRectangleBorder(
        borderRadius: BorderRadius.circular(22),
        side: const BorderSide(color: Color(0xFFE7ECE7)),
      ),
      clipBehavior: Clip.antiAlias,
      child: Padding(
        padding: const EdgeInsets.fromLTRB(16, 15, 16, 12),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                CircleAvatar(
                  radius: 22,
                  backgroundColor: const Color(0xFFEAF4ED),
                  child: Text(
                    (() {
                      final name = post['author'] as String? ?? '?';
                      return name.isEmpty
                          ? '?'
                          : name.characters.first.toUpperCase();
                    })(),
                    style: const TextStyle(
                      color: _green,
                      fontWeight: FontWeight.w800,
                    ),
                  ),
                ),
                const SizedBox(width: 10),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Row(
                        children: [
                          Flexible(
                            child: Text(
                              post['author'] as String,
                              maxLines: 1,
                              overflow: TextOverflow.ellipsis,
                              style: const TextStyle(
                                fontWeight: FontWeight.w700,
                              ),
                            ),
                          ),
                          if (role != 'student' || post['isOfficial'] == true)
                            const Padding(
                              padding: EdgeInsets.only(left: 4),
                              child: Icon(
                                Icons.verified,
                                size: 15,
                                color: _green,
                              ),
                            ),
                        ],
                      ),
                      Text(
                        '${post['department']} · ${_formatTime(post['createdAt'])}',
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                        style: const TextStyle(
                          color: _muted,
                          fontSize: 12,
                          fontWeight: FontWeight.w500,
                        ),
                      ),
                    ],
                  ),
                ),
                if (canFollow)
                  TextButton(
                    onPressed: onFollow,
                    child: Text(
                      post['authorFollowed'] == true ? 'Following' : 'Follow',
                    ),
                  ),
                if (canReport || isMine)
                  PopupMenuButton<String>(
                    onSelected: (value) {
                      if (value == 'report') onReport();
                      if (value == 'delete') onDelete();
                      if (value == 'edit-event') onEditEvent();
                      if (value == 'cancel-event') onCancelEvent();
                    },
                    itemBuilder: (_) => [
                      if (canReport)
                        const PopupMenuItem(
                          value: 'report',
                          child: Text('Report post'),
                        ),
                      if (isMine)
                        const PopupMenuItem(
                          value: 'delete',
                          child: Text('Delete my post'),
                        ),
                      if (isMine &&
                          post['type'] == 'event' &&
                          post['eventStartsAt'] is String)
                        const PopupMenuItem(
                          value: 'edit-event',
                          child: Text('Edit event'),
                        ),
                      if (isMine &&
                          post['type'] == 'event' &&
                          post['eventStartsAt'] is String &&
                          post['eventStatus'] != 'cancelled')
                        const PopupMenuItem(
                          value: 'cancel-event',
                          child: Text('Cancel event'),
                        ),
                    ],
                  ),
              ],
            ),
            const SizedBox(height: 14),
            Wrap(
              spacing: 6,
              runSpacing: 6,
              children: [
                _Tag(post['category'] as String),
                if (post['status'] != 'discussion')
                  _Tag(
                    _capitalize(post['status'] as String),
                    color: post['status'] == 'resolved'
                        ? const Color(0xFFE6F4E9)
                        : const Color(0xFFF0F2F0),
                  ),
                if (post['visibility'] == 'private' ||
                    post['sensitive'] == true)
                  const _Tag('Private', color: Color(0xFFF0F2F0)),
                if (post['urgent'] == true)
                  const _Tag('Urgent', color: Color(0xFFFFE9E6)),
                if (post['hotScore'] is num)
                  _Tag(
                    'Hot score ${(post['hotScore'] as num).toStringAsFixed(1)}'
                    ' · ${post['affectedUsers'] ?? 1} affected'
                    '${post['categoryTrendWeeklyChange'] is num ? ' · ${((post['categoryTrendWeeklyChange'] as num) > 0 ? '+' : '')}${(post['categoryTrendWeeklyChange'] as num).toStringAsFixed(1)}/wk' : ''}',
                    color: const Color(0xFFFFF1D9),
                  ),
                if (groupId != null)
                  InkWell(
                    onTap: onMerged,
                    borderRadius: BorderRadius.circular(16),
                    child: const _Tag(
                      'Merged · view reports',
                      color: Color(0xFFF3EDFA),
                    ),
                  ),
              ],
            ),
            const SizedBox(height: 9),
            Text(
              post['title'] as String,
              style: const TextStyle(
                fontSize: 18,
                height: 1.25,
                letterSpacing: -0.25,
                fontWeight: FontWeight.w800,
                color: Color(0xFF1E3027),
              ),
            ),
            const SizedBox(height: 7),
            Text(
              post['body'] as String,
              style: const TextStyle(
                height: 1.5,
                color: Color(0xFF47574E),
                fontSize: 14,
              ),
            ),
            if (post['type'] == 'event' && post['eventVenue'] is String) ...[
              const SizedBox(height: 10),
              Row(
                children: [
                  const Icon(Icons.place_outlined, size: 17, color: _green),
                  const SizedBox(width: 5),
                  Expanded(child: Text(post['eventVenue'] as String)),
                ],
              ),
              if (post['eventStartsAt'] is String)
                Padding(
                  padding: const EdgeInsets.only(top: 4),
                  child: Text(
                    '${_formatEventDate(post['eventStartsAt'] as String)}'
                    ' · ${post['eventCategory'] ?? 'Event'}'
                    '${post['eventStatus'] == 'cancelled' ? ' · CANCELLED' : ''}'
                    '${post['eventStatus'] == 'rescheduled' ? ' · RESCHEDULED' : ''}',
                    style: const TextStyle(
                      color: _muted,
                      fontSize: 12,
                      fontWeight: FontWeight.w600,
                    ),
                  ),
                ),
              if (currentAccount['role'] == 'student') ...[
                const SizedBox(height: 6),
                Wrap(
                  spacing: 8,
                  children: [
                    OutlinedButton.icon(
                      onPressed: onEventFollow,
                      icon: Icon(
                        post['eventFollowed'] == true
                            ? Icons.notifications_active_outlined
                            : Icons.notifications_none_outlined,
                      ),
                      label: Text(
                        post['eventFollowed'] == true
                            ? 'Following updates'
                            : 'Follow updates',
                      ),
                    ),
                    PopupMenuButton<String>(
                      enabled: post['eventStatus'] != 'cancelled',
                      onSelected: (response) =>
                          onEventRsvp(response == 'remove' ? null : response),
                      itemBuilder: (_) => [
                        const PopupMenuItem(
                          value: 'interested',
                          child: Text('Interested'),
                        ),
                        const PopupMenuItem(
                          value: 'going',
                          child: Text('Going'),
                        ),
                        if (post['rsvpResponse'] != null)
                          const PopupMenuItem(
                            value: 'remove',
                            child: Text('Remove RSVP'),
                          ),
                      ],
                      child: Padding(
                        padding: const EdgeInsets.all(8),
                        child: Row(
                          mainAxisSize: MainAxisSize.min,
                          children: [
                            const Icon(
                              Icons.event_available_outlined,
                              size: 18,
                            ),
                            const SizedBox(width: 6),
                            Text(
                              '${post['rsvpResponse'] ?? 'RSVP'}'
                              ' · ${post['attendeeCount'] ?? 0}',
                            ),
                          ],
                        ),
                      ),
                    ),
                  ],
                ),
              ],
            ],
            if (mediaIds.isNotEmpty) ...[
              const SizedBox(height: 10),
              SizedBox(
                height: 230,
                child: ListView.separated(
                  scrollDirection: Axis.horizontal,
                  itemCount: mediaIds.length,
                  separatorBuilder: (_, _) => const SizedBox(width: 8),
                  itemBuilder: (context, index) => CampusMedia(
                    key: ValueKey(mediaIds[index]),
                    api: api,
                    mediaId: mediaIds[index],
                    contentType: index < mediaTypes.length
                        ? mediaTypes[index]
                        : '',
                  ),
                ),
              ),
            ],
            const Divider(height: 24),
            Row(
              children: [
                _Action(
                  icon: post['liked'] == true
                      ? Icons.favorite
                      : Icons.favorite_border,
                  label: '${post['likes'] ?? 0}',
                  color: post['liked'] == true ? Colors.redAccent : _muted,
                  onTap: onLike,
                ),
                const SizedBox(width: 14),
                _Action(
                  icon: Icons.repeat_rounded,
                  label: '${post['reshares'] ?? 0}',
                  color: post['reshared'] == true ? _green : _muted,
                  onTap: onReshare,
                ),
                const SizedBox(width: 18),
                _Action(
                  icon: Icons.mode_comment_outlined,
                  label: '${post['comments'] ?? 0}',
                  onTap: onComment,
                ),
                if (post['type'] == 'complaint') ...[
                  const SizedBox(width: 18),
                  _Action(
                    icon: Icons.local_fire_department_outlined,
                    label: '${post['severity'] ?? 0}',
                    onTap: onSeverity,
                  ),
                  const SizedBox(width: 12),
                  _Action(
                    icon: Icons.history,
                    label: 'History',
                    onTap: onHistory,
                  ),
                ],
                const Spacer(),
                IconButton(
                  tooltip: post['saved'] == true
                      ? 'Remove from saved posts'
                      : 'Save post',
                  color: post['saved'] == true ? _green : _muted,
                  onPressed: onSave,
                  icon: Icon(
                    post['saved'] == true
                        ? Icons.bookmark
                        : Icons.bookmark_border,
                  ),
                ),
                if (post['type'] == 'complaint' &&
                    post['status'] == 'resolved' &&
                    currentAccount['role'] == 'student' &&
                    post['responsibleAuthorityId'] is String)
                  PopupMenuButton<int>(
                    tooltip: 'Rate resolution',
                    icon: const Icon(Icons.star_outline, color: _muted),
                    onSelected: onRate,
                    itemBuilder: (_) => [
                      for (var score = 1; score <= 5; score++)
                        PopupMenuItem(
                          value: score,
                          child: Text('$score stars'),
                        ),
                    ],
                  ),
                if (canReopen)
                  PopupMenuButton<String>(
                    tooltip: 'Complaint actions',
                    onSelected: (action) {
                      if (action == 'reopen') onReopenComplaint();
                    },
                    itemBuilder: (_) => const [
                      PopupMenuItem(
                        value: 'reopen',
                        child: Text('Reopen complaint'),
                      ),
                    ],
                  ),
              ],
            ),
          ],
        ),
      ),
    );
  }
}

class ComplaintHistorySheet extends StatefulWidget {
  const ComplaintHistorySheet({
    required this.api,
    required this.postId,
    super.key,
  });

  final CampusApiClient api;
  final String postId;

  @override
  State<ComplaintHistorySheet> createState() => _ComplaintHistorySheetState();
}

class _ComplaintHistorySheetState extends State<ComplaintHistorySheet> {
  List<Map<String, dynamic>>? _history;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final history = await widget.api.complaintHistory(widget.postId);
      if (mounted) {
        setState(() {
          _history = history;
          _error = null;
        });
      }
    } on CampusApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    }
  }

  @override
  Widget build(BuildContext context) {
    final history = _history;
    return SafeArea(
      child: Padding(
        padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
        child: SizedBox(
          height: MediaQuery.sizeOf(context).height * 0.65,
          child: _error != null
              ? Center(
                  child: Column(
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      Text(_error!, textAlign: TextAlign.center),
                      TextButton(onPressed: _load, child: const Text('Retry')),
                    ],
                  ),
                )
              : history == null
              ? const Center(child: CircularProgressIndicator())
              : Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      'Complaint history',
                      style: Theme.of(context).textTheme.titleLarge,
                    ),
                    const SizedBox(height: 8),
                    Expanded(
                      child: history.isEmpty
                          ? const Center(
                              child: Text('No recorded actions yet.'),
                            )
                          : ListView(
                              children: [
                                for (final item in history)
                                  ListTile(
                                    contentPadding: EdgeInsets.zero,
                                    leading: const Icon(Icons.history),
                                    title: Text(
                                      _historyTitle(item),
                                      style: const TextStyle(
                                        fontWeight: FontWeight.w700,
                                      ),
                                    ),
                                    subtitle: Text(
                                      [
                                        item['actor'] as String,
                                        if (item['note'] is String)
                                          item['note'] as String,
                                        _formatTime(item['createdAt']),
                                      ].join(' · '),
                                    ),
                                  ),
                              ],
                            ),
                    ),
                  ],
                ),
        ),
      ),
    );
  }

  String _historyTitle(Map<String, dynamic> item) {
    final action = (item['action'] as String).replaceAll('_', ' ');
    final oldValue = item['oldValue'] as String?;
    final newValue = item['newValue'] as String?;
    if (newValue == null) {
      return _capitalize(action);
    }
    if (oldValue == null || oldValue.isEmpty) {
      return '${_capitalize(action)}: $newValue';
    }
    return '${_capitalize(action)}: $oldValue → $newValue';
  }
}

String _formatEventDate(String value) {
  final date = DateTime.parse(value).toLocal();
  final hour = date.hour % 12 == 0 ? 12 : date.hour % 12;
  final minute = date.minute.toString().padLeft(2, '0');
  final period = date.hour < 12 ? 'AM' : 'PM';
  return '${date.year}-${date.month.toString().padLeft(2, '0')}-'
      '${date.day.toString().padLeft(2, '0')} $hour:$minute $period';
}

class EventEditDialog extends StatefulWidget {
  const EventEditDialog({required this.event, super.key});

  final Map<String, dynamic> event;

  @override
  State<EventEditDialog> createState() => _EventEditDialogState();
}

class _EventEditDialogState extends State<EventEditDialog> {
  late final TextEditingController _title = TextEditingController(
    text: widget.event['title'] as String? ?? '',
  );
  late final TextEditingController _body = TextEditingController(
    text: widget.event['body'] as String? ?? '',
  );
  late final TextEditingController _venue = TextEditingController(
    text: widget.event['eventVenue'] as String? ?? '',
  );
  late String _category = widget.event['eventCategory'] as String? ?? 'Other';
  late DateTime _startsAt = DateTime.parse(
    widget.event['eventStartsAt'] as String,
  ).toLocal();
  late DateTime _endsAt = DateTime.parse(widget.event['eventEndsAt'] as String)
      .toLocal();
  String? _error;

  List<String> get _categories => {
    'Academic',
    'Departmental',
    'Society',
    'Sports',
    'Other',
    _category,
  }.toList();

  Future<DateTime?> _pickDateTime(DateTime current) async {
    final date = await showDatePicker(
      context: context,
      initialDate: current,
      firstDate: DateTime.now(),
      lastDate: DateTime.now().add(const Duration(days: 730)),
    );
    if (date == null || !mounted) return null;
    final time = await showTimePicker(
      context: context,
      initialTime: TimeOfDay.fromDateTime(current),
    );
    if (time == null || !mounted) return null;
    return DateTime(date.year, date.month, date.day, time.hour, time.minute);
  }

  @override
  void dispose() {
    _title.dispose();
    _body.dispose();
    _venue.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: const Text('Edit event'),
    content: SingleChildScrollView(
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          TextField(
            controller: _title,
            decoration: const InputDecoration(labelText: 'Title'),
          ),
          const SizedBox(height: 8),
          TextField(
            controller: _body,
            minLines: 2,
            maxLines: 4,
            decoration: const InputDecoration(labelText: 'Description'),
          ),
          const SizedBox(height: 8),
          TextField(
            controller: _venue,
            decoration: const InputDecoration(labelText: 'Venue'),
          ),
          const SizedBox(height: 8),
          DropdownButtonFormField<String>(
            initialValue: _category,
            decoration: const InputDecoration(labelText: 'Category'),
            items: [
              for (final category in _categories)
                DropdownMenuItem(value: category, child: Text(category)),
            ],
            onChanged: (value) {
              if (value != null) setState(() => _category = value);
            },
          ),
          TextButton(
            onPressed: () async {
              final value = await _pickDateTime(_startsAt);
              if (value != null) {
                setState(() {
                  _startsAt = value;
                  if (!_endsAt.isAfter(value)) {
                    _endsAt = value.add(const Duration(hours: 2));
                  }
                });
              }
            },
            child: Text(
              'Starts ${_formatEventDate(_startsAt.toIso8601String())}',
            ),
          ),
          TextButton(
            onPressed: () async {
              final value = await _pickDateTime(_endsAt);
              if (value != null) setState(() => _endsAt = value);
            },
            child: Text('Ends ${_formatEventDate(_endsAt.toIso8601String())}'),
          ),
          if (_error != null)
            Text(
              _error!,
              style: TextStyle(color: Theme.of(context).colorScheme.error),
            ),
        ],
      ),
    ),
    actions: [
      TextButton(
        onPressed: () => Navigator.pop(context),
        child: const Text('Close'),
      ),
      FilledButton(
        onPressed: () {
          if (_title.text.trim().isEmpty ||
              _body.text.trim().isEmpty ||
              _venue.text.trim().isEmpty ||
              !_startsAt.isAfter(DateTime.now()) ||
              !_endsAt.isAfter(_startsAt)) {
            setState(
              () => _error = 'Enter the event details and choose a valid future time range.',
            );
            return;
          }
          Navigator.pop(context, {
            'title': _title.text.trim(),
            'body': _body.text.trim(),
            'venue': _venue.text.trim(),
            'startsAt': _startsAt,
            'endsAt': _endsAt,
            'category': _category,
          });
        },
        child: const Text('Save changes'),
      ),
    ],
  );
}

class CreatePostSheet extends StatefulWidget {
  const CreatePostSheet({
    required this.api,
    required this.account,
    this.societyId,
    this.societyRole,
    this.initialType,
    super.key,
  });

  final CampusApiClient api;
  final Map<String, dynamic> account;
  final String? societyId;
  final String? societyRole;
  final String? initialType;

  @override
  State<CreatePostSheet> createState() => _CreatePostSheetState();
}

class _CreatePostSheetState extends State<CreatePostSheet> {
  final _title = TextEditingController();
  final _body = TextEditingController();
  final _eventVenue = TextEditingController();
  final _eventRegistration = TextEditingController();
  final _eventCapacity = TextEditingController();
  final _eventCost = TextEditingController(text: 'Free');
  final _eventAccessibility = TextEditingController();
  final _picker = ImagePicker();
  String _type = 'question';
  String? _category;
  String _eventCategory = 'Society';
  String _eventLocationMode = 'in_person';
  DateTime _eventStartsAt = DateTime.now().add(const Duration(days: 1));
  DateTime _eventEndsAt = DateTime.now().add(const Duration(days: 1, hours: 2));
  Timer? _recommendationTimer;
  bool _public = false;
  bool _urgent = false;
  bool _sensitive = false;
  bool _busy = false;
  bool _loadingCategories = true;
  List<String> _categories = [];
  final List<XFile> _media = [];
  String? _error;
  String? _quotaLoadError;
  Map<String, dynamic>? _complaintQuota;
  String? _guidanceError;
  Map<String, dynamic>? _recommendation;
  String _priority = 'medium';
  int _recommendationGeneration = 0;

  List<String> get _postTypes {
    final role = widget.account['role'];
    if (widget.societyId != null || role == 'society') {
      return switch (widget.societyRole ?? 'owner') {
        'editor' => ['society_update'],
        'event_manager' => ['event'],
        'viewer' => const [],
        _ => ['society_update', 'event'],
      };
    }
    final types = <String>['question'];
    if (role == 'student' || role == 'admin') types.add('complaint');
    if (role == 'admin' ||
        (role == 'authority' && widget.account['canAnnounce'] == true)) {
      types.add('announcement');
    }
    if (role == 'admin') types.add('event');
    return types;
  }

  @override
  void initState() {
    super.initState();
    _type =
        widget.initialType ??
        (widget.societyId != null || widget.account['role'] == 'society'
            ? 'event'
            : 'question');
    _loadOptions();
  }

  Future<void> _pickEventDateTime({required bool start}) async {
    final current = start ? _eventStartsAt : _eventEndsAt;
    final date = await showDatePicker(
      context: context,
      initialDate: current,
      firstDate: DateTime.now(),
      lastDate: DateTime.now().add(const Duration(days: 730)),
    );
    if (date == null || !mounted) return;
    final time = await showTimePicker(
      context: context,
      initialTime: TimeOfDay.fromDateTime(current),
    );
    if (time == null || !mounted) return;
    final selected = DateTime(
      date.year,
      date.month,
      date.day,
      time.hour,
      time.minute,
    );
    setState(() {
      if (start) {
        _eventStartsAt = selected;
        if (!_eventEndsAt.isAfter(selected)) {
          _eventEndsAt = selected.add(const Duration(hours: 2));
        }
      } else {
        _eventEndsAt = selected;
      }
    });
  }

  void _queueRecommendations() {
    _recommendationTimer?.cancel();
    final generation = ++_recommendationGeneration;
    final title = _title.text.trim();
    final body = _body.text.trim();
    if (_type != 'complaint' || title.length < 3 || body.length < 10) {
      setState(() {
        _recommendation = null;
        _guidanceError = null;
      });
      return;
    }

    _recommendationTimer = Timer(const Duration(milliseconds: 450), () async {
      try {
        final recommendation = await widget.api.complaintRecommendations(
          title: title,
          body: body,
        );
        if (!mounted || generation != _recommendationGeneration) return;
        setState(() {
          _recommendation = recommendation;
          _guidanceError = null;
        });
      } on CampusApiException catch (error) {
        if (!mounted || generation != _recommendationGeneration) return;
        setState(() {
          _recommendation = null;
          _guidanceError = error.message;
        });
      }
    });
  }

  Future<void> _loadOptions() async {
    try {
      final categories = await widget.api.complaintCategories();
      if (!mounted) return;
      setState(() {
        _categories = categories;
        if (_categories.isNotEmpty) _category = _categories.first;
        _loadingCategories = false;
      });
    } on CampusApiException catch (error) {
      if (mounted) {
        setState(() {
          _error = error.message;
          _loadingCategories = false;
        });
      }
      return;
    }

    if (widget.account['role'] == 'student') {
      try {
        final quota = await widget.api.complaintQuota();
        if (mounted) setState(() => _complaintQuota = quota);
      } on CampusApiException catch (error) {
        if (mounted) setState(() => _quotaLoadError = error.message);
      }
    }
  }

  Future<void> _pickMedia() async {
    try {
      final files = await _picker.pickMultipleMedia(limit: 8);
      if (files.isEmpty || !mounted) return;
      setState(() {
        _media
          ..clear()
          ..addAll(files.take(8));
      });
    } on PlatformException catch (error) {
      if (mounted) {
        setState(
          () => _error = error.message ?? 'Could not open the media picker.',
        );
      }
    }
  }

  Future<void> _submit() async {
    if (_title.text.trim().isEmpty || _body.text.trim().isEmpty) {
      setState(() => _error = 'Add a title and description.');
      return;
    }
    if (_type == 'complaint' && (_category == null || _categories.isEmpty)) {
      setState(() => _error = 'Choose a complaint category and try again.');
      return;
    }
    if (_type == 'event' && _eventVenue.text.trim().isEmpty) {
      setState(() => _error = 'Enter the event venue.');
      return;
    }
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final mediaIds = <String>[];
      for (final file in _media) {
        mediaIds.add(await widget.api.uploadMedia(file));
      }
      await widget.api.createPost({
        'type': _type,
        'title': _title.text.trim(),
        'body': _body.text.trim(),
        'category': _type == 'complaint' ? _category : _type,
        'isPublic': _type == 'complaint' && _public,
        'urgent': _type == 'complaint' && _urgent,
        'sensitive': _type == 'complaint' && _sensitive,
        'priority': _type == 'complaint' ? _priority : 'medium',
        'mediaIds': mediaIds,
        if (widget.societyId != null) 'societyId': widget.societyId,
        if (_type == 'event') ...{
          'eventVenue': _eventVenue.text.trim(),
          'eventStartsAt': _eventStartsAt.toUtc().toIso8601String(),
          'eventEndsAt': _eventEndsAt.toUtc().toIso8601String(),
          'eventCategory': _eventCategory,
          'eventTimezoneId': 'Asia/Karachi',
          'eventLocationMode': _eventLocationMode,
          'eventRegistrationUrl': _eventRegistration.text.trim().isEmpty
              ? null
              : _eventRegistration.text.trim(),
          'eventCapacity': int.tryParse(_eventCapacity.text.trim()),
          'eventCostLabel': _eventCost.text.trim().isEmpty
              ? 'Free'
              : _eventCost.text.trim(),
          'eventAccessibilityNotes': _eventAccessibility.text.trim(),
        },
      });
      if (mounted) Navigator.pop(context, true);
    } on CampusApiException catch (error) {
      if (mounted) {
        setState(() {
          _error = error.message;
          _busy = false;
        });
      }
    }
  }

  @override
  void dispose() {
    _recommendationTimer?.cancel();
    _title.dispose();
    _body.dispose();
    _eventVenue.dispose();
    _eventRegistration.dispose();
    _eventCapacity.dispose();
    _eventCost.dispose();
    _eventAccessibility.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final bottom = MediaQuery.viewInsetsOf(context).bottom;
    return Material(
      color: Theme.of(context).colorScheme.surface,
      borderRadius: const BorderRadius.vertical(top: Radius.circular(24)),
      clipBehavior: Clip.antiAlias,
      child: Padding(
        padding: EdgeInsets.fromLTRB(20, 12, 20, 18 + bottom),
        child: SingleChildScrollView(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            mainAxisSize: MainAxisSize.min,
            children: [
              Center(
                child: Container(
                  width: 36,
                  height: 4,
                  decoration: BoxDecoration(
                    color: const Color(0xFFD9DED9),
                    borderRadius: BorderRadius.circular(8),
                  ),
                ),
              ),
              const SizedBox(height: 18),
              Text(
                'Create a post',
                style: Theme.of(context).textTheme.titleLarge,
              ),
              const SizedBox(height: 14),
              SegmentedButton<String>(
                segments: [
                  for (final type in _postTypes)
                    ButtonSegment(value: type, label: Text(_capitalize(type))),
                ],
                selected: {_type},
                onSelectionChanged: (value) {
                  setState(() {
                    _type = value.first;
                    _public = false;
                    _sensitive = false;
                    _urgent = false;
                    _recommendation = null;
                    _guidanceError = null;
                  });
                  _queueRecommendations();
                },
              ),
              const SizedBox(height: 12),
              TextField(
                controller: _title,
                textCapitalization: TextCapitalization.sentences,
                decoration: const InputDecoration(
                  labelText: 'Title',
                  border: OutlineInputBorder(),
                ),
                onChanged: (_) => _queueRecommendations(),
              ),
              const SizedBox(height: 10),
              TextField(
                controller: _body,
                minLines: 3,
                maxLines: 6,
                textCapitalization: TextCapitalization.sentences,
                decoration: const InputDecoration(
                  labelText: 'Description',
                  border: OutlineInputBorder(),
                ),
                onChanged: (_) => _queueRecommendations(),
              ),
              if (_type == 'complaint') ...[
                if (_complaintQuota != null)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 8),
                    child: Text(
                      '${_complaintQuota!['remaining']} of '
                      '${_complaintQuota!['monthlyLimit']} ordinary complaints '
                      'remaining this month.',
                      style: const TextStyle(
                        color: _muted,
                        fontWeight: FontWeight.w600,
                      ),
                    ),
                  )
                else if (_quotaLoadError != null)
                  Padding(
                    padding: const EdgeInsets.only(bottom: 8),
                    child: Text(
                      'Complaint quota unavailable: $_quotaLoadError',
                      style: const TextStyle(color: _muted, fontSize: 12),
                    ),
                  ),
                const SizedBox(height: 12),
                DropdownButtonFormField<String>(
                  key: ValueKey(_category),
                  initialValue: _categories.contains(_category)
                      ? _category
                      : null,
                  decoration: const InputDecoration(
                    labelText: 'Complaint category',
                    border: OutlineInputBorder(),
                  ),
                  items: _categories
                      .map(
                        (category) => DropdownMenuItem(
                          value: category,
                          child: Text(category),
                        ),
                      )
                      .toList(),
                  onChanged: (value) => setState(() => _category = value),
                ),
                const SizedBox(height: 8),
                if (_loadingCategories)
                  const Padding(
                    padding: EdgeInsets.only(top: 8),
                    child: LinearProgressIndicator(),
                  )
                else if (_categories.isEmpty)
                  const Padding(
                    padding: EdgeInsets.only(top: 6),
                    child: Text(
                      'Categories could not be loaded. Close and reopen the form to try again.',
                      style: TextStyle(color: _muted, fontSize: 12),
                    ),
                  ),
                if (_recommendation != null) ...[
                  const SizedBox(height: 8),
                  ComplaintRecommendationCard(
                    recommendation: _recommendation!,
                    onUseSuggestions: () => setState(() {
                      final suggestedCategory =
                          _recommendation!['category'] as String?;
                      if (suggestedCategory != null &&
                          _categories.contains(suggestedCategory)) {
                        _category = suggestedCategory;
                      }
                      final suggestedPriority =
                          _recommendation!['priority'] as String?;
                      if (suggestedPriority != null &&
                          (suggestedPriority == 'low' ||
                              suggestedPriority == 'medium' ||
                              suggestedPriority == 'high')) {
                        _priority = suggestedPriority;
                      }
                    }),
                  ),
                ],
                if (_guidanceError != null)
                  Padding(
                    padding: const EdgeInsets.only(top: 6),
                    child: Text(
                      'Suggestions unavailable: $_guidanceError',
                      style: const TextStyle(color: _muted, fontSize: 12),
                    ),
                  ),
                const SizedBox(height: 8),
                Wrap(
                  spacing: 8,
                  children: [
                    for (final priority in const ['low', 'medium', 'high'])
                      ChoiceChip(
                        label: Text('Priority: ${_capitalize(priority)}'),
                        selected: _priority == priority,
                        onSelected: (_) => setState(() => _priority = priority),
                      ),
                  ],
                ),
                const Padding(
                  padding: EdgeInsets.symmetric(vertical: 4),
                  child: Text(
                    'Choose a category. If no dedicated office route is configured, '
                    'the complaint goes to the admin review queue. '
                    'Private complaints are visible to you and authorized staff; '
                    'public complaints can be seen by campus users.',
                    style: TextStyle(color: _muted, fontSize: 12),
                  ),
                ),
                SwitchListTile(
                  contentPadding: EdgeInsets.zero,
                  title: const Text('Urgent'),
                  subtitle: const Text(
                    'Urgent issues are exempt from the monthly limit. For immediate danger, contact campus security or emergency services; this app is not an emergency dispatch service.',
                  ),
                  value: _urgent,
                  onChanged: (value) => setState(() => _urgent = value),
                ),
                SwitchListTile(
                  contentPadding: EdgeInsets.zero,
                  title: const Text('Sensitive complaint'),
                  subtitle: const Text(
                    'Always private; visible only to you and staff with sensitive-case access.',
                  ),
                  value: _sensitive,
                  onChanged: (value) => setState(() {
                    _sensitive = value;
                    if (value) _public = false;
                  }),
                ),
                SwitchListTile(
                  contentPadding: EdgeInsets.zero,
                  title: const Text('Show publicly on the feed'),
                  subtitle: const Text(
                    'Off by default. Your registration number is never shown.',
                  ),
                  value: _public,
                  onChanged: _sensitive
                      ? null
                      : (value) => setState(() => _public = value),
                ),
              ],
              if (_type == 'event') ...[
                const SizedBox(height: 12),
                TextField(
                  controller: _eventVenue,
                  textCapitalization: TextCapitalization.words,
                  decoration: const InputDecoration(
                    labelText: 'Venue',
                    border: OutlineInputBorder(),
                  ),
                ),
                const SizedBox(height: 10),
                DropdownButtonFormField<String>(
                  initialValue: _eventCategory,
                  decoration: const InputDecoration(
                    labelText: 'Event category',
                    border: OutlineInputBorder(),
                  ),
                  items: const [
                    DropdownMenuItem(
                      value: 'Academic',
                      child: Text('Academic'),
                    ),
                    DropdownMenuItem(
                      value: 'Departmental',
                      child: Text('Departmental'),
                    ),
                    DropdownMenuItem(value: 'Society', child: Text('Society')),
                    DropdownMenuItem(value: 'Sports', child: Text('Sports')),
                    DropdownMenuItem(value: 'Other', child: Text('Other')),
                  ],
                  onChanged: (value) {
                    if (value != null) setState(() => _eventCategory = value);
                  },
                ),
                const SizedBox(height: 8),
                OutlinedButton.icon(
                  onPressed: _busy
                      ? null
                      : () => _pickEventDateTime(start: true),
                  icon: const Icon(Icons.calendar_today_outlined),
                  label: Text(
                    'Starts ${_eventStartsAt.toLocal()}'.substring(0, 23),
                  ),
                ),
                OutlinedButton.icon(
                  onPressed: _busy
                      ? null
                      : () => _pickEventDateTime(start: false),
                  icon: const Icon(Icons.event_available_outlined),
                  label: Text(
                    'Ends ${_eventEndsAt.toLocal()}'.substring(0, 21),
                  ),
                ),
                const SizedBox(height: 8),
                DropdownButtonFormField<String>(
                  initialValue: _eventLocationMode,
                  decoration: const InputDecoration(labelText: 'Event format'),
                  items: const [
                    DropdownMenuItem(
                      value: 'in_person',
                      child: Text('In person'),
                    ),
                    DropdownMenuItem(value: 'online', child: Text('Online')),
                    DropdownMenuItem(value: 'hybrid', child: Text('Hybrid')),
                  ],
                  onChanged: (value) {
                    if (value != null) {
                      setState(() => _eventLocationMode = value);
                    }
                  },
                ),
                const SizedBox(height: 8),
                TextField(
                  controller: _eventRegistration,
                  keyboardType: TextInputType.url,
                  decoration: const InputDecoration(
                    labelText: 'Registration link (optional)',
                    border: OutlineInputBorder(),
                  ),
                ),
                const SizedBox(height: 8),
                Row(
                  children: [
                    Expanded(
                      child: TextField(
                        controller: _eventCapacity,
                        keyboardType: TextInputType.number,
                        decoration: const InputDecoration(
                          labelText: 'Capacity (optional)',
                          border: OutlineInputBorder(),
                        ),
                      ),
                    ),
                    const SizedBox(width: 8),
                    Expanded(
                      child: TextField(
                        controller: _eventCost,
                        decoration: const InputDecoration(
                          labelText: 'Cost',
                          border: OutlineInputBorder(),
                        ),
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 8),
                TextField(
                  controller: _eventAccessibility,
                  maxLines: 2,
                  decoration: const InputDecoration(
                    labelText: 'Accessibility information (optional)',
                    border: OutlineInputBorder(),
                  ),
                ),
              ],
              const SizedBox(height: 10),
              Wrap(
                spacing: 8,
                runSpacing: 6,
                crossAxisAlignment: WrapCrossAlignment.center,
                children: [
                  OutlinedButton.icon(
                    onPressed: _busy ? null : _pickMedia,
                    icon: const Icon(Icons.perm_media_outlined),
                    label: const Text('Photos / videos'),
                  ),
                  Text(
                    '${_media.length}/8 selected',
                    style: const TextStyle(color: _muted),
                  ),
                  for (final file in _media)
                    Chip(
                      label: Text(file.name, overflow: TextOverflow.ellipsis),
                      onDeleted: _busy
                          ? null
                          : () => setState(() => _media.remove(file)),
                    ),
                ],
              ),
              if (_error != null) ...[
                const SizedBox(height: 8),
                Text(
                  _error!,
                  style: TextStyle(color: Theme.of(context).colorScheme.error),
                ),
              ],
              const SizedBox(height: 14),
              SizedBox(
                width: double.infinity,
                child: FilledButton.icon(
                  onPressed: _busy ? null : _submit,
                  icon: _busy
                      ? const SizedBox(
                          width: 18,
                          height: 18,
                          child: CircularProgressIndicator(strokeWidth: 2),
                        )
                      : const Icon(Icons.send_rounded),
                  label: Text(_busy ? 'Publishing…' : 'Publish'),
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}

class CampusMedia extends StatefulWidget {
  const CampusMedia({
    required this.api,
    required this.mediaId,
    required this.contentType,
    super.key,
  });

  final CampusApiClient api;
  final String mediaId;
  final String contentType;

  @override
  State<CampusMedia> createState() => _CampusMediaState();
}

class _CampusMediaState extends State<CampusMedia> {
  VideoPlayerController? _controller;
  bool _failed = false;

  @override
  void initState() {
    super.initState();
    _initVideo();
  }

  @override
  void didUpdateWidget(covariant CampusMedia oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (oldWidget.mediaId != widget.mediaId ||
        oldWidget.contentType != widget.contentType) {
      _controller?.dispose();
      _controller = null;
      _failed = false;
      _initVideo();
    }
  }

  void _initVideo() {
    if (widget.contentType.startsWith('video/')) {
      _controller =
          VideoPlayerController.networkUrl(
              widget.api.mediaUri(widget.mediaId),
              httpHeaders: widget.api.mediaHeaders(),
            )
            ..initialize()
                .then((_) {
                  if (mounted) setState(() {});
                })
                .catchError((Object error) {
                  if (mounted) setState(() => _failed = true);
                });
    }
  }

  @override
  void dispose() {
    _controller?.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    if (_failed) {
      return const SizedBox(
        width: 260,
        child: Center(child: Text('Media could not be loaded.')),
      );
    }
    final controller = _controller;
    if (controller != null) {
      if (!controller.value.isInitialized) {
        return const SizedBox(
          width: 260,
          child: Center(child: CircularProgressIndicator()),
        );
      }
      return SizedBox(
        width: 300,
        height: 220,
        child: ClipRRect(
          borderRadius: BorderRadius.circular(12),
          child: Stack(
            alignment: Alignment.center,
            children: [
              AspectRatio(
                aspectRatio: controller.value.aspectRatio,
                child: VideoPlayer(controller),
              ),
              IconButton.filled(
                onPressed: () => setState(() {
                  controller.value.isPlaying
                      ? controller.pause()
                      : controller.play();
                }),
                icon: Icon(
                  controller.value.isPlaying ? Icons.pause : Icons.play_arrow,
                ),
              ),
            ],
          ),
        ),
      );
    }
    return ClipRRect(
      borderRadius: BorderRadius.circular(12),
      child: CachedNetworkImage(
        imageUrl: widget.api
            .mediaUri(widget.mediaId, thumbnail: true)
            .toString(),
        cacheKey: widget.api.mediaCacheKey(widget.mediaId, thumbnail: true),
        httpHeaders: widget.api.mediaHeaders(),
        width: 260,
        height: 220,
        fit: BoxFit.cover,
        placeholder: (_, _) => const SizedBox(
          width: 260,
          height: 220,
          child: Center(child: CircularProgressIndicator(strokeWidth: 2)),
        ),
        errorWidget: (_, _, _) => const SizedBox(
          width: 260,
          height: 220,
          child: Center(
            child: Column(
              mainAxisSize: MainAxisSize.min,
              children: [
                Icon(Icons.broken_image_outlined, size: 32, color: Colors.grey),
                SizedBox(height: 6),
                Text('Image could not be loaded.', textAlign: TextAlign.center),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

class _SectionTitle extends StatelessWidget {
  const _SectionTitle({required this.title, required this.icon});
  final String title;
  final IconData icon;

  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.fromLTRB(18, 18, 16, 9),
    child: Row(
      children: [
        Container(
          width: 30,
          height: 30,
          decoration: BoxDecoration(
            color: const Color(0xFFE5F0E7),
            borderRadius: BorderRadius.circular(10),
          ),
          child: Icon(icon, size: 17, color: _green),
        ),
        const SizedBox(width: 10),
        Text(
          title,
          style: const TextStyle(
            color: Color(0xFF263B30),
            fontSize: 16,
            letterSpacing: -0.2,
            fontWeight: FontWeight.w800,
          ),
        ),
      ],
    ),
  );
}

class _EmptyNotice extends StatelessWidget {
  const _EmptyNotice({required this.message});
  final String message;

  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.all(28),
    child: Center(child: Text(message, textAlign: TextAlign.center)),
  );
}

class _Tag extends StatelessWidget {
  const _Tag(this.label, {this.color = const Color(0xFFEAF4ED)});
  final String label;
  final Color color;

  @override
  Widget build(BuildContext context) => Container(
    padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 6),
    decoration: BoxDecoration(
      color: color,
      borderRadius: BorderRadius.circular(10),
    ),
    child: Text(
      label,
      style: const TextStyle(
        fontSize: 10,
        letterSpacing: 0.1,
        fontWeight: FontWeight.w700,
      ),
    ),
  );
}

class _Action extends StatelessWidget {
  const _Action({
    required this.icon,
    required this.label,
    required this.onTap,
    this.color = _muted,
  });
  final IconData icon;
  final String label;
  final VoidCallback onTap;
  final Color color;

  @override
  Widget build(BuildContext context) => Material(
    color: color == Colors.redAccent
        ? const Color(0xFFFFF0F1)
        : const Color(0xFFF3F6F3),
    borderRadius: BorderRadius.circular(13),
    child: InkWell(
      onTap: onTap,
      borderRadius: BorderRadius.circular(13),
      child: Padding(
        padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 8),
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: [
            Icon(icon, size: 17, color: color),
            const SizedBox(width: 5),
            Text(
              label,
              style: TextStyle(
                color: color == _muted ? const Color(0xFF405047) : color,
                fontSize: 12,
                fontWeight: FontWeight.w700,
              ),
            ),
          ],
        ),
      ),
    ),
  );
}

class ComplaintRecommendationCard extends StatelessWidget {
  const ComplaintRecommendationCard({
    required this.recommendation,
    required this.onUseSuggestions,
    super.key,
  });

  final Map<String, dynamic> recommendation;
  final VoidCallback onUseSuggestions;

  @override
  Widget build(BuildContext context) {
    final category = recommendation['category']?.toString() ?? 'Other';
    final confidence =
        ((recommendation['categoryConfidence'] as num?) ?? 0) * 100;
    final priority = recommendation['priority']?.toString() ?? 'medium';
    final priorityLabel = _capitalize(priority);
    final source = recommendation['categorySource']?.toString();
    final modelVersion = recommendation['categoryModelVersion']?.toString();
    final sourceLabel = source == 'tfidf-logistic-regression'
        ? 'Source: ML suggestion${modelVersion == null ? '' : ' ($modelVersion)'}'
        : 'Source: Keyword fallback';
    final evidence =
        (recommendation['categoryEvidence'] as List<dynamic>?) ?? const [];
    final similarList =
        (recommendation['similarComplaints'] as List<dynamic>?) ?? const [];

    return Card(
      color: const Color(0xFFF1F6F0),
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              'Suggested category: $category'
              ' · ${confidence.round()}% confidence'
              ' · priority: $priorityLabel',
              style: const TextStyle(fontWeight: FontWeight.w700),
            ),
            const SizedBox(height: 2),
            Text(
              sourceLabel,
              style: const TextStyle(fontSize: 11, color: _muted),
            ),
            const SizedBox(height: 4),
            Text(
              '${recommendation['categoryReason'] ?? ''} '
              '${recommendation['priorityReason'] ?? ''}'
                  .trim(),
              style: const TextStyle(fontSize: 12, color: _muted),
            ),
            if (evidence.isNotEmpty)
              Padding(
                padding: const EdgeInsets.only(top: 4),
                child: Text(
                  'Model clues: ${evidence.join(', ')}',
                  style: const TextStyle(fontSize: 12, color: _muted),
                ),
              ),
            for (final similar in similarList)
              if (similar is Map)
                Padding(
                  padding: const EdgeInsets.only(top: 5),
                  child: Text(
                    'Possible related report (${((similar['similarity'] as num?) ?? 0).toStringAsFixed(2)}): '
                    '${similar['title'] ?? ''}'
                    '${((similar['matchedTerms'] as List<dynamic>?)?.isNotEmpty == true) ? ' [matched: ${(similar['matchedTerms'] as List<dynamic>).join(', ')}]' : ''}',
                    maxLines: 2,
                    overflow: TextOverflow.ellipsis,
                    style: const TextStyle(fontSize: 12),
                  ),
                ),
            Align(
              alignment: Alignment.centerRight,
              child: TextButton(
                onPressed: onUseSuggestions,
                child: const Text('Use suggestions'),
              ),
            ),
          ],
        ),
      ),
    );
  }
}

String _capitalize(String value) =>
    value.isEmpty ? value : '${value[0].toUpperCase()}${value.substring(1)}';

String _formatTime(dynamic value) {
  final createdAt = DateTime.tryParse(value?.toString() ?? '');
  if (createdAt == null) return '';
  final difference = DateTime.now().toUtc().difference(createdAt.toUtc());
  if (difference.inMinutes < 1) return 'just now';
  if (difference.inHours < 1) return '${difference.inMinutes}m ago';
  if (difference.inDays < 1) return '${difference.inHours}h ago';
  return '${difference.inDays}d ago';
}
