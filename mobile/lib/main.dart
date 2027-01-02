import 'package:flutter/material.dart';

import 'admin_complaint_pages.dart';
import 'admin_dashboard_page.dart';
import 'admin_review_pages.dart';
import 'api_client.dart';
import 'auth_page.dart';
import 'authority_pages.dart';
import 'feed_page.dart';
import 'profile_pages.dart';
import 'society_pages.dart';

const _pine = Color(0xFF155C49);
const _pineDeep = Color(0xFF0F4237);
const _canvas = Color(0xFFF4F5F0);
const _surface = Color(0xFFFFFEFC);
const _mint = Color(0xFFE1EFE7);
const _coral = Color(0xFFE88768);
const _ink = Color(0xFF1B3029);
const _mutedInk = Color(0xFF536158);
const _outline = Color(0xFFB8C5BB);

void main() => runApp(const CampusSyncApp());

class CampusSyncApp extends StatefulWidget {
  const CampusSyncApp({super.key, this.api});

  final CampusApiClient? api;

  @override
  State<CampusSyncApp> createState() => _CampusSyncAppState();
}

class _CampusSyncAppState extends State<CampusSyncApp> {
  late final CampusApiClient _api = widget.api ?? CampusApiClient();
  Map<String, dynamic>? _account;
  bool _restoringSession = true;
  String? _restoreError;

  @override
  void initState() {
    super.initState();
    _restoreSession();
  }

  Future<void> _restoreSession() async {
    try {
      await _api.restoreTokens();
      if (_api.token != null) _account = await _api.me();
    } on CampusApiException catch (error) {
      if (error.statusCode == 401) {
        await _api.clearTokens();
      } else {
        _restoreError = error.message;
      }
    } finally {
      if (mounted) setState(() => _restoringSession = false);
    }
  }

