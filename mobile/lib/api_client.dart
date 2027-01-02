import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:crypto/crypto.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:http/http.dart' as http;
import 'package:image_picker/image_picker.dart';

class CampusApiException implements Exception {
  const CampusApiException(this.message, {this.statusCode});

  final String message;
  final int? statusCode;

  @override
  String toString() => message;
}

class CampusPostPage {
  const CampusPostPage({required this.posts, this.nextCursor});

  final List<Map<String, dynamic>> posts;
  final String? nextCursor;
}

abstract interface class CampusTokenStorage {
  Future<String?> read(String key);
  Future<void> write(String key, String value);
  Future<void> delete(String key);
}

class SecureCampusTokenStorage implements CampusTokenStorage {
  SecureCampusTokenStorage([FlutterSecureStorage? storage])
    : _storage = storage ?? const FlutterSecureStorage();

  final FlutterSecureStorage _storage;

  @override
  Future<String?> read(String key) => _storage.read(key: key);

  @override
  Future<void> write(String key, String value) =>
      _storage.write(key: key, value: value);

  @override
  Future<void> delete(String key) => _storage.delete(key: key);
}

class CampusApiClient {
  CampusApiClient({
    http.Client? client,
    Uri? baseUri,
    CampusTokenStorage? tokenStorage,
    this.requestTimeout = const Duration(seconds: 25),
  }) : _client = client ?? http.Client(),
       _tokenStorage = tokenStorage ?? SecureCampusTokenStorage(),
       baseUri = baseUri ?? _defaultBaseUri() {
    if (kReleaseMode && this.baseUri.scheme != 'https') {
      throw ArgumentError.value(
        this.baseUri,
        'baseUri',
        'Release builds require an HTTPS API URL.',
      );
    }
  }

  final http.Client _client;
  final CampusTokenStorage _tokenStorage;
  final Uri baseUri;
  final Duration requestTimeout;
  String? token;
  String? refreshToken;
  Future<bool>? _refreshInProgress;

  static const _uploadTimeout = Duration(minutes: 2);
  static const _accessTokenKey = 'campussync.accessToken';
  static const _refreshTokenKey = 'campussync.refreshToken';

  Future<void> restoreTokens() async {
    token = await _tokenStorage.read(_accessTokenKey);
    refreshToken = await _tokenStorage.read(_refreshTokenKey);
  }

  Future<void> storeTokens({
    required String accessToken,
    String? newRefreshToken,
  }) async {
    token = accessToken;
    refreshToken = newRefreshToken;
    await _tokenStorage.write(_accessTokenKey, accessToken);
    if (newRefreshToken == null || newRefreshToken.isEmpty) {
      await _tokenStorage.delete(_refreshTokenKey);
    } else {
      await _tokenStorage.write(_refreshTokenKey, newRefreshToken);
    }
  }

  Future<void> clearTokens() async {
    token = null;
    refreshToken = null;
    await _tokenStorage.delete(_accessTokenKey);
    await _tokenStorage.delete(_refreshTokenKey);
  }

  static Uri _defaultBaseUri() {
    const configured = String.fromEnvironment('CAMPUSSYNC_API_URL');
    if (configured.isNotEmpty) return Uri.parse(configured);
    return Uri.parse(
      Platform.isAndroid ? 'http://10.0.2.2:5076' : 'http://localhost:5076',
    );
  }

  Future<Map<String, dynamic>> requestRegistrationCode(String email) =>
      _mapRequest(
        'POST',
        '/api/v1/auth/register/request-code',
        body: {'email': email},
      );

  Future<Map<String, dynamic>> verifyRegistration(Map<String, dynamic> body) =>
      _mapRequest('POST', '/api/v1/auth/register/verify', body: body);

  Future<Map<String, dynamic>> loginWithPassword(
    String email,
    String password,
  ) => _mapRequest(
    'POST',
    '/api/v1/auth/login',
    body: {'email': email, 'password': password},
  );

  Future<Map<String, dynamic>> requestPasswordReset(String email) =>
      _mapRequest(
        'POST',
        '/api/v1/auth/password-reset/request',
        body: {'email': email},
      );

  Future<Map<String, dynamic>> verifyPasswordReset({
    required String email,
    required String code,
    required String newPassword,
  }) => _mapRequest(
    'POST',
    '/api/v1/auth/password-reset/verify',
    body: {'email': email, 'code': code, 'newPassword': newPassword},
  );

  Future<Map<String, dynamic>> me() => _mapRequest('GET', '/api/v1/me');

  Future<void> logout() async {
    try {
      await _request(
        'POST',
        '/api/v1/auth/logout',
        body: {'refreshToken': refreshToken},
      );
    } finally {
      await clearTokens();
    }
  }

