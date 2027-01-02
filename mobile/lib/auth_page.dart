import 'package:flutter/material.dart';

import 'api_client.dart';

class _PasswordResetDialog extends StatefulWidget {
  const _PasswordResetDialog({required this.api, required this.initialEmail});

  final CampusApiClient api;
  final String initialEmail;

  @override
  State<_PasswordResetDialog> createState() => _PasswordResetDialogState();
}

class _PasswordResetDialogState extends State<_PasswordResetDialog> {
  late final TextEditingController _email;
  final _code = TextEditingController();
  final _newPassword = TextEditingController();
  final _confirmed = TextEditingController();
  bool _codeRequested = false;
  String? _error;
  bool _saving = false;

  bool _obscureNewPassword = true;
  bool _obscureConfirmedPassword = true;

  @override
  void initState() {
    super.initState();
    _email = TextEditingController(text: widget.initialEmail);
  }

  @override
  void dispose() {
    _email.dispose();
    _code.dispose();
    _newPassword.dispose();
    _confirmed.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    if (_email.text.trim().isEmpty) {
      setState(() => _error = 'Enter your account email.');
      return;
    }

    if (_codeRequested) {
      if (_code.text.trim().length != 6) {
        setState(() => _error = 'Enter the 6-digit reset code.');
        return;
      }
      if (_newPassword.text.length < 8 || _newPassword.text.length > 256) {
        setState(() => _error = 'Use a password of 8 to 256 characters.');
        return;
      }
      if (_newPassword.text != _confirmed.text) {
        setState(() => _error = 'The passwords do not match.');
        return;
      }
    }

    setState(() {
      _saving = true;
      _error = null;
    });

    try {
      if (!_codeRequested) {
        await widget.api.requestPasswordReset(_email.text.trim());
        if (!mounted) return;
        setState(() {
          _codeRequested = true;
          _saving = false;
        });
        return;
      }

      await widget.api.verifyPasswordReset(
        email: _email.text.trim(),
        code: _code.text.trim(),
        newPassword: _newPassword.text,
      );
      if (mounted) Navigator.pop(context, true);
    } on CampusApiException catch (error) {
      if (!mounted) return;
      setState(() {
        _saving = false;
        _error = error.message;
      });
    }
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: const Text('Reset password'),
    content: SingleChildScrollView(
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          TextField(
            controller: _email,
            keyboardType: TextInputType.emailAddress,
            decoration: const InputDecoration(labelText: 'Account email'),
          ),
          if (_codeRequested) ...[
            const SizedBox(height: 12),
            TextField(
              controller: _code,
              keyboardType: TextInputType.number,
              maxLength: 6,
              decoration: const InputDecoration(labelText: 'Reset code'),
            ),
            const SizedBox(height: 12),
            TextField(
              controller: _newPassword,
              obscureText: _obscureNewPassword,
              decoration: InputDecoration(
                labelText: 'New password',
                helperText: 'Use at least 8 characters.',
                suffixIcon: IconButton(
                  icon: Icon(
                    _obscureNewPassword
                        ? Icons.visibility_outlined
                        : Icons.visibility_off_outlined,
                  ),
                  onPressed: () => setState(
                    () => _obscureNewPassword = !_obscureNewPassword,
                  ),
                ),
              ),
            ),
            const SizedBox(height: 12),
            TextField(
              controller: _confirmed,
              obscureText: _obscureConfirmedPassword,
              decoration: InputDecoration(
                labelText: 'Confirm new password',
                suffixIcon: IconButton(
                  icon: Icon(
                    _obscureConfirmedPassword
                        ? Icons.visibility_outlined
                        : Icons.visibility_off_outlined,
                  ),
                  onPressed: () => setState(
                    () => _obscureConfirmedPassword = !_obscureConfirmedPassword,
                  ),
                ),
              ),
            ),
          ],
          if (_error != null) ...[
            const SizedBox(height: 10),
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
        child: Text(_codeRequested ? 'Update password' : 'Send reset code'),
      ),
    ],
  );
}

class AuthPage extends StatefulWidget {
  const AuthPage({required this.api, required this.onAuthenticated, super.key});

