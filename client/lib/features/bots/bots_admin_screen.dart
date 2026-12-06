import 'dart:typed_data';

import 'package:audioplayers/audioplayers.dart';
import 'package:flutter/material.dart';
import 'package:go_router/go_router.dart';
import 'bot_relationships.dart';
import 'summoned_admin_tab.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api.dart';
import '../../core/avatar_picker.dart';
import '../../core/theme.dart';
import '../../models/models.dart';
import '../../widgets/common.dart';
import '../auth/login_screen.dart' show avatarPalette;
import '../profile/avatar_crop.dart';

/// Админ ли я — показывать ли пункт «Боты» в меню.
final accessRightsProvider = FutureProvider.autoDispose<({bool admin, bool lab})>((ref) async {
  try {
    return await ref.watch(apiProvider).accessRights();
  } catch (_) {
    return (admin: false, lab: false);
  }
});

final isAdminProvider = Provider.autoDispose((ref) => ref.watch(accessRightsProvider).whenData((r) => r.admin));

final adminBotsProvider = FutureProvider.autoDispose<List<BotInfo>>((ref) => ref.read(apiProvider).adminBots());

/// Спектр характера: что означают края шкалы.
class Spectrum {
  const Spectrum(this.key, this.title, this.low, this.high);

  final String key;
  final String title;
  final String low;
  final String high;
}

const spectra = [
  Spectrum('strictness', 'Строгость ассоциаций', 'одной уликой проверил и оружие, и всё про воду', 'выложил деньги — проверил только деньги'),
  Spectrum('negative', 'Выводы из неоткрытого', 'не достали — и ладно', 'не достали — точно не оно'),
  Spectrum('memory', 'Память о прошлых играх', 'помнит только текущую игру', 'помнит все игры; свежие влияют сильнее'),
  Spectrum('details', 'Внимание к мелким деталям', 'видит только общий образ', 'детали важнее общего образа'),
  Spectrum('secondaryMeanings', 'Второстепенные смыслы', 'только основной образ', 'замечает второстепенные связи с учётом веса'),
  Spectrum('risk', 'Риск', 'не врёт и не выдаёт себя', 'блефует и обвиняет в лоб'),
  Spectrum('compromise', 'Компромисс', 'не слушает даже Эксперта', 'договорится даже с Убийцей'),
  Spectrum('variability', 'Изменчивость', 'всегда одинаковый', 'каждую партию другой'),
];

double spectrumValue(BotSpectra s, String key) => switch (key) {
      'strictness' => s.strictness,
      'negative' => s.negative,
      'memory' => s.memory,
      'details' => s.details,
      'secondaryMeanings' => s.secondaryMeanings,
      'risk' => s.risk,
      'compromise' => s.compromise,
      _ => s.variability,
    };

BotSpectra withSpectrum(BotSpectra s, String key, double v) => switch (key) {
      'strictness' => s.copyWith(strictness: v),
      'negative' => s.copyWith(negative: v),
      'memory' => s.copyWith(memory: v),
      'details' => s.copyWith(details: v),
      'secondaryMeanings' => s.copyWith(secondaryMeanings: v),
      'risk' => s.copyWith(risk: v),
      'compromise' => s.copyWith(compromise: v),
      _ => s.copyWith(variability: v),
    };

/// Кабинет ботов: общий набор характеров (только для админа).
class BotsAdminScreen extends ConsumerWidget {
  const BotsAdminScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    return DefaultTabController(length: 2, child: Scaffold(
      appBar: AppBar(title: const Text('БОТЫ'), actions: [
        IconButton(icon: const Icon(Icons.settings_voice_outlined), tooltip: 'Модель реплик', onPressed: () async {
          final api = ref.read(apiProvider);
          final settings = await runAction(context, () async => (await api.get('/admin/bots/speech-provider')) as Json);
          if (settings == null || !context.mounted) return;
          final provider = await showDialog<String>(context: context, builder: (c) => SimpleDialog(
            title: const Text('Модель реплик'), children: [
              for (final (id, label, ready) in [if (settings['offReady'] == true) ('off', 'Без ИИ', 'offReady'), ('yandex', 'Яндекс', 'yandexReady'), ('openai', 'OpenAI · ${settings['openAiModel']}', 'openAiReady')])
                ListTile(title: Text(label), enabled: settings[ready] == true,
                  subtitle: id == 'off' ? const Text('Все боты используют игровые фразы. Озвучка настраивается отдельно.')
                      : settings[ready] == true ? null : const Text('Нужен ключ на сервере'),
                  trailing: settings['selected'] == id ? const Icon(Icons.check) : null,
                  onTap: () => Navigator.pop(c, id)),
            ],
          ));
          if (provider != null && context.mounted) {
            await runAction(context, () => api.put('/admin/bots/speech-provider/$provider', {}));
          }
        }),
        IconButton(
          key: const Key('bot-phrases'),
          tooltip: 'Фразы, выученные у людей',
          icon: const Icon(Icons.record_voice_over_outlined),
          onPressed: () => context.push('/admin/phrases'),
        ),
      ], bottom: const TabBar(tabs: [Tab(text: 'Обычные'), Tab(text: 'Призванные')])),
      body: const TabBarView(children: [_OrdinaryTab(), SummonedAdminTab()]),
    ));
  }
}