  Future<List<Map<String, dynamic>>> posts({
    String? type,
    String? category,
    String? query,
    String? status,
    bool followingOnly = false,
    String? authorId,
    bool savedOnly = false,
    int limit = 50,
    int offset = 0,
  }) async {
    final params = <String, String>{};
    if (type != null) params['type'] = type;
    if (category != null) params['category'] = category;
    if (query != null && query.isNotEmpty) params['q'] = query;
    if (status != null) params['status'] = status;
    if (followingOnly) params['followingOnly'] = 'true';
    if (authorId != null) params['authorId'] = authorId;
    if (savedOnly) params['savedOnly'] = 'true';
    params['limit'] = limit.clamp(1, 100).toString();
    params['offset'] = offset.clamp(0, 100000).toString();
    final response = await _request('GET', '/api/v1/posts', query: params);
    return _list(response);
  }

  Future<CampusPostPage> postsPage({
    String? type,
    String? category,
    String? query,
    String? status,
    bool followingOnly = false,
    String? authorId,
    bool savedOnly = false,
    String? cursor,
    String? eventVenue,
    String? eventDepartment,
    DateTime? eventFrom,
    DateTime? eventTo,
    int limit = 30,
  }) async {
    final params = <String, String>{
      'cursorMode': 'true',
      'limit': limit.clamp(1, 100).toString(),
    };
    if (type != null) params['type'] = type;
    if (category != null) params['category'] = category;
    if (query != null && query.isNotEmpty) params['q'] = query;
    if (status != null) params['status'] = status;
    if (followingOnly) params['followingOnly'] = 'true';
    if (authorId != null) params['authorId'] = authorId;
    if (savedOnly) params['savedOnly'] = 'true';
    if (cursor != null) params['cursor'] = cursor;
    if (eventVenue != null && eventVenue.isNotEmpty) {
      params['eventVenue'] = eventVenue;
    }
    if (eventDepartment != null && eventDepartment.isNotEmpty) {
      params['eventDepartment'] = eventDepartment;
    }
    if (eventFrom != null) {
      params['eventFrom'] = eventFrom.toUtc().toIso8601String();
    }
    if (eventTo != null) params['eventTo'] = eventTo.toUtc().toIso8601String();
    final response = await _request('GET', '/api/v1/posts', query: params);
    if (response is! Map<String, dynamic>) {
      throw const CampusApiException(
        'The CampusSync API returned an invalid feed page.',
      );
    }
    return CampusPostPage(
      posts: _list(response['posts']),
      nextCursor: response['nextCursor'] as String?,
    );
  }

  Future<List<Map<String, dynamic>>> savedPosts() => posts(savedOnly: true);

  Future<List<Map<String, dynamic>>> accountPosts(String accountId) =>
      posts(authorId: accountId);

  Future<void> setPostSaved(String postId, {required bool value}) async =>
      _request(value ? 'PUT' : 'DELETE', '/api/v1/posts/$postId/saved');

  Future<void> setPostReshared(String postId, {required bool value}) async =>
      _request(value ? 'POST' : 'DELETE', '/api/v1/posts/$postId/reshares');

  Future<void> trackPostViews(List<String> postIds) async {
    if (postIds.isEmpty) return;
    await _request('POST', '/api/v1/posts/views', body: {'postIds': postIds});
  }

  Future<Map<String, dynamic>> createPost(Map<String, dynamic> body) =>
      _mapRequest('POST', '/api/v1/posts', body: body);

  Future<Map<String, dynamic>> complaintRecommendations({
    required String title,
    required String body,
  }) => _mapRequest(
    'POST',
    '/api/v1/complaints/recommendations',
    body: {'title': title, 'body': body},
  );

  Future<Map<String, dynamic>> complaintQuota() =>
      _mapRequest('GET', '/api/v1/me/complaint-quota');

  Future<void> updateComplaintPriority({
    required String postId,
    required String priority,
  }) async => _request(
    'PUT',
    '/api/v1/authority/complaints/$postId/priority',
    body: {'priority': priority},
  );

  Future<void> updateComplaintCategory({
    required String postId,
    required String category,
  }) async => _request(
    'PUT',
    '/api/v1/authority/complaints/$postId/category',
    body: {'category': category},
  );

  Future<void> setEventRsvp(String postId, {required String? response}) async {
    if (response == null) {
      await _request('DELETE', '/api/v1/events/$postId/rsvp');
    } else {
      await _request(
        'PUT',
        '/api/v1/events/$postId/rsvp',
        body: {'response': response},
      );
    }
  }

  Future<void> setEventFollow(
    String postId, {
    required bool value,
    bool remindersEnabled = true,
  }) async {
    if (!value) {
      await _request('DELETE', '/api/v1/events/$postId/follow');
    } else {
      await _request(
        'PUT',
        '/api/v1/events/$postId/follow',
        body: {'notifyChanges': true, 'remindersEnabled': remindersEnabled},
      );
    }
  }

