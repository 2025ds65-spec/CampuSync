import 'package:campus_sync_mobile/authority_pages.dart';
import 'package:campus_sync_mobile/feed_page.dart';
import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  testWidgets('ComplaintRecommendationCard shows ML source, clues, and triggers callback', (
    tester,
  ) async {
    var tapped = false;
    await tester.pumpWidget(
      MaterialApp(
        home: Scaffold(
          body: ComplaintRecommendationCard(
            recommendation: const {
              'category': 'IT & Wi-Fi',
              'categoryConfidence': 0.18,
              'categoryReason': 'The text model suggested IT & Wi-Fi.',
              'categorySource': 'tfidf-logistic-regression',
              'categoryModelVersion': 'tfidf-logreg-v1',
              'categoryEvidence': ['eduroam', 'wireless'],
              'priority': 'medium',
              'priorityReason': 'Repeated outage language detected.',
              'similarComplaints': [
                {
                  'title': 'Eduroam drops in CS lab',
                  'similarity': 0.42,
                  'matchedTerms': ['eduroam', 'lab'],
                },
              ],
            },
            onUseSuggestions: () => tapped = true,
          ),
        ),
      ),
    );

    expect(find.textContaining('IT & Wi-Fi'), findsWidgets);
    expect(find.text('Source: ML suggestion (tfidf-logreg-v1)'), findsOneWidget);
    expect(find.text('Model clues: eduroam, wireless'), findsOneWidget);
    expect(find.textContaining('matched: eduroam, lab'), findsOneWidget);

    await tester.tap(find.text('Use suggestions'));
    expect(tapped, isTrue);
  });

  testWidgets('ComplaintRecommendationCard shows keyword fallback when model abstains', (
    tester,
  ) async {
    await tester.pumpWidget(
      MaterialApp(
        home: Scaffold(
          body: ComplaintRecommendationCard(
            recommendation: const {
              'category': 'Library',
              'categoryConfidence': 0.5,
              'categoryReason': 'Matched terms associated with Library.',
              'categorySource': 'keyword-fallback',
              'categoryModelVersion': null,
              'categoryEvidence': <String>[],
              'priority': 'low',
              'priorityReason': 'No explicit urgency detected.',
              'similarComplaints': <Map<String, dynamic>>[],
            },
            onUseSuggestions: () {},
          ),
        ),
      ),
    );

    expect(find.text('Source: Keyword fallback'), findsOneWidget);
    expect(find.textContaining('Model clues:'), findsNothing);
  });

  testWidgets('IssueTrendCard formats rising trend and resolution metrics', (
    tester,
  ) async {
    await tester.pumpWidget(
      const MaterialApp(
        home: Scaffold(
          body: IssueTrendCard(
            trend: {
              'category': 'IT & Wi-Fi',
              'last7Days': 6,
              'previous28Days': 8,
              'openIssues': 4,
              'resolvedLast35Days': 10,
              'averageResolutionHours': 18.5,
              'trend': 'rising',
              'weeklyChange': 4.0,
            },
          ),
        ),
      ),
    );

    expect(find.text('IT & Wi-Fi'), findsOneWidget);
    expect(find.text('RISING'), findsOneWidget);
    expect(find.text('+4.0 / week'), findsOneWidget);
    expect(find.textContaining('avg 18.5 h to resolve'), findsOneWidget);
  });

  testWidgets('IssueTrendCard handles negative change and missing resolution hours', (
    tester,
  ) async {
    await tester.pumpWidget(
      const MaterialApp(
        home: Scaffold(
          body: IssueTrendCard(
            trend: {
              'category': 'Library',
              'last7Days': 1,
              'previous28Days': 8,
              'openIssues': 1,
              'trend': 'falling',
              'weeklyChange': -1.0,
            },
          ),
        ),
      ),
    );

    expect(find.text('FALLING'), findsOneWidget);
    expect(find.text('-1.0 / week'), findsOneWidget);
  });

  testWidgets('Data science cards fit 360dp phone width without overflow', (
    tester,
  ) async {
    tester.view.physicalSize = const Size(360, 784);
    tester.view.devicePixelRatio = 1.0;
    addTearDown(tester.view.reset);

    await tester.pumpWidget(
      MaterialApp(
        home: Scaffold(
          body: ListView(
            padding: const EdgeInsets.all(12),
            children: [
              ComplaintRecommendationCard(
                recommendation: const {
                  'category': 'Hostel & Accommodation',
                  'categoryConfidence': 0.24,
                  'categoryReason':
                      'The text model suggested Hostel & Accommodation (24% confidence). Review or change it before submitting.',
                  'categorySource': 'tfidf-logistic-regression',
                  'categoryModelVersion': 'tfidf-logreg-v1',
                  'categoryEvidence': ['hostel', 'water', 'cooler', 'floor', 'wing'],
                  'priority': 'high',
                  'priorityReason': 'Urgency terms detected.',
                  'similarComplaints': [
                    {
                      'title': 'Water cooler outage on hostel B second floor',
                      'similarity': 0.56,
                      'matchedTerms': ['water', 'cooler', 'hostel'],
                    },
                  ],
                },
                onUseSuggestions: () {},
              ),
              const IssueTrendCard(
                trend: {
                  'category': 'Hostel & Accommodation',
                  'last7Days': 12,
                  'previous28Days': 20,
                  'openIssues': 7,
                  'resolvedLast35Days': 25,
                  'averageResolutionHours': 14.25,
                  'trend': 'rising',
                  'weeklyChange': 7.0,
                },
              ),
            ],
          ),
        ),
      ),
    );

    expect(tester.takeException(), isNull);
    expect(find.text('Hostel & Accommodation'), findsOneWidget);
  });
}
