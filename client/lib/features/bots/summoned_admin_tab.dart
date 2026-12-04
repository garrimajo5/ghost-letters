import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api.dart';
import '../../models/models.dart';
import '../../widgets/common.dart';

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
          leading: Avatar(nickname: p.name, color: '#555372', photoId: p.id),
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
        lore: _lore.text.trim(), character: _character.text.trim(), prompt: _prompt.text.trim()));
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
    appBar: AppBar(title: Text(widget.profile.name)),
    body: Form(key: _form, child: ListView(padding: pageInsets(context), children: [
      _field('Лор', _lore),
      _field('Характер', _character),
      _field('Промпт для сессии', _prompt),
      ExpansionTile(title: const Text('Полный сохранённый промпт'), children: [
        Padding(padding: const EdgeInsets.all(12), child: SelectableText(widget.profile.systemPrompt)),
      ]),
      const SizedBox(height: 12),
      FilledButton(onPressed: _busy ? null : _save, child: const Text('Сохранить')),
    ])),
  );
}