  Future<void> updateEvent({
    required String postId,
    required String title,
    required String body,
    required String venue,
    required DateTime startsAt,
    required DateTime endsAt,
    required String category,
    String? timezoneId,
    String? locationMode,
    String? registrationUrl,
    int? capacity,
    String? costLabel,
    String? accessibilityNotes,
    String? changeNote,
  }) async => _request(
    'PUT',
    '/api/v1/events/$postId',
    body: {
      'title': title,
      'body': body,
      'venue': venue,
      'startsAt': startsAt.toUtc().toIso8601String(),
      'endsAt': endsAt.toUtc().toIso8601String(),
      'category': category,
      'timezoneId': timezoneId,
      'locationMode': locationMode,
      'registrationUrl': registrationUrl,
      'capacity': capacity,
      'costLabel': costLabel,
      'accessibilityNotes': accessibilityNotes,
      'changeNote': changeNote,
    },
  );

  Future<void> cancelEvent(String postId, {required String reason}) async =>
      _request(
        'POST',
        '/api/v1/events/$postId/cancel',
        body: {'reason': reason},
      );

  Future<List<Map<String, dynamic>>> eventRevisions(String postId) async =>
      _list(await _request('GET', '/api/v1/events/$postId/revisions'));

  Future<List<Map<String, dynamic>>> mySocieties() async =>
      _list(await _request('GET', '/api/v1/me/societies'));

  Future<List<Map<String, dynamic>>> societyDashboard(String societyId) async =>
      _list(await _request('GET', '/api/v1/societies/$societyId/dashboard'));

  Future<void> updateSocietyProfile({
    required String societyId,
    required String displayName,
    required String bio,
    required String slug,
    required String societyType,
    required String description,
    String? websiteUrl,
    String? contactEmail,
  }) async => _request(
    'PUT',
    '/api/v1/societies/$societyId/profile',
    body: {
      'displayName': displayName,
      'bio': bio,
      'slug': slug,
      'societyType': societyType,
      'description': description,
      'websiteUrl': websiteUrl,
      'contactEmail': contactEmail,
    },
  );

  Future<List<Map<String, dynamic>>> societyMembers(String societyId) async =>
      _list(await _request('GET', '/api/v1/societies/$societyId/members'));

  Future<void> setSocietyMember({
    required String societyId,
    required String memberAccountId,
    required String memberRole,
  }) async => _request(
    'PUT',
    '/api/v1/societies/$societyId/members',
    body: {'memberAccountId': memberAccountId, 'memberRole': memberRole},
  );

  Future<void> removeSocietyMember(String societyId, String memberId) async =>
      _request('DELETE', '/api/v1/societies/$societyId/members/$memberId');

  Future<List<Map<String, dynamic>>> adminSocieties() async =>
      _list(await _request('GET', '/api/v1/admin/societies'));

  Future<void> updateSocietySettings({
    required String societyId,
    required String status,
    required bool canPublishWithoutReview,
  }) async => _request(
    'PUT',
    '/api/v1/admin/societies/$societyId/settings',
    body: {
      'status': status,
      'canPublishWithoutReview': canPublishWithoutReview,
    },
  );

  Future<void> deletePost(String postId) async =>
      _request('DELETE', '/api/v1/posts/$postId');

  Future<void> reportPost(String postId, String reason) async =>
      _request('POST', '/api/v1/posts/$postId/report', body: {'body': reason});

  Future<void> reportComment(String commentId, String reason) async => _request(
    'POST',
    '/api/v1/comments/$commentId/report',
    body: {'body': reason},
  );

  Future<bool> toggleInteraction(String postId, String kind) async {
    final response = await _mapRequest(
      'PUT',
      '/api/v1/posts/$postId/interactions/$kind',
    );
    return response['active'] as bool;
  }

  Future<List<Map<String, dynamic>>> comments(String postId) async =>
      _list(await _request('GET', '/api/v1/posts/$postId/comments'));

  Future<void> addComment(String postId, String body) async =>
      _request('POST', '/api/v1/posts/$postId/comments', body: {'body': body});

  Future<List<Map<String, dynamic>>> complaintUpdates(String postId) async =>
      _list(await _request('GET', '/api/v1/posts/$postId/updates'));

  Future<List<Map<String, dynamic>>> complaintHistory(String postId) async =>
      _list(await _request('GET', '/api/v1/posts/$postId/history'));

  Future<void> reopenComplaint({
    required String postId,
    required String reason,
  }) async => _request(
    'POST',
    '/api/v1/posts/$postId/reopen',
    body: {'reason': reason},
  );