  @override
  Widget build(BuildContext context) => MaterialApp(
    title: 'CampusSync',
    debugShowCheckedModeBanner: false,
    themeMode: ThemeMode.light,
    theme: ThemeData(
      useMaterial3: true,
      scaffoldBackgroundColor: _canvas,
      splashFactory: InkRipple.splashFactory,
      colorScheme: const ColorScheme.light(
        primary: _pine,
        onPrimary: Colors.white,
        primaryContainer: _mint,
        onPrimaryContainer: _pineDeep,
        secondary: _coral,
        onSecondary: _ink,
        tertiary: Color(0xFFB38B4D),
        onTertiary: _ink,
        surface: _surface,
        onSurface: _ink,
        onSurfaceVariant: _mutedInk,
        surfaceContainerLowest: Colors.white,
        surfaceContainerLow: Color(0xFFF8F9F5),
        surfaceContainer: Color(0xFFF0F3ED),
        outline: _outline,
        outlineVariant: Color(0xFFD3DDD5),
      ),
      textTheme: const TextTheme(
        displaySmall: TextStyle(
          fontSize: 34,
          height: 1.06,
          fontWeight: FontWeight.w800,
          letterSpacing: -1.2,
          color: _ink,
        ),
        headlineSmall: TextStyle(
          fontSize: 26,
          height: 1.15,
          fontWeight: FontWeight.w800,
          letterSpacing: -0.8,
          color: _ink,
        ),
        titleLarge: TextStyle(
          fontSize: 21,
          height: 1.2,
          fontWeight: FontWeight.w800,
          letterSpacing: -0.55,
          color: _ink,
        ),
        titleMedium: TextStyle(
          fontSize: 16,
          fontWeight: FontWeight.w700,
          color: _ink,
        ),
        bodyLarge: TextStyle(fontSize: 15, height: 1.5, color: _ink),
        bodyMedium: TextStyle(fontSize: 14, height: 1.5, color: _ink),
        bodySmall: TextStyle(fontSize: 12, height: 1.45, color: _mutedInk),
      ),
      appBarTheme: const AppBarTheme(
        backgroundColor: _canvas,
        surfaceTintColor: Colors.transparent,
        centerTitle: false,
        elevation: 0,
        scrolledUnderElevation: 0,
        titleTextStyle: TextStyle(
          color: _ink,
          fontSize: 21,
          fontWeight: FontWeight.w800,
          letterSpacing: -0.6,
        ),
        iconTheme: IconThemeData(color: _pineDeep),
      ),
      cardTheme: CardThemeData(
        color: _surface,
        elevation: 1,
        shadowColor: const Color(0x14182A21),
        margin: EdgeInsets.zero,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(24),
          side: const BorderSide(color: Color(0xFFE8EDE7)),
        ),
      ),
      inputDecorationTheme: InputDecorationTheme(
        filled: true,
        fillColor: const Color(0xFFF9FAF7),
        contentPadding: const EdgeInsets.symmetric(
          horizontal: 16,
          vertical: 16,
        ),
        hintStyle: const TextStyle(color: _mutedInk),
        labelStyle: const TextStyle(color: _mutedInk),
        border: OutlineInputBorder(
          borderRadius: BorderRadius.circular(17),
          borderSide: const BorderSide(color: _outline),
        ),
        enabledBorder: OutlineInputBorder(
          borderRadius: BorderRadius.circular(17),
          borderSide: const BorderSide(color: _outline),
        ),
        focusedBorder: OutlineInputBorder(
          borderRadius: BorderRadius.circular(17),
          borderSide: const BorderSide(color: _pine, width: 1.7),
        ),
      ),
      filledButtonTheme: FilledButtonThemeData(
        style: FilledButton.styleFrom(
          minimumSize: const Size(0, 52),
          foregroundColor: Colors.white,
          disabledForegroundColor: _mutedInk,
          disabledBackgroundColor: const Color(0xFFD6DFD7),
          shape: RoundedRectangleBorder(
            borderRadius: BorderRadius.circular(17),
          ),
          textStyle: const TextStyle(
            fontWeight: FontWeight.w700,
            letterSpacing: 0.1,
          ),
          elevation: 0,
        ),
      ),
      outlinedButtonTheme: OutlinedButtonThemeData(
        style: OutlinedButton.styleFrom(
          minimumSize: const Size(0, 48),
          foregroundColor: _pineDeep,
          disabledForegroundColor: _mutedInk,
          side: const BorderSide(color: _outline),
          shape: RoundedRectangleBorder(
            borderRadius: BorderRadius.circular(15),
          ),
        ),
      ),
      textButtonTheme: TextButtonThemeData(
        style: TextButton.styleFrom(
          foregroundColor: _pineDeep,
          disabledForegroundColor: _mutedInk,
        ),
      ),
      navigationBarTheme: NavigationBarThemeData(
        height: 70,
        backgroundColor: Colors.transparent,
        surfaceTintColor: Colors.transparent,
        indicatorColor: _mint,
        indicatorShape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(17),
        ),
        labelTextStyle: WidgetStateProperty.resolveWith((states) {
          final selected = states.contains(WidgetState.selected);
          return TextStyle(
            fontSize: 11,
            fontWeight: selected ? FontWeight.w800 : FontWeight.w500,
            color: selected ? _pine : _mutedInk,
          );
        }),
      ),
      bottomSheetTheme: const BottomSheetThemeData(
        backgroundColor: _surface,
        surfaceTintColor: Colors.transparent,
        showDragHandle: true,
        dragHandleColor: Color(0xFFD1D9D2),
      ),
      snackBarTheme: SnackBarThemeData(
        behavior: SnackBarBehavior.floating,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(18)),
        insetPadding: const EdgeInsets.fromLTRB(16, 0, 16, 16),
        contentTextStyle: const TextStyle(fontWeight: FontWeight.w600),
      ),
      chipTheme: ChipThemeData(
        backgroundColor: const Color(0xFFF0F3ED),
        selectedColor: _mint,
        checkmarkColor: _pineDeep,
        labelStyle: const TextStyle(color: _ink, fontWeight: FontWeight.w600),
        secondaryLabelStyle: const TextStyle(
          color: _pineDeep,
          fontWeight: FontWeight.w700,
        ),
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(15)),
        side: const BorderSide(color: _outline),
        padding: const EdgeInsets.symmetric(horizontal: 4, vertical: 2),
      ),
      dialogTheme: DialogThemeData(
        backgroundColor: _surface,
        surfaceTintColor: Colors.transparent,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(28)),
        titleTextStyle: const TextStyle(
          color: _ink,
          fontSize: 21,
          fontWeight: FontWeight.w800,
        ),
      ),
      dividerTheme: const DividerThemeData(
        color: Color(0xFFE8EDE7),
        thickness: 1,
        space: 24,
      ),
      floatingActionButtonTheme: FloatingActionButtonThemeData(
        backgroundColor: _pine,
        foregroundColor: Colors.white,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(20)),
      ),
    ),
    darkTheme: ThemeData(
      useMaterial3: true,
      brightness: Brightness.dark,
      colorScheme: ColorScheme.fromSeed(
        seedColor: const Color(0xFF176B4D),
        brightness: Brightness.dark,
        primary: const Color(0xFF55B58A),
        secondary: const Color(0xFFE1B45F),
      ),
      scaffoldBackgroundColor: const Color(0xFF111915),
      cardTheme: CardThemeData(
        color: const Color(0xFF1B231E),
        elevation: 0,
        margin: EdgeInsets.zero,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(22),
          side: const BorderSide(color: Color(0xFF29352E)),
        ),
      ),
      navigationBarTheme: NavigationBarThemeData(
        height: 72,
        backgroundColor: const Color(0xFF171E19),
        indicatorColor: const Color(0xFF274938),
      ),
    ),
    home: _restoringSession
        ? const Scaffold(body: Center(child: CircularProgressIndicator()))
        : _restoreError != null
        ? Scaffold(
            body: Center(
              child: Padding(
                padding: const EdgeInsets.all(24),
                child: Column(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    Text(_restoreError!, textAlign: TextAlign.center),
                    const SizedBox(height: 16),
                    FilledButton(
                      onPressed: () => setState(() => _restoreError = null),
                      child: const Text('Continue to sign in'),
                    ),
                  ],
                ),
              ),
            ),
          )
        : _account == null
        ? AuthPage(
            api: _api,
            onAuthenticated: (account) => setState(() => _account = account),
          )
        : CampusShell(api: _api, account: _account!, onLogout: _logout),
  );

  Future<void> _logout() async {
    try {
      await _api.logout();
    } on CampusApiException catch (error) {
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          SnackBar(
            content: Text(
              'Signed out locally; server sign-out failed: ${error.message}',
            ),
          ),
        );
      }
    } finally {
      await _api.clearTokens();
      if (mounted) setState(() => _account = null);
    }
  }
}