class _OrdinaryTab extends ConsumerWidget {
  const _OrdinaryTab();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final bots = ref.watch(adminBotsProvider);
    return Scaffold(
      floatingActionButton: FloatingActionButton.extended(
        key: const Key('bot-new'),
        onPressed: () => _edit(context, ref, null),
        icon: const Icon(Icons.add),
        label: const Text('Новый бот'),
      ),
      body: bots.when(
        loading: () => const Center(child: CircularProgressIndicator()),
        error: (e, _) => ErrorRetry(message: ApiError.from(e).message, onRetry: () => ref.invalidate(adminBotsProvider)),
        data: (list) => ListView(padding: pageInsets(context, bottom: 96), children: [
          const Text(
            'У каждого бота свой характер: как он смотрит на карты, что думает о неоткрытых письмах, '
            'помнит ли прошлые партии, рискует ли и слушает ли других. Хост выбирает бота в лобби.',
            style: TextStyle(fontSize: 13, color: AppColors.muted, height: 1.4),
          ),
          const SizedBox(height: 12),
          OutlinedButton.icon(
            key: const Key('bot-presets'),
            icon: const Icon(Icons.auto_awesome_outlined),
            label: const Text('Добавить готовые характеры'),
            onPressed: () async {
              final created = await runAction(context, () => ref.read(apiProvider).createPresetBots());
              if (created != null) ref.invalidate(adminBotsProvider);
            },
          ),
          const SizedBox(height: 12),
          if (list.isEmpty)
            const Padding(
              padding: EdgeInsets.all(24),
              child: Text('Ботов пока нет — создайте своего или добавьте готовые характеры.', style: TextStyle(color: AppColors.muted)),
            ),
          for (final b in list)
            Padding(
              key: Key('bot-${b.id}'),
              padding: const EdgeInsets.only(bottom: 8),
              child: Panel(
                padding: const EdgeInsets.all(12),
                child: InkWell(
                  onTap: () => _edit(context, ref, b),
                  child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                    Row(children: [
                      Avatar(nickname: b.nickname.replaceFirst('Бот ', ''), color: b.avatarColor, photoId: b.avatarId, size: 40),
                      const SizedBox(width: 10),
                      Expanded(
                        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                          Text(b.nickname, style: heading(17, spacing: 0.5)),
                          Text('рейтинг ${b.rating} · партий ${b.games} · побед ${b.wins}${b.enabled ? '' : ' · выключен'}',
                              style: const TextStyle(fontSize: 12, color: AppColors.muted)),
                        ]),
                      ),
                      const Icon(Icons.chevron_right, color: AppColors.muted),
                    ]),
                    if (b.about.isNotEmpty) ...[
                      const SizedBox(height: 6),
                      Text(b.about, style: const TextStyle(fontSize: 13)),
                    ],
                    const SizedBox(height: 8),
                    _MiniSpectra(values: b.spectra),
                  ]),
                ),
              ),
            ),
        ]),
      ),
    );
  }

  Future<void> _edit(BuildContext context, WidgetRef ref, BotInfo? bot) async {
    final saved = await Navigator.of(context).push<BotInfo>(MaterialPageRoute(builder: (_) => BotEditorScreen(bot: bot)));
    if (saved != null) ref.invalidate(adminBotsProvider);
  }
}

/// Короткая сводка характера: полоски спектров.
class _MiniSpectra extends StatelessWidget {
  const _MiniSpectra({required this.values});

  final BotSpectra values;