  Future<List<Map<String, dynamic>>> mergedComplaints(String postId) async =>
      _list(await _request('GET', '/api/v1/posts/$postId/merged'));

  Future<void> follow(String accountId, {required bool value}) async {
    final method = value ? 'POST' : 'DELETE';
    await _request(method, '/api/v1/accounts/$accountId/follow');
  }

  Future<List<Map<String, dynamic>>> searchAccounts(String query) async =>
      _list(
        await _request('GET', '/api/v1/accounts/search', query: {'q': query}),
      );

  Future<Map<String, dynamic>> account(String accountId) =>
      _mapRequest('GET', '/api/v1/accounts/$accountId');

  Future<List<Map<String, dynamic>>> accountConnections(
    String accountId, {
    required bool followers,
  }) async => _list(
    await _request(
      'GET',
      '/api/v1/accounts/$accountId/${followers ? 'followers' : 'following'}',
    ),
  );

  Future<List<Map<String, dynamic>>> accountComplaints(
    String accountId,
  ) async =>
      _list(await _request('GET', '/api/v1/accounts/$accountId/complaints'));

  Future<void> updateProfile({
    required String username,
    required String displayName,
    required String bio,
  }) async => _request(
    'PUT',
    '/api/v1/me',
    body: {'username': username, 'displayName': displayName, 'bio': bio},
  );

  Future<void> setAvatar(String mediaId) async =>
      _request('PUT', '/api/v1/me/avatar', body: {'mediaId': mediaId});

  Future<void> removeAvatar() async => _request('DELETE', '/api/v1/me/avatar');

  Future<void> changePassword({
    required String currentPassword,
    required String newPassword,
  }) async => _request(
    'PUT',
    '/api/v1/me/password',
    body: {
      'currentPassword': currentPassword,
      'newPassword': newPassword,
      'refreshToken': refreshToken,
    },
  );

  Future<List<String>> complaintCategories() async =>
      (await _request('GET', '/api/v1/complaint-categories') as List<dynamic>)
          .cast<String>();

  Future<List<Map<String, dynamic>>> authorities() async =>
      _list(await _request('GET', '/api/v1/authorities'));

  Future<List<Map<String, dynamic>>> hotTopics() async =>
      _list(await _request('GET', '/api/v1/hot-topics'));

  Future<String> uploadMedia(XFile file) async {
    final length = await file.length();
    final modifiedAt = await file.lastModified();
    final digest = await sha256.bind(file.openRead()).first;
    final fingerprint = sha256
        .convert(
          utf8.encode(
            '${file.name}|$length|${modifiedAt.microsecondsSinceEpoch}|$digest',
          ),
        )
        .toString();
    final sessionKey = 'campussync.mediaUpload.$fingerprint';
    var sessionId = await _tokenStorage.read(sessionKey);
    Map<String, dynamic>? session;

    if (sessionId != null) {
      try {
        session = await _mapRequest('GET', '/api/v1/media/uploads/$sessionId');
      } on CampusApiException catch (error) {
        if (error.statusCode != 404 && error.statusCode != 410) rethrow;
        await _tokenStorage.delete(sessionKey);
        sessionId = null;
      }
    }

    if (sessionId == null) {
      session = await _mapRequest(
        'POST',
        '/api/v1/media/uploads',
        body: {
          'fileName': file.name,
          'length': length,
          'sha256': digest.toString(),
        },
      );
      sessionId = session['uploadId'] as String;
      await _tokenStorage.write(sessionKey, sessionId);
    }

    session ??= await _mapRequest('GET', '/api/v1/media/uploads/$sessionId');
    if (session['status'] == 'completed') {
      final mediaId = session['mediaId'];
      if (mediaId is! String) {
        await _tokenStorage.delete(sessionKey);
        throw const CampusApiException(
          'The completed media upload is no longer available. Please upload it again.',
        );
      }
      await _tokenStorage.delete(sessionKey);
      return mediaId;
    }

    var offset = session['offset'] as int;
    final chunkSize = session['chunkSize'] as int;
    while (true) {
      while (offset < length) {
        final end = (offset + chunkSize).clamp(0, length).toInt();
        final bytes = await _readFileRange(file, offset, end);
        try {
          final result = await _sendUploadChunk(
            sessionId: sessionId,
            offset: offset,
            bytes: bytes,
          );
          offset = result['offset'] as int;
        } on CampusApiException catch (error) {
          if (error.statusCode != 409) rethrow;
          session = await _mapRequest(
            'GET',
            '/api/v1/media/uploads/$sessionId',
          );
          final serverOffset = session['offset'] as int;
          if (serverOffset == offset) rethrow;
          offset = serverOffset;
        }
      }

      try {
        final result = await _mapRequest(
          'POST',
          '/api/v1/media/uploads/$sessionId/complete',
        );
        final mediaId = result['id'] as String;
        await _tokenStorage.delete(sessionKey);
        return mediaId;
      } on CampusApiException catch (error) {
        if (error.statusCode == 409) {
          session = await _mapRequest(
            'GET',
            '/api/v1/media/uploads/$sessionId',
          );
          final serverOffset = session['offset'] as int;
          if (serverOffset == offset) rethrow;
          offset = serverOffset;
          continue;
        }
        if (error.statusCode != 400) rethrow;
        await _request('DELETE', '/api/v1/media/uploads/$sessionId');
        await _tokenStorage.delete(sessionKey);
        rethrow;
      }
    }
  }

