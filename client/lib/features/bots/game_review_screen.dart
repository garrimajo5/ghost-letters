import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import '../../core/api.dart';
import '../../core/texts.dart';
import '../../models/models.dart';
import '../../widgets/common.dart';

class GameReviewScreen extends ConsumerStatefulWidget {
  const GameReviewScreen({super.key, this.code});
  final String? code;

  @override
  ConsumerState<GameReviewScreen> createState() => _GameReviewState();
}

class _GameReviewState extends ConsumerState<GameReviewScreen> {
  late final _code = TextEditingController(text: widget.code);
  Json? _review;
  bool _loading = false;

  @override
  void initState() {
    super.initState();
    if (widget.code?.isNotEmpty == true) {
      WidgetsBinding.instance.addPostFrameCallback((_) { if (mounted) _load(); });
    }
  }

  @override
  void dispose() {
    _code.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    final id = _code.text.trim();
    if (_loading || id.isEmpty) return;
    setState(() { _loading = true; _review = null; });
    final data = await runAction(context, () => ref.read(apiProvider).labReplay(id));
    if (mounted) setState(() { _loading = false; _review = data; });
  }

  @override
  Widget build(BuildContext context) {
    final review = _review;
    final names = (review?['names'] as Map?)?.cast<String, String>() ?? {};
    String name(Object? id) => names[id] ?? id.toString();
    return Scaffold(
      appBar: AppBar(title: const Text('Разбор партии')),
      body: ListView(padding: pageInsets(context, max: 900, bottom: 32), children: [
        TextField(controller: _code, enabled: !_loading, onSubmitted: (_) => _load(),
            decoration: InputDecoration(labelText: 'Полный код завершённой партии',
                suffixIcon: IconButton(tooltip: 'Открыть партию', onPressed: _loading ? null : _load, icon: const Icon(Icons.search)))),
        if (_loading) const LinearProgressIndicator(),
        if (review != null) ...[
          const SizedBox(height: 16),
          Text('${T.sides[review['winner']] ?? review['winner']} · угадано рядов ${review['correctRows']} из ${(review['board'] as List).length}'),
          if (review['roleHistory'] case final List roles when roles.isNotEmpty)
            RoleHistoryPanel(key: ObjectKey(roles), entries: roles.cast<Json>()),
          if (review['speechLog'] case final List events)
            ExpansionTile(
              title: const Text('Журнал отказов ИИ'),
              children: [
                if (events.isEmpty) const ListTile(title: Text('Записей об отказах нет')),
                for (final event in events.cast<Json>())
                  ListTile(
                    title: Text('${event['bot']} · раунд ${event['round']} · ${_actions[event['action']] ?? event['action']}'),
                    subtitle: SelectableText([
                      TimeOfDay.fromDateTime(DateTime.parse(event['at'] as String).toLocal()).format(context),
                      _stages[event['stage']] ?? event['stage'],
                      if ((event['attempt'] as int) > 0) 'попытка ${event['attempt']}',
                      _reason(event['reason'] as String),
                      'реплика ${(event['turn'] as String).split('-').first}',
                    ].join(' · ')),
                  ),
              ],
            ),
          for (final row in (review['board'] as List).cast<Json>())
            Padding(padding: const EdgeInsets.symmetric(vertical: 8), child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text(T.category(row['category'] as String)),
              Wrap(spacing: 8, runSpacing: 4, children: [
                for (var i = 0; i < (row['cards'] as List).length; i++)
                  SizedBox(width: 84, child: Column(children: [
                    CardImage(cardId: row['cards'][i] as String, size: 52),
                    Text(name(row['cards'][i]), textAlign: TextAlign.center),
                    if (i == row['truth']) const Text('Истина', style: TextStyle(fontWeight: FontWeight.bold)),
                    if (i == row['vote']) const Text('Выбор стола'),
                  ])),
              ]),
            ])),
          for (final hint in (review['hints'] as List).cast<Json>())
            Text('${hint['round'] == 0 ? 'Зацепка' : 'Раунд ${hint['round']}'} · ${(hint['cards'] as List).isEmpty ? 'нет открытых писем' : (hint['cards'] as List).map(name).join(', ')}'),
          const Divider(),
          for (final m in (review['messages'] as List).cast<Json>())
            Padding(padding: const EdgeInsets.symmetric(vertical: 6), child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text('Раунд ${m['round']} · ${TimeOfDay.fromDateTime(DateTime.parse(m['at'] as String).toLocal()).format(context)} · ${m['author']} · ${T.role(m['role'] as String)}', style: const TextStyle(fontWeight: FontWeight.bold)),
              SelectableText((m['text'] as String).isEmpty ? 'Сообщение без текста' : m['text'] as String),
              for (var i = 0; i < (m['cards'] as List).length; i++)
                Row(children: [
                  CardImage(cardId: m['cards'][i] as String, size: 32),
                  const SizedBox(width: 6),
                  Expanded(child: Text('${name(m['cards'][i])}${i < (m['notes'] as List).length ? ' · ${_note(m, i, name)}' : ''}')),
                ]),
            ])),
        ],
      ]),
    );
  }

  String _note(Json message, int index, String Function(Object?) name) {
    final note = message['notes'][index] as String;
    final ref = RegExp(r':(\d+)$').firstMatch(note);
    if (ref == null) return note;
    final source = int.parse(ref.group(1)!);
    return source < (message['cards'] as List).length
        ? '${note.substring(0, ref.start)} (${name(message['cards'][source])})' : note.substring(0, ref.start);
  }

  String _reason(String code) {
    final label = ChatMessage.failureLabel(code);
    return label == code ? code : '$label ($code)';
  }

  static const _actions = {
    'retry_generation': 'повтор генерации', 'retry_review': 'повтор проверки',
    'fallback': 'переход на заготовку', 'recovered': 'ответ принят', 'use_verified': 'выбрана проверенная реплика',
  };
  static const _stages = {
    'archive': 'из истории чата', 'generation': 'генерация', 'validation': 'проверка игры', 'review': 'проверка моделью',
  };
}