  @override
  Widget build(BuildContext context) {
    final (m, s, c) = values.attentionPercent;
    final items = <(String, String, double?)>[
      ('смысл/форма/цвет', '$m/$s/$c', null),
      for (final sp in spectra) (sp.title.toLowerCase(), '', spectrumValue(values, sp.key)),
    ];
    return Wrap(spacing: 10, runSpacing: 6, children: [
      for (final (label, text, value) in items)
        SizedBox(
          width: 150,
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text(text.isEmpty ? label : '$label $text', style: const TextStyle(fontSize: 11, color: AppColors.muted)),
            if (value != null)
              Padding(
                padding: const EdgeInsets.only(top: 2),
                child: LinearProgressIndicator(value: value, minHeight: 4, borderRadius: BorderRadius.circular(2)),
              ),
          ]),
        ),
    ]);
  }
}

/// Редактор бота: имя, цвет, описание и спектры характера.
class BotEditorScreen extends ConsumerStatefulWidget {
  const BotEditorScreen({super.key, this.bot});

  final BotInfo? bot;

  @override
  ConsumerState<BotEditorScreen> createState() => _BotEditorScreenState();
}

class _BotEditorScreenState extends ConsumerState<BotEditorScreen> {
  late final _name = TextEditingController(text: widget.bot?.nickname.replaceFirst('Бот ', '') ?? '');
  late final _about = TextEditingController(text: widget.bot?.about ?? '');
  late BotSpectra _s = widget.bot?.spectra ?? BotSpectra(social: {for (final s in socialTraits) s.key: s.initial});
  late String _color = widget.bot?.avatarColor ?? avatarPalette.first;
  late bool _enabled = widget.bot?.enabled ?? true;
  late String _voice = widget.bot?.voice ?? '';
  late String _voiceRole = widget.bot?.voiceRole ?? '';
  late String _gender = widget.bot?.gender ?? '';
  bool _busy = false;

  /// Новое фото (уже обрезанное) или «убрать фото» — применяются при сохранении,
  /// чтобы у нового бота фото тоже можно было выбрать до создания.
  Uint8List? _newPhoto;
  bool _removePhoto = false;

  /// Новый бот уже создан, а фото не загрузилось — повторное «Сохранить» не плодит второго.
  String? _createdId;

  bool get _hasPhoto => _newPhoto != null || (widget.bot?.avatarId != null && !_removePhoto);

  Future<void> _pickPhoto() async {
    final picked = await ref.read(avatarPickerProvider)();
    if (picked == null || !mounted) return;
    final cropped = await ref.read(avatarCropperProvider)(context, picked.bytes);
    if (cropped == null || !mounted) return;
    setState(() {
      _newPhoto = cropped;
      _removePhoto = false;
    });
  }

  @override
  void dispose() {
    _name.dispose();
    _about.dispose();
    super.dispose();
  }

  Future<void> _save() async {
    if (_name.text.trim().length < 2) {
      ScaffoldMessenger.of(context).showSnackBar(const SnackBar(content: Text('Имя — хотя бы 2 буквы')));
      return;
    }
    setState(() => _busy = true);
    final api = ref.read(apiProvider);
    final saved = await runAction(context, () async {
      var bot = await api.saveBot(
        id: widget.bot?.id ?? _createdId,
        nickname: _name.text.trim(),
        color: _color,
        about: _about.text.trim(),
        spectra: _s,
        enabled: _enabled,
        voice: _voice,
        voiceRole: _voiceRole,
        gender: _gender,
      );
      _createdId = bot.id;
      final photo = _newPhoto;
      if (photo != null) {
        bot = await api.uploadBotAvatar(bot.id, photo, 'avatar.png');
      } else if (_removePhoto && bot.avatarId != null) {
        bot = await api.removeBotAvatar(bot.id);
      }
      return bot;
    });
    if (!mounted) return;
    setState(() => _busy = false);
    if (saved != null) Navigator.of(context).pop(saved);
  }