  Future<List<int>> _readFileRange(XFile file, int start, int end) async {
    final builder = BytesBuilder(copy: false);
    await for (final chunk in file.openRead(start, end)) {
      builder.add(chunk);
    }
    final bytes = builder.takeBytes();
    if (bytes.length != end - start) {
      throw const CampusApiException(
        'The selected file changed while it was being uploaded.',
      );
    }
    return bytes;
  }

  Future<Map<String, dynamic>> _sendUploadChunk({
    required String sessionId,
    required int offset,
    required List<int> bytes,
  }) async {
    Future<http.Response> sendChunk() async {
      final request = http.Request(
        'PUT',
        baseUri.resolve('/api/v1/media/uploads/$sessionId/chunk'),
      );
      request.headers['Accept'] = 'application/json';
      request.headers['Content-Type'] = 'application/octet-stream';
      request.headers['Upload-Offset'] = '$offset';
      request.bodyBytes = bytes;
      final currentToken = token;
      if (currentToken != null) {
        request.headers['Authorization'] = 'Bearer $currentToken';
      }
      _addCookieHeader(request.headers);
      return _sendAndRead(_client.send(request), timeout: _uploadTimeout);
    }

    var response = await sendChunk();
    var data = _decodeResponse(response);
    if (response.statusCode == 401 && refreshToken != null) {
      if (await _refreshTokens()) {
        response = await sendChunk();
        data = _decodeResponse(response);
      } else {
        await clearTokens();
      }
    }
    if (response.statusCode < 200 || response.statusCode >= 300) {
      if (response.statusCode == 401) await clearTokens();
      throw CampusApiException(
        _errorMessage(data, response.reasonPhrase),
        statusCode: response.statusCode,
      );
    }
    if (data is! Map<String, dynamic>) {
      throw const CampusApiException(
        'The CampusSync API returned an invalid upload response.',
      );
    }
    return data;
  }

  Uri mediaUri(String mediaId, {bool thumbnail = false}) {
    final uri = baseUri.resolve('/api/v1/media/$mediaId');
    return thumbnail
        ? uri.replace(queryParameters: {'thumbnail': 'true'})
        : uri;
  }

  String mediaCacheKey(String mediaId, {bool thumbnail = false}) {
    final viewerToken = token;
    final viewerKey = viewerToken == null
        ? 'anonymous'
        : sha256.convert(utf8.encode(viewerToken)).toString();
    final variant = thumbnail ? ':thumbnail' : '';
    return '${baseUri.host}:$viewerKey:$mediaId$variant';
  }

  Map<String, String> mediaHeaders() {
    final currentToken = token;
    if (currentToken == null) return const {};
    final headers = {'Authorization': 'Bearer $currentToken'};
    _addCookieHeader(headers);
    return headers;
  }

  Future<Map<String, dynamic>> authorityNotifications({
    String? cursor,
    int limit = 50,
  }) => _mapRequest(
    'GET',
    '/api/v1/authority/notifications',
    query: _queryFilters({'cursor': cursor, 'limit': '$limit'}),
  );

  Future<void> markAuthorityNotificationRead(String id) async =>
      _request('PUT', '/api/v1/authority/notifications/$id/read');

  Future<Map<String, dynamic>> notifications({
    String? cursor,
    int limit = 50,
  }) => _mapRequest(
    'GET',
    '/api/v1/notifications',
    query: _queryFilters({'cursor': cursor, 'limit': '$limit'}),
  );

  Future<void> markNotificationRead(String id) async =>
      _request('PUT', '/api/v1/notifications/$id/read');

  Future<List<Map<String, dynamic>>> authorityComplaints({
    String? status,
    String? queue,
  }) async => _list(
    await _request(
      'GET',
      '/api/v1/authority/complaints',
      query: _queryFilters({'status': status, 'queue': queue}),
    ),
  );