class CampusShell extends StatefulWidget {
  const CampusShell({
    required this.api,
    required this.account,
    required this.onLogout,
    super.key,
  });

  final CampusApiClient api;
  final Map<String, dynamic> account;
  final Future<void> Function() onLogout;

  @override
  State<CampusShell> createState() => _CampusShellState();
}

class _CampusShellState extends State<CampusShell> {
  int _index = 0;
  int _revision = 0;
  List<Map<String, dynamic>> _societies = [];

  @override
  void initState() {
    super.initState();
    if (_role == 'student' || _role == 'society' || _role == 'authority') {
      widget.api
          .mySocieties()
          .then((items) {
            if (mounted) setState(() => _societies = items);
          })
          .catchError((_) {});
    }
  }

  String get _role => widget.account['role'] as String? ?? 'student';
  bool get _hasExecutiveDashboard =>
      _role == 'admin' ||
      (_role == 'authority' &&
          ((widget.account['permissions'] as List<dynamic>? ?? const [])
              .whereType<Map<String, dynamic>>()
              .any(
                (grant) =>
                    grant['permissionKey'] == 'analytics.view_branch' &&
                    (grant['scopeType'] == 'branch' ||
                        grant['scopeType'] == 'global'),
              )));
  bool get _canViewLeaderboard =>
      _role == 'admin' || widget.account['canViewLeaderboard'] == true;

