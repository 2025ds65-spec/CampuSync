import 'dart:convert';

import 'package:campus_sync_mobile/authority_pages.dart';
import 'package:campus_sync_mobile/api_client.dart';
import 'package:campus_sync_mobile/main.dart';
import 'package:campus_sync_mobile/profile_pages.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';

class _MemoryTokenStorage implements CampusTokenStorage {
  @override
  Future<String?> read(String key) async => null;

  @override
  Future<void> write(String key, String value) async {}

  @override
  Future<void> delete(String key) async {}
}

CampusApiClient _fakeApi() => CampusApiClient(
  baseUri: Uri.parse('https://campussync.test'),
  tokenStorage: _MemoryTokenStorage(),
  client: MockClient((request) async {
    final path = request.url.path;
    final body = path.endsWith('/notifications')
        ? {'unreadCount': 0, 'notifications': <Object>[], 'nextCursor': null}
        : <Object>[];
    return http.Response(jsonEncode(body), 200);
  }),
);

void _setPhoneViewport(WidgetTester tester) {
  tester.view.physicalSize = const Size(1080, 2400);
  tester.view.devicePixelRatio = 3;
  addTearDown(tester.view.resetPhysicalSize);
  addTearDown(tester.view.resetDevicePixelRatio);
}

void main() {
  testWidgets('authority shell fits a phone width without pixel overflow', (
    tester,
  ) async {
    _setPhoneViewport(tester);
    await tester.pumpWidget(
      MaterialApp(
        home: CampusShell(
          api: _fakeApi(),
          account: {
            'id': '11111111-1111-1111-1111-111111111111',
            'role': 'authority',
            'canViewLeaderboard': true,
            'permissions': [
              {'permissionKey': 'analytics.view_branch', 'scopeType': 'global'},
            ],
          },
          onLogout: () async {},
        ),
      ),
    );
    await tester.pumpAndSettle();

    expect(find.text('Authority dashboard'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

  testWidgets('authority complaint status filters are present on phone width', (
    tester,
  ) async {
    _setPhoneViewport(tester);
    await tester.pumpWidget(
      MaterialApp(
        home: Scaffold(body: AuthorityComplaintsPage(api: _fakeApi())),
      ),
    );
    await tester.pumpAndSettle();

    expect(find.text('All'), findsOneWidget);
    expect(find.text('Posted'), findsOneWidget);
    expect(find.text('Working'), findsOneWidget);
    expect(find.text('Awaiting student'), findsOneWidget);
    expect(find.text('Resolved'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

  testWidgets('student notification page opens without an API or UI error', (
    tester,
  ) async {
    _setPhoneViewport(tester);
    await tester.pumpWidget(
      MaterialApp(
        home: Scaffold(body: UserNotificationsPage(api: _fakeApi())),
      ),
    );
    await tester.pumpAndSettle();

    expect(find.text('0 unread notifications'), findsOneWidget);
    expect(find.text('No notifications yet.'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

  testWidgets('student notification bell opens the notifications page', (
    tester,
  ) async {
    _setPhoneViewport(tester);
    await tester.pumpWidget(
      MaterialApp(
        home: CampusShell(
          api: _fakeApi(),
          account: {
            'id': '11111111-1111-1111-1111-111111111111',
            'role': 'student',
          },
          onLogout: () async {},
        ),
      ),
    );
    await tester.pumpAndSettle();
    await tester.tap(find.byTooltip('Notifications'));
    await tester.pumpAndSettle();

    expect(find.text('No notifications yet.'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

  testWidgets('authority notification page opens without an API or UI error', (
    tester,
  ) async {
    _setPhoneViewport(tester);
    await tester.pumpWidget(
      MaterialApp(
        home: Scaffold(
          body: AuthorityNotificationsPage(
            api: _fakeApi(),
            account: {
              'id': '11111111-1111-1111-1111-111111111111',
              'role': 'authority',
            },
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();

    expect(find.text('0 unread notifications'), findsOneWidget);
    expect(find.text('No authority notifications yet.'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });
}