  Future<void> updateComplaint({
    required String postId,
    String? status,
    required String body,
    bool isInternal = false,
    List<String> mediaIds = const [],
  }) async => _request(
    'POST',
    '/api/v1/authority/complaints/$postId/update',
    body: {
      'status': status,
      'body': body,
      'isInternal': isInternal,
      'mediaIds': mediaIds,
    },
  );

  Future<void> claimTeamComplaint(String postId, {bool claim = true}) async =>
      _request(
        'POST',
        '/api/v1/authority/complaints/$postId/claim',
        body: {'claim': claim},
      );

  Future<void> reassignComplaint({
    required String postId,
    required String authorityId,
    required String reason,
  }) async => _request(
    'POST',
    '/api/v1/authority/complaints/$postId/assign',
    body: {'authorityId': authorityId, 'reason': reason},
  );

  Future<void> rateAuthority({
    required String postId,
    required String authorityId,
    required int score,
  }) async => _request(
    'POST',
    '/api/v1/posts/$postId/rate-authority',
    body: {'authorityId': authorityId, 'score': score},
  );

  Future<List<Map<String, dynamic>>> leaderboard() async =>
      _list(await _request('GET', '/api/v1/authority/leaderboard'));

  Future<List<Map<String, dynamic>>> executiveDashboard() async =>
      _list(await _request('GET', '/api/v1/authority/executive-dashboard'));

  Future<Map<String, dynamic>> complaintTrends() =>
      _mapRequest('GET', '/api/v1/authority/analytics/trends');

  Future<Map<String, dynamic>> adminDashboard() =>
      _mapRequest('GET', '/api/v1/admin/dashboard');

  Future<List<Map<String, dynamic>>> reports({String? status}) async {
    final query = status == null ? null : {'status': status};
    final postReports = _list(
      await _request('GET', '/api/v1/admin/reports', query: query),
    );
    final commentReports = _list(
      await _request('GET', '/api/v1/admin/comment-reports', query: query),
    );
    final reports = [
      for (final report in postReports) {...report, 'reportType': 'post'},
      for (final report in commentReports) report,
    ];
    reports.sort(
      (left, right) =>
          DateTime.parse(right['createdAt'] as String)
              .compareTo(DateTime.parse(left['createdAt'] as String)),
    );
    return reports;
  }

  Future<void> reviewReport({
    required String reportId,
    required String action,
    String? notes,
    int? banDays,
  }) async {
    final body = <String, dynamic>{'action': action, 'notes': notes};
    if (banDays != null) body['banDays'] = banDays;
    await _request(
      'POST',
      '/api/v1/admin/reports/$reportId/review',
      body: body,
    );
  }

  Future<void> reviewCommentReport({
    required String reportId,
    required String action,
    String? notes,
  }) async => _request(
    'POST',
    '/api/v1/admin/comment-reports/$reportId/review',
    body: {'action': action, 'notes': notes},
  );

  Future<List<Map<String, dynamic>>> eventsForReview() async =>
      _list(await _request('GET', '/api/v1/admin/events'));

  Future<void> decideEvent(String postId, String decision) async => _request(
    'POST',
    '/api/v1/admin/events/$postId/decision',
    body: {'decision': decision},
  );

  Future<List<Map<String, dynamic>>> adminAuthorities() async =>
      _list(await _request('GET', '/api/v1/admin/authorities'));

  Future<List<Map<String, dynamic>>> authorityPermissions(
    String accountId,
  ) async => _list(
    await _request('GET', '/api/v1/admin/authorities/$accountId/permissions'),
  );

  Future<void> setAuthorityPermissions(
    String accountId,
    List<Map<String, dynamic>> grants,
  ) async => _request(
    'PUT',
    '/api/v1/admin/authorities/$accountId/permissions',
    body: {'grants': grants},
  );

  Future<Map<String, dynamic>> createAccount(Map<String, dynamic> body) =>
      _mapRequest('POST', '/api/v1/admin/accounts', body: body);

  Future<void> setAuthorityHierarchy({
    required String accountId,
    required int authorityLevel,
    required String? parentAuthorityId,
  }) async => _request(
    'PUT',
    '/api/v1/admin/authorities/$accountId/hierarchy',
    body: {
      'authorityLevel': authorityLevel,
      'parentAuthorityId': parentAuthorityId,
    },
  );

  Future<Map<String, dynamic>> createAuthorityTeam({
    required String displayName,
    required String departmentName,
    required int authorityLevel,
    required String? parentAuthorityId,
    required List<String> memberAccountIds,
  }) => _mapRequest(
    'POST',
    '/api/v1/admin/authority-teams',
    body: {
      'displayName': displayName,
      'departmentName': departmentName,
      'authorityLevel': authorityLevel,
      'parentAuthorityId': parentAuthorityId,
      'memberAccountIds': memberAccountIds,
    },
  );