  List<NavigationDestination> get _destinations {
    if (_role == 'society') {
      return const [
        NavigationDestination(
          icon: Icon(Icons.groups_outlined),
          label: 'Society',
        ),
        NavigationDestination(
          icon: Icon(Icons.event_outlined),
          label: 'Events',
        ),
        NavigationDestination(
          icon: Icon(Icons.person_outline),
          label: 'Profile',
        ),
      ];
    }
    if (_role == 'admin') {
      return const [
        NavigationDestination(
          icon: Icon(Icons.dashboard_outlined),
          label: 'Admin',
        ),
        NavigationDestination(
          icon: Icon(Icons.flag_outlined),
          label: 'Reports',
        ),
        NavigationDestination(
          icon: Icon(Icons.event_outlined),
          label: 'Events',
        ),
        NavigationDestination(
          icon: Icon(Icons.assignment_turned_in_outlined),
          label: 'Complaints',
        ),
        NavigationDestination(
          icon: Icon(Icons.person_outline),
          label: 'Profile',
        ),
      ];
    }
    if (_role == 'authority') {
      return [
        const NavigationDestination(
          icon: Icon(Icons.dashboard_outlined),
          label: 'Overview',
        ),
        const NavigationDestination(
          icon: Icon(Icons.assignment_outlined),
          label: 'Complaints',
        ),
        const NavigationDestination(
          icon: Icon(Icons.notifications_outlined),
          label: 'Alerts',
        ),
        if (_hasExecutiveDashboard)
          const NavigationDestination(
            icon: Icon(Icons.analytics_outlined),
            label: 'Executive',
          ),
        if (_canViewLeaderboard)
          const NavigationDestination(
            icon: Icon(Icons.leaderboard_outlined),
            label: 'Leaderboard',
          ),
        if (_societies.isNotEmpty)
          const NavigationDestination(
            icon: Icon(Icons.groups_outlined),
            label: 'Societies',
          ),
        const NavigationDestination(
          icon: Icon(Icons.person_outline),
          label: 'Profile',
        ),
      ];
    }
    return [
      NavigationDestination(icon: Icon(Icons.home_outlined), label: 'Home'),
      NavigationDestination(icon: Icon(Icons.search), label: 'Search'),
      NavigationDestination(icon: Icon(Icons.add_box_outlined), label: 'Post'),
      NavigationDestination(icon: Icon(Icons.event_outlined), label: 'Events'),
      if (_societies.isNotEmpty)
        const NavigationDestination(
          icon: Icon(Icons.groups_outlined),
          label: 'Societies',
        ),
      NavigationDestination(icon: Icon(Icons.person_outline), label: 'Profile'),
    ];
  }

  String get _title {
    if (_role == 'society') {
      return ['Society workspace', 'Society events', 'Profile'][_index.clamp(
        0,
        2,
      )];
    }
    if (_role == 'admin') {
      return [
        'Admin dashboard',
        'Post reports',
        'Event approvals',
        'Complaint operations',
        'Profile',
      ][_index.clamp(0, 4)];
    }
    if (_role == 'authority') {
      final titles = [
        'Authority dashboard',
        'Assigned complaints',
        'Notifications',
        if (_hasExecutiveDashboard) 'Executive view',
        if (_canViewLeaderboard) 'Authority leaderboard',
        if (_societies.isNotEmpty) 'Society workspace',
        'Profile',
      ];
      return titles[_index.clamp(0, titles.length - 1)];
    }
    if (_societies.isNotEmpty) {
      return [
        'CampusSync',
        'Find people',
        'Create a post',
        'Campus events',
        'Societies',
        'Profile',
      ][_index.clamp(0, 5)];
    }
    return [
      'CampusSync',
      'Find people',
      'Create a post',
      'Campus events',
      'Profile',
    ][_index.clamp(0, 4)];
  }