  Widget _slider(String key, String title, String low, String high, double value, ValueChanged<double> onChanged) => Padding(
        padding: const EdgeInsets.only(top: 10),
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Text(title, style: const TextStyle(fontWeight: FontWeight.w600)),
          Slider(key: Key('spectrum-$key'), value: value.clamp(0, 1), divisions: 20, onChanged: onChanged),
          Row(children: [
            Expanded(child: Text(low, style: const TextStyle(fontSize: 11, color: AppColors.muted))),
            const SizedBox(width: 8),
            Expanded(child: Text(high, textAlign: TextAlign.end, style: const TextStyle(fontSize: 11, color: AppColors.muted))),
          ]),
        ]),
      );

  @override
  Widget build(BuildContext context) {
    final (m, sh, c) = _s.attentionPercent;
    return Scaffold(
      appBar: AppBar(title: Text(widget.bot == null ? 'НОВЫЙ БОТ' : 'ХАРАКТЕР БОТА')),
      body: ListView(padding: pageInsets(context, bottom: 32), children: [
        TextField(
          key: const Key('bot-name'),
          controller: _name,
          maxLength: 16,
          decoration: const InputDecoration(labelText: 'Имя (к нему добавится «Бот»)', counterText: ''),
        ),
        const SizedBox(height: 8),
        TextField(
          key: const Key('bot-about'),
          controller: _about,
          maxLength: 300,
          maxLines: 2,
          decoration: const InputDecoration(labelText: 'Пара слов о характере — видно хосту в лобби'),
        ),
        const SizedBox(height: 8),
        Row(children: [
          Avatar(
            key: const Key('bot-avatar'),
            nickname: _name.text.isEmpty ? '?' : _name.text,
            color: _color,
            photoId: _removePhoto ? null : widget.bot?.avatarId,
            photoBytes: _newPhoto,
            size: 72,
            highlight: true,
          ),
          const SizedBox(width: 16),
          Expanded(
            child: Wrap(spacing: 8, runSpacing: 8, children: [
              OutlinedButton.icon(
                key: const Key('bot-photo-pick'),
                icon: const Icon(Icons.photo_library_outlined),
                label: Text(_hasPhoto ? 'Сменить фото' : 'Фото'),
                onPressed: _busy ? null : _pickPhoto,
              ),
              if (_hasPhoto)
                TextButton.icon(
                  key: const Key('bot-photo-remove'),
                  icon: const Icon(Icons.delete_outline),
                  label: const Text('Убрать'),
                  onPressed: _busy
                      ? null
                      : () => setState(() {
                            _newPhoto = null;
                            _removePhoto = true;
                          }),
                ),
            ]),
          ),
        ]),
        const SizedBox(height: 12),
        const Text('Цвет — если фото нет', style: TextStyle(fontSize: 12, color: AppColors.muted)),
        const SizedBox(height: 6),
        Wrap(spacing: 8, runSpacing: 8, children: [
          for (final col in avatarPalette)
            GestureDetector(
              onTap: () => setState(() => _color = col),
              child: Avatar(nickname: _name.text.isEmpty ? '?' : _name.text, color: col, size: 36, highlight: col == _color),
            ),
        ]),
        SwitchListTile(
          key: const Key('bot-enabled'),
          contentPadding: EdgeInsets.zero,
          title: const Text('Предлагать в лобби'),
          value: _enabled,
          onChanged: (v) => setState(() => _enabled = v),
        ),
        const Divider(),
        Text('ПОЛ', style: sectionLabel(size: 13)),
        const Text('Род, в котором бот говорит о себе («кидала», «уверена»). «По голосу» — как звучит его голос.',
            style: TextStyle(fontSize: 12, color: AppColors.muted)),
        const SizedBox(height: 6),
        GenderPicker(key: const Key('bot-gender'), value: _gender, unsetLabel: 'По голосу', onChanged: (g) => setState(() => _gender = g)),
        const Divider(),
        Text('ГОЛОС', style: sectionLabel(size: 13)),
        _VoicePicker(
          voice: _voice,
          role: _voiceRole,
          defaultVoice: widget.bot?.defaultVoice ?? '',
          onChanged: (voice, role) => setState(() {
            _voice = voice;
            _voiceRole = role;
          }),
        ),
        const Divider(),
        Text('КАК СМОТРИТ НА КАРТЫ', style: sectionLabel(size: 13)),
        Text('Смысл $m% · форма $sh% · цвет $c%', key: const Key('attention-total'), style: const TextStyle(fontSize: 13, color: AppColors.muted)),
        _slider('meaning', 'Смысл', 'не замечает', 'главное — что изображено', _s.meaning, (v) => setState(() => _s = _s.copyWith(meaning: v))),
        _slider('shape', 'Форма', 'не замечает', 'длинное к длинному, круглое к круглому', _s.shape, (v) => setState(() => _s = _s.copyWith(shape: v))),
        _slider('color', 'Цвет', 'не замечает', 'красное к красному', _s.color, (v) => setState(() => _s = _s.copyWith(color: v))),
        const Divider(height: 32),
        Text('ОТНОШЕНИЯ С ИГРОКАМИ', style: sectionLabel(size: 13)),
        const Text('Ожидания независимы от поведения самого бота. Эти настройки и причины симпатий видит только администратор.'),
        if (widget.bot != null)
          TextButton(onPressed: () => context.push('/profile/${widget.bot!.id}'), child: const Text('Посмотреть симпатии бота')),
        for (final sp in socialTraits)
          _slider(sp.key, sp.title, sp.low, sp.high, _s.social[sp.key] ?? sp.initial,
            (v) => setState(() => _s = _s.copyWith(social: {for (final s in socialTraits) s.key: _s.social[s.key] ?? s.initial, sp.key: v}))),
        const Divider(height: 32),
        Text('ХАРАКТЕР', style: sectionLabel(size: 13)),
        for (final sp in spectra)
          _slider(sp.key, sp.title, sp.low, sp.high, spectrumValue(_s, sp.key), (v) => setState(() => _s = withSpectrum(_s, sp.key, v))),
        const SizedBox(height: 20),
        FilledButton(
          key: const Key('bot-save'),
          onPressed: _busy ? null : _save,
          child: const Text('Сохранить'),
        ),
      ]),
    );
  }
}