  Future<List<Map<String, dynamic>>> authorityTeamMembers(
    String teamId,
  ) async => _list(
    await _request('GET', '/api/v1/admin/authority-teams/$teamId/members'),
  );

  Future<void> setAuthorityTeamMembers(
    String teamId,
    List<String> memberIds,
  ) async => _request(
    'PUT',
    '/api/v1/admin/authority-teams/$teamId/members',
    body: {'memberAccountIds': memberIds},
  );

  Future<void> setAnnouncementPermission(String id, bool allowed) async =>
      _request(
        'PUT',
        '/api/v1/admin/accounts/$id/announcements',
        body: {'allowed': allowed},
      );

  Future<void> setLeaderboardPermission(String id, bool allowed) async =>
      _request(
        'PUT',
        '/api/v1/admin/accounts/$id/leaderboard-access',
        body: {'allowed': allowed},
      );

  Future<List<Map<String, dynamic>>> complaintRoutes() async =>
      _list(await _request('GET', '/api/v1/admin/complaint-routes'));

  Future<List<Map<String, dynamic>>> complaintRouteHistory(
    String category,
  ) async => _list(
    await _request(
      'GET',
      '/api/v1/admin/complaint-routes/${Uri.encodeComponent(category)}/history',
    ),
  );

  Future<List<Map<String, dynamic>>> complaintAssignmentHistory(
    String postId,
  ) async => _list(
    await _request('GET', '/api/v1/admin/complaints/$postId/assignments'),
  );

  Future<List<Map<String, dynamic>>> complaintMergeHistory(
    String postId,
  ) async => _list(
    await _request('GET', '/api/v1/admin/complaints/$postId/merge-history'),
  );

  Future<void> setComplaintRoute({
    required String category,
    required String authorityId,
    String? backupAuthorityId,
    required bool isActive,
    required int acknowledgementDays,
    required int responseDays,
    required String reason,
  }) async => _request(
    'PUT',
    '/api/v1/admin/complaint-routes/${Uri.encodeComponent(category)}',
    body: {
      'authorityId': authorityId,
      'backupAuthorityId': backupAuthorityId,
      'isActive': isActive,
      'acknowledgementDays': acknowledgementDays,
      'responseDays': responseDays,
      'reason': reason,
    },
  );

  Future<void> assignComplaint({
    required String postId,
    required String authorityId,
    required String reason,
  }) async => _request(
    'POST',
    '/api/v1/admin/complaints/$postId/assign',
    body: {'authorityId': authorityId, 'reason': reason},
  );

  Future<void> moderateAccount({
    required String accountId,
    required String action,
    int? banDays,
    String? notes,
  }) async => _request(
    'POST',
    '/api/v1/admin/accounts/$accountId/moderation',
    body: {'action': action, 'banDays': banDays, 'notes': notes},
  );

  Future<void> mergeComplaints(
    List<String> postIds, {
    required String reason,
  }) async => _request(
    'POST',
    '/api/v1/complaint-groups/merge',
    body: {'postIds': postIds, 'reason': reason},
  );

  Future<void> unmergeComplaint({
    required String groupId,
    required String postId,
    required String reason,
  }) async => _request(
    'POST',
    '/api/v1/complaint-groups/$groupId/unmerge',
    body: {'postId': postId, 'reason': reason},
  );

  Future<Map<String, dynamic>> monthlyComplaintReport({String? month}) =>
      _mapRequest(
        'GET',
        '/api/v1/admin/complaint-reports/monthly',
        query: month == null ? null : {'month': month},
      );

  Future<dynamic> _request(
    String method,
    String path, {
    Map<String, String>? query,
    Object? body,
  }) async {
    Future<http.Response> sendRequest() async {
      var uri = baseUri.resolve(path);
      if (query != null) uri = uri.replace(queryParameters: query);
      final request = http.Request(method, uri);
      request.headers['Accept'] = 'application/json';
      Object? requestBody = body;
      if ((path == '/api/v1/auth/logout' || path == '/api/v1/me/password') &&
          body is Map<String, dynamic>) {
        requestBody = {...body, 'refreshToken': refreshToken};
      }
      if (requestBody != null) {
        request.headers['Content-Type'] = 'application/json';
        request.body = jsonEncode(requestBody);
      }
      final currentToken = token;
      if (currentToken != null) {
        request.headers['Authorization'] = 'Bearer $currentToken';
      }
      _addCookieHeader(request.headers);
      return _sendAndRead(_client.send(request), timeout: requestTimeout);
    }

    var response = await sendRequest();
    var data = _decodeResponse(response);
    final canRefresh =
        path != '/api/v1/auth/refresh' &&
        (!path.startsWith('/api/v1/auth/') || path == '/api/v1/auth/logout');
    if (response.statusCode == 401 && canRefresh && refreshToken != null) {
      if (await _refreshTokens()) {
        response = await sendRequest();
        data = _decodeResponse(response);
      } else {
        await clearTokens();
      }
    }
    if (response.statusCode < 200 || response.statusCode >= 300) {
      if (response.statusCode == 401) await clearTokens();
      throw CampusApiException(
        _errorMessage(data, response.reasonPhrase),
        statusCode: response.statusCode,
      );
    }
    return data;
  }

