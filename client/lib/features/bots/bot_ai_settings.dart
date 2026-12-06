import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import '../../core/api.dart';
import '../../models/models.dart';
import '../../widgets/common.dart';

final botCapabilitiesProvider = FutureProvider.autoDispose<Json>(
    (ref) => ref.watch(apiProvider).botCapabilities());
final _settingsProvider = FutureProvider.autoDispose<Json>(
    (ref) => ref.watch(apiProvider).botAiSettings());

class BotAiSettings extends ConsumerWidget {
  const BotAiSettings({super.key});
  @override
  Widget build(BuildContext context, WidgetRef ref) =>
      ref.watch(_settingsProvider).when(
            loading: () => const Center(child: CircularProgressIndicator()),
            error: (e, _) => ErrorRetry(
                message: ApiError.from(e).message,
                onRetry: () => ref.invalidate(_settingsProvider)),
            data: (settings) => _Editor(settings: settings),
          );
}

class _Editor extends ConsumerStatefulWidget {
  const _Editor({required this.settings});
  final Json settings;
  @override
  ConsumerState<_Editor> createState() => _EditorState();
}

class _EditorState extends ConsumerState<_Editor> {
  late String provider = widget.settings['selected'] == 'openai' ? 'openai' : 'off';
  late bool voice = widget.settings['voiceAllowed'] as bool? ?? true;
  late final openai = TextEditingController(
      text: widget.settings['openAiModel'] as String? ?? 'gpt-4.1-mini');
  bool saving = false;

  @override
  void dispose() {
    openai.dispose();
    super.dispose();
  }

  Future<void> save() async {
    setState(() => saving = true);
    final result = await runAction(
        context,
        () => ref.read(apiProvider).saveBotAiSettings({
              'provider': provider,
              'voiceAllowed': voice,
              'openAiModel': openai.text.trim(),
            }));
    if (!mounted) return;
    setState(() => saving = false);
    if (result != null) {
      ref.invalidate(botCapabilitiesProvider);
      ref.invalidate(_settingsProvider);
      ScaffoldMessenger.of(context).showSnackBar(
          const SnackBar(content: Text('Настройки ботов сохранены')));
    }
  }

  @override
  Widget build(BuildContext context) =>
      ListView(padding: const EdgeInsets.all(16), children: [
        const Text('Генерация текста',
            style: TextStyle(fontWeight: FontWeight.bold)),
        DropdownButton<String>(
            isExpanded: true,
            value: provider,
            items: [
              const DropdownMenuItem(value: 'off', child: Text('Без ИИ')),
              DropdownMenuItem(
                  value: 'openai',
                  enabled: widget.settings['openAiReady'] == true,
                  child: Text(widget.settings['openAiReady'] == true
                      ? 'OpenAI'
                      : 'OpenAI · нужен ключ')),
            ],
            onChanged: saving ? null : (v) => setState(() => provider = v!)),
        if (provider != 'off')
          TextField(
              key: ValueKey(provider),
              controller: openai,
              decoration: const InputDecoration(
                  labelText: 'Идентификатор модели',
                  hintText: 'gpt-4.1-mini')),
        SwitchListTile(
            contentPadding: EdgeInsets.zero,
            title: const Text('Разрешить озвучку ботов'),
            subtitle: const Text('Синтез речи через Яндекс SpeechKit'),
            value: voice,
            onChanged: saving ? null : (v) => setState(() => voice = v)),
        const Text(
            'Ведущий выбирает разрешённые функции в настройках своего лобби.'),
        const SizedBox(height: 12),
        FilledButton(
            onPressed: saving ? null : save,
            child: const Text('Сохранить настройки')),
      ]);
}
