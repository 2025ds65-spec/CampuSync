import 'package:flutter/material.dart';

const campusGreen = Color(0xFF176B4D);

class BanDurationDialog extends StatefulWidget {
  const BanDurationDialog({super.key});

  @override
  State<BanDurationDialog> createState() => _BanDurationDialogState();
}

class _BanDurationDialogState extends State<BanDurationDialog> {
  final _days = TextEditingController(text: '7');

  @override
  void dispose() {
    _days.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: const Text('Temporary ban'),
    content: TextField(
      controller: _days,
      keyboardType: TextInputType.number,
      decoration: const InputDecoration(
        labelText: 'Number of days',
        helperText: 'Enter a value from 1 through 3650.',
      ),
    ),
    actions: [
      TextButton(
        onPressed: () => Navigator.pop(context),
        child: const Text('Cancel'),
      ),
      FilledButton(
        onPressed: () {
          final days = int.tryParse(_days.text);
          if (days != null && days >= 1 && days <= 3650) {
            Navigator.pop(context, days);
          }
        },
        child: const Text('Apply ban'),
      ),
    ],
  );
}

class ReasonDialog extends StatefulWidget {
  const ReasonDialog({
    required this.title,
    required this.prompt,
    super.key,
  });

  final String title;
  final String prompt;

  @override
  State<ReasonDialog> createState() => _ReasonDialogState();
}

class _ReasonDialogState extends State<ReasonDialog> {
  final _reason = TextEditingController();

  @override
  void dispose() {
    _reason.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: Text(widget.title),
    content: TextField(
      controller: _reason,
      minLines: 2,
      maxLines: 4,
      maxLength: 1000,
      onChanged: (_) => setState(() {}),
      decoration: InputDecoration(
        labelText: 'Reason',
        helperText: widget.prompt,
      ),
    ),
    actions: [
      TextButton(
        onPressed: () => Navigator.pop(context),
        child: const Text('Cancel'),
      ),
      FilledButton(
        onPressed: _reason.text.trim().isEmpty
            ? null
            : () => Navigator.pop(context, _reason.text.trim()),
        child: const Text('Continue'),
      ),
    ],
  );
}

class AdminEmptyCard extends StatelessWidget {
  const AdminEmptyCard(this.message, {super.key});
  final String message;

  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.all(16),
    child: Center(child: Text(message, textAlign: TextAlign.center)),
  );
}

class AdminErrorPanel extends StatelessWidget {
  const AdminErrorPanel({
    super.key,
    required this.message,
    required this.onRetry,
  });
  final String message;
  final VoidCallback onRetry;

  @override
  Widget build(BuildContext context) => Center(
    child: Padding(
      padding: const EdgeInsets.all(24),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          Text(message, textAlign: TextAlign.center),
          const SizedBox(height: 12),
          OutlinedButton(onPressed: onRetry, child: const Text('Retry')),
        ],
      ),
    ),
  );
}

String adminCapitalize(String value) =>
    value.isEmpty ? value : '${value[0].toUpperCase()}${value.substring(1)}';

Future<bool> confirmAction(
  BuildContext context, {
  required String title,
  required String message,
  String confirmLabel = 'Confirm',
  bool isDestructive = false,
}) async {
  final result = await showDialog<bool>(
    context: context,
    builder: (context) => AlertDialog(
      title: Text(title),
      content: Text(message),
      actions: [
        TextButton(
          onPressed: () => Navigator.pop(context, false),
          child: const Text('Cancel'),
        ),
        FilledButton(
          onPressed: () => Navigator.pop(context, true),
          style: isDestructive
              ? FilledButton.styleFrom(
                  backgroundColor: Theme.of(context).colorScheme.error,
                )
              : null,
          child: Text(confirmLabel),
        ),
      ],
    ),
  );
  return result == true;
}
