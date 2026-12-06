import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api.dart';
import '../../core/config.dart';
import '../../models/models.dart';
import '../../widgets/common.dart';
import 'bot_voice_picker.dart';

final _profiles = FutureProvider.autoDispose<List<SummonedProfile>>((ref) => ref.watch(apiProvider).summonedProfiles());

class SummonedAdminTab extends ConsumerWidget {
  const SummonedAdminTab({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) => ref.watch(_profiles).when(
    loading: () => const Center(child: CircularProgressIndicator()),
    error: (e, _) => ErrorRetry(message: ApiError.from(e).message, onRetry: () => ref.invalidate(_profiles)),
    data: (profiles) => ListView(padding: pageInsets(context), children: [
      for (final p in profiles)
        ListTile(
          leading: SizedBox(width: 50, height: 64, child: _Portrait(profile: p)),
          minVerticalPadding: 10,
          title: Text(p.name), subtitle: Text(p.character, maxLines: 2, overflow: TextOverflow.ellipsis),
          trailing: const Icon(Icons.chevron_right),
          onTap: () async {
            final saved = await Navigator.of(context).push<bool>(MaterialPageRoute(builder: (_) => _Editor(profile: p)));
            if (saved == true && context.mounted) ref.invalidate(_profiles);
          },
        ),
    ]),
  );
}

class _Portrait extends StatelessWidget {
  const _Portrait({required this.profile});
  final SummonedProfile profile;

  @override
  Widget build(BuildContext context) => ClipRRect(
    borderRadius: BorderRadius.circular(8),
    child: Image.network(AppConfig.avatarUrl(profile.id), fit: BoxFit.cover, alignment: Alignment.topCenter,
      semanticLabel: 'Портрет ${profile.name}',
      errorBuilder: (context, error, stack) => Center(child: Avatar(nickname: profile.name, color: '#555372'))),
  );
}

class _Editor extends ConsumerStatefulWidget {
  const _Editor({required this.profile});
  final SummonedProfile profile;
  @override
  ConsumerState<_Editor> createState() => _EditorState();
}

class _EditorState extends ConsumerState<_Editor> {
  late final _lore = TextEditingController(text: widget.profile.lore);
  late final _character = TextEditingController(text: widget.profile.character);
  late final _prompt = TextEditingController(text: widget.profile.prompt);
  late String _voice = widget.profile.voice;
  late String _voiceRole = widget.profile.voiceRole;
  final _form = GlobalKey<FormState>();
  bool _busy = false;

  @override
  void dispose() {
    _lore.dispose();
    _character.dispose();
    _prompt.dispose();
    super.dispose();
  }

  Future<void> _save() async {
    if (_busy || !_form.currentState!.validate()) return;
    setState(() => _busy = true);
    final saved = await runAction(context, () => ref.read(apiProvider).saveSummonedProfile(widget.profile.id,
        lore: _lore.text.trim(), character: _character.text.trim(), prompt: _prompt.text.trim(),
        voice: _voice.isEmpty ? null : _voice, voiceRole: _voiceRole));
    if (!mounted) return;
    if (saved != null) {
      Navigator.pop(context, true);
    } else {
      setState(() => _busy = false);
    }
  }

  Widget _field(String label, TextEditingController controller) => Padding(
    padding: const EdgeInsets.only(bottom: 12),
    child: TextFormField(controller: controller, minLines: 2, maxLines: null, maxLength: 2000, enabled: !_busy,
      decoration: InputDecoration(labelText: label, alignLabelWithHint: true),
      validator: (v) => (v ?? '').trim().isEmpty ? 'Заполните поле' : null),
  );

  @override
  Widget build(BuildContext context) => Scaffold(
    appBar: AppBar(title: Text(widget.profile.name), actions: [
      TextButton(onPressed: _busy ? null : _save, child: const Text('Сохранить')),
    ]),
    body: Form(key: _form, child: ListView(padding: pageInsets(context), children: [
      Center(child: SizedBox(width: 210, height: 258, child: _Portrait(profile: widget.profile))),
      const SizedBox(height: 18),
      IgnorePointer(ignoring: _busy, child: BotVoicePicker(voice: _voice, role: _voiceRole, summonedId: widget.profile.id,
        onChanged: (voice, role) => setState(() { _voice = voice; _voiceRole = role; }))),
      const SizedBox(height: 18),
      for (final section in widget.profile.dossier)
        switch (section.editField) {
          'lore' => _field(section.label, _lore),
          'character' => _field(section.label, _character),
          _ => Padding(padding: const EdgeInsets.only(bottom: 14), child: Column(
            crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text(section.label, style: Theme.of(context).textTheme.titleSmall),
              const SizedBox(height: 3),
              SelectableText(section.text),
            ])),
        },
      if (widget.profile.dossier.isEmpty) ...[
        _field('Краткая биография', _lore),
        _field('Характер и поведение', _character),
      ],
      _field('Промпт для сессии', _prompt),
      ExpansionTile(title: const Text('Полный сохранённый промпт'), children: [
        Padding(padding: const EdgeInsets.all(12), child: SelectableText(widget.profile.systemPrompt)),
      ]),
    ])),
  );
}