/// Голос бота для озвучки: голос SpeechKit, интонация и проба.
class _VoicePicker extends ConsumerStatefulWidget {
  const _VoicePicker({required this.voice, required this.role, required this.defaultVoice, required this.onChanged});

  final String voice;
  final String role;
  final String defaultVoice;
  final void Function(String voice, String role) onChanged;

  @override
  ConsumerState<_VoicePicker> createState() => _VoicePickerState();
}

class _VoicePickerState extends ConsumerState<_VoicePicker> {
  late final Future<({bool enabled, List<VoiceOption> voices})> _voices = ref.read(apiProvider).botVoices();
  AudioPlayer? _player;
  bool _playing = false;

  @override
  void dispose() {
    _player?.dispose();
    super.dispose();
  }

  Future<void> _listen(String voice, String role) async {
    setState(() => _playing = true);
    try {
      final bytes = await ref.read(apiProvider).voiceSample(voice, role);
      final player = _player ??= AudioPlayer();
      await player.play(BytesSource(bytes, mimeType: 'audio/mpeg'));
    } finally {
      if (mounted) setState(() => _playing = false);
    }
  }

  @override
  Widget build(BuildContext context) => FutureBuilder(
        future: _voices,
        builder: (context, snap) {
          final data = snap.data;
          if (data == null) {
            return snap.hasError
                ? const Text('Голоса не загрузились', style: TextStyle(color: AppColors.muted))
                : const Padding(padding: EdgeInsets.all(8), child: LinearProgressIndicator());
          }
          final byId = {for (final v in data.voices) v.id: v};
          final auto = byId[widget.defaultVoice]?.label;
          final current = byId[widget.voice];
          final listenVoice = current?.id ?? widget.defaultVoice;
          return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            if (!data.enabled)
              const Padding(
                padding: EdgeInsets.only(bottom: 6),
                child: Text('Озвучка выключена на сервере (нет ключа SpeechKit) — голос сохранится и заработает, когда её включат.',
                    style: TextStyle(fontSize: 12, color: AppColors.muted)),
              ),
            DropdownButtonFormField<String>(
              key: const Key('bot-voice'),
              initialValue: current?.id ?? '',
              isExpanded: true,
              decoration: const InputDecoration(labelText: 'Голос'),
              items: [
                DropdownMenuItem(value: '', child: Text(auto == null ? 'Автоматически' : 'Автоматически ($auto)')),
                for (final v in data.voices)
                  DropdownMenuItem(value: v.id, child: Text('${v.label} · ${v.male ? 'мужской' : 'женский'}')),
              ],
              onChanged: (v) => widget.onChanged(v ?? '', ''),
            ),
            if (current != null && current.roles.length > 1)
              DropdownButtonFormField<String>(
                key: Key('bot-voice-role-${current.id}'),
                initialValue: current.roles.any((r) => r.id == widget.role) ? widget.role : current.roles.first.id,
                isExpanded: true,
                decoration: const InputDecoration(labelText: 'Интонация'),
                items: [for (final r in current.roles) DropdownMenuItem(value: r.id, child: Text(r.label))],
                onChanged: (r) => widget.onChanged(current.id, r ?? ''),
              ),
            Align(
              alignment: Alignment.centerLeft,
              child: TextButton.icon(
                key: const Key('bot-voice-listen'),
                icon: const Icon(Icons.play_arrow),
                label: Text(_playing ? 'Озвучиваю…' : 'Прослушать'),
                onPressed: !data.enabled || _playing || listenVoice.isEmpty
                    ? null
                    : () => runAction(context, () => _listen(listenVoice, current == null ? '' : widget.role)),
              ),
            ),
          ]);
        },
      );
}