  Future<bool> _refreshTokens() async {
    final pendingRefresh = _refreshInProgress;
    if (pendingRefresh != null) return pendingRefresh;
    final attempt = _performTokenRefresh();
    _refreshInProgress = attempt;
    try {
      return await attempt;
    } finally {
      if (identical(_refreshInProgress, attempt)) _refreshInProgress = null;
    }
  }

  Future<bool> _performTokenRefresh() async {
    final currentRefreshToken = refreshToken;
    if (currentRefreshToken == null || currentRefreshToken.isEmpty) {
      return false;
    }
    final request = http.Request(
      'POST',
      baseUri.resolve('/api/v1/auth/refresh'),
    );
    request.headers['Accept'] = 'application/json';
    request.headers['Content-Type'] = 'application/json';
    request.body = jsonEncode({'refreshToken': currentRefreshToken});
    _addCookieHeader(request.headers);
    final response = await _sendAndRead(
      _client.send(request),
      timeout: requestTimeout,
    );
    final data = _decodeResponse(response);
    if (response.statusCode == 401) {
      await clearTokens();
      return false;
    }
    if (response.statusCode < 200 || response.statusCode >= 300) {
      throw CampusApiException(
        _errorMessage(data, response.reasonPhrase),
        statusCode: response.statusCode,
      );
    }
    if (data is! Map<String, dynamic> ||
        data['token'] is! String ||
        data['refreshToken'] is! String) {
      throw const CampusApiException(
        'The CampusSync API returned invalid refreshed credentials.',
      );
    }
    await storeTokens(
      accessToken: data['token'] as String,
      newRefreshToken: data['refreshToken'] as String,
    );
    return true;
  }

  void _addCookieHeader(Map<String, String> headers) {
    if (kIsWeb) return;
    final cookies = <String>[];
    final accessToken = token;
    if (accessToken != null) {
      cookies.add('campussync.access=$accessToken');
    }
    final currentRefreshToken = refreshToken;
    if (currentRefreshToken != null) {
      cookies.add('campussync.refresh=$currentRefreshToken');
    }
    if (cookies.isNotEmpty) headers['Cookie'] = cookies.join('; ');
  }

  Future<http.Response> _sendAndRead(
    Future<http.StreamedResponse> response, {
    required Duration timeout,
  }) async {
    try {
      return await _readResponse(response).timeout(timeout);
    } on TimeoutException {
      throw const CampusApiException(
        'The CampusSync API timed out. Please try again.',
      );
    } on SocketException {
      throw const CampusApiException(
        'Cannot reach the CampusSync API. Check the API address and that the server is running.',
      );
    } on http.ClientException {
      throw const CampusApiException(
        'Cannot reach the CampusSync API. Check the API address and that the server is running.',
      );
    }
  }

  Future<http.Response> _readResponse(
    Future<http.StreamedResponse> pendingResponse,
  ) async {
    final streamedResponse = await pendingResponse;
    return http.Response.fromStream(streamedResponse);
  }

  Future<Map<String, dynamic>> _mapRequest(
    String method,
    String path, {
    Map<String, String>? query,
    Object? body,
  }) async =>
      (await _request(method, path, query: query, body: body))
          as Map<String, dynamic>;

  static dynamic _decodeResponse(http.Response response) {
    if (response.bodyBytes.isEmpty) return null;
    try {
      return jsonDecode(utf8.decode(response.bodyBytes));
    } on FormatException {
      throw CampusApiException(
        'The CampusSync API returned an invalid response.',
        statusCode: response.statusCode,
      );
    }
  }

  static String _errorMessage(dynamic data, String? fallback) {
    if (data is Map<String, dynamic>) {
      for (final key in ['error', 'detail', 'title']) {
        final value = data[key];
        if (value is String && value.isNotEmpty) return value;
      }
    }
    return fallback ?? 'CampusSync request failed.';
  }

  static List<Map<String, dynamic>> _list(dynamic data) =>
      (data as List<dynamic>).cast<Map<String, dynamic>>();

  static Map<String, String>? _queryFilters(Map<String, String?> values) {
    final result = <String, String>{};
    for (final entry in values.entries) {
      final value = entry.value;
      if (value != null) result[entry.key] = value;
    }
    return result.isEmpty ? null : result;
  }
}
