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
          for (final row in (review['board'] as List).cast<Json>())
            ListTile(contentPadding: EdgeInsets.zero, title: Text(T.category(row['category'] as String)),
                subtitle: Text('Истина — ${name(row['cards'][row['truth']])}. Выбор стола — ${row['vote'] == null ? 'нет' : name(row['cards'][row['vote']])}.')),
          for (final hint in (review['hints'] as List).cast<Json>())
            Text('${hint['round'] == 0 ? 'Зацепка' : 'Раунд ${hint['round']}'} · ${(hint['cards'] as List).isEmpty ? 'нет открытых писем' : (hint['cards'] as List).map(name).join(', ')}'),
          const Divider(),
          for (final m in (review['messages'] as List).cast<Json>())
            Padding(padding: const EdgeInsets.symmetric(vertical: 6), child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text('Раунд ${m['round']} · ${m['author']} · ${T.role(m['role'] as String)}', style: const TextStyle(fontWeight: FontWeight.bold)),
              SelectableText((m['text'] as String).isEmpty ? 'Сообщение без текста' : m['text'] as String),
              for (var i = 0; i < (m['cards'] as List).length; i++)
                Text('${name(m['cards'][i])}${i < (m['notes'] as List).length ? ' · ${m['notes'][i]}' : ''}'),
            ])),
        ],
      ]),
    );
  }
}