  Future<void> _openComposer() async {
    final result = await showModalBottomSheet<bool>(
      context: context,
      isScrollControlled: true,
      useSafeArea: true,
      builder: (_) => CreatePostSheet(api: widget.api, account: widget.account),
    );
    if (result == true && mounted) {
      setState(() {
        _index = 0;
        _revision++;
      });
    }
  }

  void _openNotifications() {
    Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (_) => _role == 'authority' || _role == 'admin'
            ? AuthorityNotificationsPage(
                api: widget.api,
                account: widget.account,
              )
            : UserNotificationsPage(api: widget.api),
      ),
    );
  }

  Widget _selectedPage() {
    final key = ValueKey('$_role-$_index-$_revision');
    if (_role == 'society') {
      if (_index == 0) {
        return SocietyWorkspacePage(
          api: widget.api,
          account: widget.account,
          initialSocieties: _societies.isEmpty ? null : _societies,
          key: key,
        );
      }
      if (_index == 1) {
        return FeedPage(
          api: widget.api,
          account: widget.account,
          type: 'event',
          key: key,
        );
      }
      return ProfilePage(
        api: widget.api,
        account: widget.account,
        onLogout: widget.onLogout,
        key: key,
      );
    }
    if (_role == 'admin') {
      return switch (_index) {
        0 => AdminDashboardPage(
          api: widget.api,
          account: widget.account,
          key: key,
        ),
        1 => AdminReportsPage(api: widget.api, key: key),
        2 => EventReviewPage(api: widget.api, key: key),
        3 => ComplaintMergePage(api: widget.api, key: key),
        _ => ProfilePage(
          api: widget.api,
          account: widget.account,
          onLogout: widget.onLogout,
          key: key,
        ),
      };
    }
    if (_role == 'authority') {
      if (_index == 0) {
        return AuthorityDashboardPage(
          api: widget.api,
          account: widget.account,
          key: key,
        );
      }
      if (_index == 1) {
        return AuthorityComplaintsPage(api: widget.api, key: key);
      }
      if (_index == 2) {
        return AuthorityNotificationsPage(
          api: widget.api,
          account: widget.account,
          key: key,
        );
      }
      var index = 3;
      if (_hasExecutiveDashboard) {
        if (_index == index) {
          return ExecutiveDashboardPage(api: widget.api, key: key);
        }
        index++;
      }
      if (_canViewLeaderboard) {
        if (_index == index) return LeaderboardPage(api: widget.api, key: key);
        index++;
      }
      if (_societies.isNotEmpty && _index == index) {
        return SocietyWorkspacePage(
          api: widget.api,
          account: widget.account,
          initialSocieties: _societies,
          key: key,
        );
      }
      return ProfilePage(
        api: widget.api,
        account: widget.account,
        onLogout: widget.onLogout,
        key: key,
      );
    }
    if (_societies.isNotEmpty && _index == 4) {
      return SocietyWorkspacePage(
        api: widget.api,
        account: widget.account,
        initialSocieties: _societies,
        key: key,
      );
    }
    if (_societies.isNotEmpty && _index == 5) {
      return ProfilePage(
        api: widget.api,
        account: widget.account,
        onLogout: widget.onLogout,
        key: key,
      );
    }
    return switch (_index) {
      0 => FeedPage(api: widget.api, account: widget.account, key: key),
      1 => SearchPage(api: widget.api, account: widget.account, key: key),
      2 => _CreatePostPrompt(onCreate: _openComposer, key: key),
      3 => FeedPage(
        api: widget.api,
        account: widget.account,
        type: 'event',
        key: key,
      ),
      _ => ProfilePage(
        api: widget.api,
        account: widget.account,
        onLogout: widget.onLogout,
        key: key,
      ),
    };
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(
        title: Row(
          children: [
            Container(
              width: 34,
              height: 34,
              decoration: BoxDecoration(
                gradient: const LinearGradient(
                  colors: [_pine, Color(0xFF2F8B68)],
                  begin: Alignment.topLeft,
                  end: Alignment.bottomRight,
                ),
                borderRadius: BorderRadius.circular(12),
                boxShadow: const [
                  BoxShadow(
                    color: Color(0x24155C49),
                    blurRadius: 12,
                    offset: Offset(0, 5),
                  ),
                ],
              ),
              child: const Icon(
                Icons.hub_rounded,
                size: 20,
                color: Colors.white,
              ),
            ),
            const SizedBox(width: 11),
            Expanded(
              child: Text(_title, maxLines: 1, overflow: TextOverflow.ellipsis),
            ),
          ],
        ),
        actions: [
          if (_role == 'student' && _index != 1)
            IconButton(
              tooltip: 'Search accounts',
              onPressed: () => setState(() => _index = 1),
              icon: const Icon(Icons.search),
            ),
          if (_role == 'authority' && widget.account['canAnnounce'] == true)
            IconButton(
              tooltip: 'Create a post or announcement',
              onPressed: _openComposer,
              icon: const Icon(Icons.campaign_outlined),
            ),
          if (_role != 'admin')
            IconButton.filledTonal(
              tooltip: 'Notifications',
              onPressed: _openNotifications,
              style: IconButton.styleFrom(
                backgroundColor: const Color(0xFFE8F0E9),
                foregroundColor: const Color(0xFF245D43),
              ),
              icon: const Icon(Icons.notifications_none_rounded, size: 21),
            ),
          const SizedBox(width: 12),
        ],
      ),
      body: AnimatedSwitcher(
        duration: const Duration(milliseconds: 260),
        reverseDuration: const Duration(milliseconds: 190),
        switchInCurve: Curves.easeOutCubic,
        switchOutCurve: Curves.easeInCubic,
        transitionBuilder: (child, animation) => FadeTransition(
          opacity: animation,
          child: SlideTransition(
            position: Tween<Offset>(
              begin: const Offset(0.025, 0),
              end: Offset.zero,
            ).animate(animation),
            child: child,
          ),
        ),
        child: KeyedSubtree(
          key: ValueKey('$_role-$_index-$_revision'),
          child: _selectedPage(),
        ),
      ),
      bottomNavigationBar: SafeArea(
        top: false,
        child: Padding(
          padding: const EdgeInsets.fromLTRB(14, 5, 14, 9),
          child: Container(
            decoration: BoxDecoration(
              color: _surface.withValues(alpha: 0.97),
              borderRadius: BorderRadius.circular(25),
              border: Border.all(color: const Color(0xFFE5EBE4)),
              boxShadow: const [
                BoxShadow(
                  color: Color(0x17182A21),
                  blurRadius: 24,
                  offset: Offset(0, 8),
                ),
              ],
            ),
            child: ClipRRect(
              borderRadius: BorderRadius.circular(25),
              child: NavigationBar(
                labelBehavior: _destinations.length >= 5
                    ? NavigationDestinationLabelBehavior.onlyShowSelected
                    : NavigationDestinationLabelBehavior.alwaysShow,
                selectedIndex: _index,
                onDestinationSelected: (index) {
                  if (_role == 'student' && index == 2) {
                    _openComposer();
                  } else {
                    setState(() => _index = index);
                  }
                },
                destinations: _destinations,
              ),
            ),
          ),
        ),
      ),
    );
  }
}

class _CreatePostPrompt extends StatelessWidget {
  const _CreatePostPrompt({required this.onCreate, super.key});

  final VoidCallback onCreate;

  @override
  Widget build(BuildContext context) => Center(
    child: Padding(
      padding: const EdgeInsets.all(28),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          const Icon(
            Icons.add_box_outlined,
            size: 48,
            color: Color(0xFF176B4D),
          ),
          const SizedBox(height: 12),
          Text(
            'Share with campus',
            style: Theme.of(context).textTheme.titleLarge,
          ),
          const SizedBox(height: 8),
          const Text(
            'Ask a question, submit a complaint, or share a university event.',
            textAlign: TextAlign.center,
          ),
          const SizedBox(height: 18),
          FilledButton.icon(
            onPressed: onCreate,
            icon: const Icon(Icons.add),
            label: const Text('Create a post'),
          ),
        ],
      ),
    ),
  );
}
