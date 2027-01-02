import 'package:campus_sync_mobile/api_client.dart';
import 'package:campus_sync_mobile/auth_page.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  testWidgets('AuthPage validates empty sign-in locally before calling API', (
    tester,
  ) async {
    final api = CampusApiClient(baseUri: Uri.parse('http://127.0.0.1:1'));
    await tester.pumpWidget(
      MaterialApp(
        home: AuthPage(api: api, onAuthenticated: (_) {}),
      ),
    );

    await tester.tap(find.text('Sign in'));
    await tester.pump();

    expect(find.text('Enter your email and password.'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });

  testWidgets('AuthPage signup allows two lines for display name privacy helper', (
    tester,
  ) async {
    final api = CampusApiClient(baseUri: Uri.parse('http://127.0.0.1:1'));
    await tester.pumpWidget(
      MaterialApp(
        home: AuthPage(api: api, onAuthenticated: (_) {}),
      ),
    );

    await tester.tap(find.text('New student? Create an account'));
    await tester.pumpAndSettle();

    final displayNameField = tester.widget<TextField>(
      find.widgetWithText(TextField, 'Public display name'),
    );
    expect(displayNameField.decoration?.helperMaxLines, 2);
  });
}