  final CampusApiClient api;
  final ValueChanged<Map<String, dynamic>> onAuthenticated;

  @override
  State<AuthPage> createState() => _AuthPageState();
}

class _AuthPageState extends State<AuthPage> {
  final _email = TextEditingController();
  final _code = TextEditingController();
  final _password = TextEditingController();
  final _registration = TextEditingController();
  final _username = TextEditingController();
  final _displayName = TextEditingController();
  final _department = TextEditingController();
  bool _register = false;
  bool _codeSent = false;
  bool _busy = false;
  bool _obscurePassword = true;
  String? _error;

  @override
  void dispose() {
    _email.dispose();
    _code.dispose();
    _password.dispose();
    _registration.dispose();
    _username.dispose();
    _displayName.dispose();
    _department.dispose();
    super.dispose();
  }

  Future<void> _requestCode() async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await widget.api.requestRegistrationCode(_email.text.trim());
      if (!mounted) return;
      setState(() {
        _codeSent = true;
        _busy = false;
      });
    } on CampusApiException catch (error) {
      if (!mounted) return;
      setState(() {
        _error = error.message;
        _busy = false;
      });
    }
  }

  Future<void> _verify() async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final result = await widget.api.verifyRegistration({
        'email': _email.text.trim(),
        'code': _code.text.trim(),
        'registrationNumber': _registration.text.trim(),
        'username': _username.text.trim(),
        'displayName': _displayName.text.trim(),
        'departmentName': _department.text.trim(),
        'password': _password.text,
      });
      await widget.api.storeTokens(
        accessToken: result['token'] as String,
        newRefreshToken: result['refreshToken'] as String?,
      );
      final account = await widget.api.me();
      if (!mounted) return;
      widget.onAuthenticated(account);
    } on CampusApiException catch (error) {
      if (!mounted) return;
      setState(() {
        _error = error.message;
        _busy = false;
      });
    }
  }

  Future<void> _signInWithPassword() async {
    final email = _email.text.trim();
    if (email.isEmpty || _password.text.isEmpty) {
      setState(() => _error = 'Enter your email and password.');
      return;
    }
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final result = await widget.api.loginWithPassword(
        email,
        _password.text,
      );
      await widget.api.storeTokens(
        accessToken: result['token'] as String,
        newRefreshToken: result['refreshToken'] as String?,
      );
      final account = await widget.api.me();
      if (!mounted) return;
      widget.onAuthenticated(account);
    } on CampusApiException catch (error) {
      if (!mounted) return;
      setState(() {
        _error = error.message;
        _busy = false;
      });
    }
  }

  void _switchMode() {
    setState(() {
      _register = !_register;
      _codeSent = false;
      _code.clear();
      _password.clear();
      _error = null;
    });
  }

  Future<void> _forgotPassword() async {
    final completed = await showDialog<bool>(
      context: context,
      barrierDismissible: false,
      builder: (_) =>
          _PasswordResetDialog(api: widget.api, initialEmail: _email.text),
    );
    if (completed == true && mounted) {
      setState(
        () => _error = 'Password updated. Sign in with your new password.',
      );
    }
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Scaffold(
      body: Container(
        decoration: const BoxDecoration(
          gradient: LinearGradient(
            begin: Alignment.topLeft,
            end: Alignment.bottomRight,
            colors: [Color(0xFFF4F5F0), Color(0xFFE6F1E9), Color(0xFFF8F2E9)],
          ),
        ),
        child: SafeArea(
          child: Stack(
            clipBehavior: Clip.none,
            children: [
              Positioned(
                top: 12,
                right: -52,
                child: IgnorePointer(
                  child: Container(
                    width: 190,
                    height: 190,
                    decoration: BoxDecoration(
                      shape: BoxShape.circle,
                      color: const Color(0xFFE9A37F).withValues(alpha: 0.13),
                    ),
                  ),
                ),
              ),
              Positioned(
                bottom: 12,
                left: -64,
                child: IgnorePointer(
                  child: Container(
                    width: 230,
                    height: 230,
                    decoration: BoxDecoration(
                      shape: BoxShape.circle,
                      color: const Color(0xFF6EAA86).withValues(alpha: 0.12),
                    ),
                  ),
                ),
              ),
              Center(
                child: SingleChildScrollView(
                  padding: const EdgeInsets.all(24),
                  child: ConstrainedBox(
                    constraints: const BoxConstraints(maxWidth: 460),
                    child: Container(
                      padding: const EdgeInsets.all(22),
                      decoration: BoxDecoration(
                        color: const Color(0xFFFFFEFC).withValues(alpha: 0.96),
                        borderRadius: BorderRadius.circular(32),
                        border: Border.all(color: const Color(0xFFFFFFFF)),
                        boxShadow: const [
                          BoxShadow(
                            color: Color(0x171B3029),
                            blurRadius: 36,
                            offset: Offset(0, 16),
                          ),
                        ],
                      ),
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.stretch,
                        children: [
                          Container(
                            padding: const EdgeInsets.all(22),
                            decoration: BoxDecoration(
                              gradient: const LinearGradient(
                                colors: [Color(0xFF103D34), Color(0xFF2E8A68)],
                                begin: Alignment.topLeft,
                                end: Alignment.bottomRight,
                              ),
                              borderRadius: BorderRadius.circular(25),
                              boxShadow: const [
                                BoxShadow(
                                  color: Color(0x30155C49),
                                  blurRadius: 18,
                                  offset: Offset(0, 8),
                                ),
                              ],
                            ),
                            child: Row(
                              children: [
                                Container(
                                  width: 58,
                                  height: 58,
                                  decoration: BoxDecoration(
                                    color: Colors.white.withValues(alpha: 0.16),
                                    borderRadius: BorderRadius.circular(18),
                                  ),
                                  child: Padding(
                                    padding: const EdgeInsets.all(6),
                                    child: Image.asset(
                                      'assets/branding/campussync_mark.png',
                                      fit: BoxFit.contain,
                                    ),
                                  ),
                                ),
                                const SizedBox(width: 16),
                                const Expanded(
                                  child: Column(
                                    crossAxisAlignment:
                                        CrossAxisAlignment.start,
                                    children: [
                                      Text(
                                        'CampusSync',
                                        style: TextStyle(
                                          color: Colors.white,
                                          fontSize: 24,
                                          letterSpacing: -0.5,
                                          fontWeight: FontWeight.w800,
                                        ),
                                      ),
                                      SizedBox(height: 3),
                                      Text(
                                        'Campus life, connected.',
                                        style: TextStyle(
                                          color: Color(0xFFDCEDE1),
                                          fontSize: 13,
                                        ),
                                      ),
                                    ],
                                  ),
                                ),
                              ],
                            ),
                          ),
                          const SizedBox(height: 22),
                          Text(
                            _register
                                ? 'Find your people.'
                                : 'Good to have you back.',
                            textAlign: TextAlign.center,
                            style: theme.textTheme.headlineSmall,
                          ),
                          const SizedBox(height: 6),
                          Text(
                            _register
                                ? 'Join the conversation happening across campus.'
                                : 'Sign in and catch up with your campus community.',
                            textAlign: TextAlign.center,
                            style: theme.textTheme.bodyMedium?.copyWith(
                              color: const Color(0xFF536158),
                            ),
                          ),
                          const SizedBox(height: 24),
                          TextField(
                            controller: _email,
                            keyboardType: TextInputType.emailAddress,
                            autocorrect: false,
                            decoration: InputDecoration(
                              labelText: _register
                                  ? 'Student email'
                                  : 'Account email',
                              hintText: _register
                                  ? 'name@student.uet.edu.pk'
                                  : 'you@example.com',
                              border: const OutlineInputBorder(),
                            ),
                          ),
                          const SizedBox(height: 12),
                          TextField(
                            controller: _password,
                            obscureText: _obscurePassword,
                            autofillHints: _register
                                ? const [AutofillHints.newPassword]
                                : const [AutofillHints.password],
                            decoration: InputDecoration(
                              labelText: _register
                                  ? 'Create password'
                                  : 'Password',
                              prefixIcon: const Icon(
                                Icons.lock_outline_rounded,
                              ),
                              suffixIcon: IconButton(
                                icon: Icon(
                                  _obscurePassword
                                      ? Icons.visibility_outlined
                                      : Icons.visibility_off_outlined,
                                ),
                                onPressed: () => setState(
                                  () => _obscurePassword = !_obscurePassword,
                                ),
                              ),
                              helperText: _register
                                  ? 'Use at least 8 characters.'
                                  : null,
                            ),
                          ),
                          AnimatedSize(
                            duration: const Duration(milliseconds: 240),
                            curve: Curves.easeInOutCubic,
                            alignment: Alignment.topCenter,
                            child: _register
                                ? Column(
                                    children: [
                                      const SizedBox(height: 12),
                                      TextField(
                                        controller: _registration,
                                        decoration: const InputDecoration(
                                          labelText: 'Registration number',
                                        ),
                                      ),
                                      const SizedBox(height: 12),
                                      TextField(
                                        controller: _username,
                                        decoration: const InputDecoration(
                                          labelText: 'Username',
                                        ),
                                      ),
                                      const SizedBox(height: 12),
                                      TextField(
                                        controller: _displayName,
                                        decoration: const InputDecoration(
                                          labelText: 'Public display name',
                                          helperText: 'Your registration number is never shown on your profile.',
                                          helperMaxLines: 2,
                                        ),
                                      ),
                                      const SizedBox(height: 12),
                                      TextField(
                                        controller: _department,
                                        decoration: const InputDecoration(
                                          labelText: 'Department',
                                        ),
                                      ),
                                    ],
                                  )
                                : const SizedBox.shrink(),
                          ),
                          AnimatedSize(
                            duration: const Duration(milliseconds: 220),
                            curve: Curves.easeInOutCubic,
                            alignment: Alignment.topCenter,
                            child: _register && _codeSent
                                ? Padding(
                                    padding: const EdgeInsets.only(top: 12),
                                    child: TextField(
                                      controller: _code,
                                      keyboardType: TextInputType.number,
                                      maxLength: 6,
                                      decoration: const InputDecoration(
                                        labelText: 'Email verification code',
                                      ),
                                    ),
                                  )
                                : const SizedBox.shrink(),
                          ),
                          if (_error != null) ...[
                            const SizedBox(height: 8),
                            Text(
                              _error!,
                              style: TextStyle(color: theme.colorScheme.error),
                            ),
                          ],
                          const SizedBox(height: 18),
                          FilledButton(
                            onPressed: _busy
                                ? null
                                : !_register
                                ? _signInWithPassword
                                : _codeSent
                                ? _verify
                                : _requestCode,
                            child: _busy
                                ? const SizedBox(
                                    width: 20,
                                    height: 20,
                                    child: CircularProgressIndicator(
                                      strokeWidth: 2,
                                    ),
                                  )
                                : AnimatedSwitcher(
                                    duration: const Duration(milliseconds: 180),
                                    child: Text(
                                      _codeSent
                                          ? 'Verify and create account'
                                          : _register
                                          ? 'Send sign-up code'
                                          : 'Sign in',
                                      key: ValueKey('$_register-$_codeSent'),
                                    ),
                                  ),
                          ),
                          if (!_register)
                            TextButton(
                              onPressed: _busy ? null : _forgotPassword,
                              child: const Text('Forgot password?'),
                            ),
                          TextButton(
                            onPressed: _busy ? null : _switchMode,
                            child: Text(
                              _register
                                  ? 'Already registered? Sign in'
                                  : 'New student? Create an account',
                            ),
                          ),
                          const SizedBox(height: 8),
                          const Text(
                            'Use the password you chose at signup or received from an administrator.',
                            textAlign: TextAlign.center,
                            style: TextStyle(
                              color: Color(0xFF536158),
                              fontSize: 12,
                            ),
                          ),
                        ],
                      ),
                    ),
                  ),
                ),
              ),
            ],
          ),
        ),
      ),
    );
  }
}