class RoleHistoryPanel extends StatefulWidget {
  const RoleHistoryPanel({super.key, required this.entries});
  final List<Json> entries;

  @override
  State<RoleHistoryPanel> createState() => _RoleHistoryState();
}

class _RoleHistoryState extends State<RoleHistoryPanel> {
  String? _observer;

  @override
  Widget build(BuildContext context) {
    final observers = widget.entries.map((e) => e['observer'] as String).toSet();
    final observer = _observer ?? observers.first;
    final entries = widget.entries.where((e) => e['observer'] == observer);
    final rounds = entries.map((e) => e['round'] as int).toSet().toList()..sort();
    return ExpansionTile(
      title: const Text('Кого подозревали и почему'),
      subtitle: const Text('Версии о ролях по раундам'),
      expandedCrossAxisAlignment: CrossAxisAlignment.start,
      childrenPadding: const EdgeInsets.only(bottom: 12),
      children: [
        const Text('Чьими глазами смотреть'),
        Wrap(spacing: 6, children: [
          for (final name in observers)
            ChoiceChip(
              label: Text(name),
              selected: name == observer,
              onSelected: (_) => setState(() => _observer = name),
            ),
        ]),
        if (entries.any((e) => e['black'] != null))
          Text(entries.any((e) => e['reconstructed'] == true)
              ? 'Пересчёт по данным каждого раунда. В этой партии оценки не записывались. Процент показывает, насколько бот подозревает игрока в игре за чёрных.'
              : 'Оценки бота в момент решения. Процент показывает, насколько бот подозревал игрока в игре за чёрных.')
        else
          const Text('Здесь видны публичные заявления и решения игрока.'),
        for (final round in rounds)
          ExpansionTile(
            key: ValueKey((observer, round)),
            initiallyExpanded: round == rounds.first,
            tilePadding: EdgeInsets.zero,
            title: Text(round == 0 ? 'До первого раунда' : 'Раунд $round'),
            expandedCrossAxisAlignment: CrossAxisAlignment.start,
            children: [
              for (final stage in entries.where((e) => e['round'] == round).map((e) => e['stage']).toSet()) ...[
                Text('$stage', style: Theme.of(context).textTheme.titleSmall),
                for (final e in entries.where((e) => e['round'] == round && e['stage'] == stage))
                  ListTile(
                    contentPadding: EdgeInsets.zero,
                    title: Text([
                      e['target'] as String,
                      if (e['role'] != null) T.role(e['role'] as String)
                      else if (e['black'] case final num odds) 'чёрные · ${(100 * odds).round()}%',
                    ].join(' — ')),
                    subtitle: Text((e['reasons'] as List).join('\n')),
                  ),
              ],
            ],
          ),
      ],
    );
  }
}
