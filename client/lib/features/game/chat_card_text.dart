import 'package:flutter/material.dart';

import '../../core/texts.dart';
import '../../models/models.dart';
import '../../widgets/common.dart';

/// Resolve only public board/hint references. Keep the stored text readable for
/// quotes, older clients and references that cannot be resolved in this snapshot.
class ChatCardText extends StatelessWidget {
  const ChatCardText({super.key, required this.message, required this.parts, this.keyPrefix = 'chat-inline', this.mentions = const {}});

  /// Имена игроков → цвет: упоминание в тексте выделяется; упоминание меня — с подложкой.
  /// Ключ `null`-цвета не бывает; моё имя передаётся с цветом [mentionMe].
  final Map<String, Color> mentions;

  static const mentionMe = Color(0xFFFFC857);

  final ChatMessage message;
  /// Префикс ключей миниатюр: в чате и в разговоре под полем одна реплика видна дважды.
  final String keyPrefix;
  final List<({String text, String? cardId})> parts;

  static List<({String text, String? cardId})> parse(
    ChatMessage message,
    List<BoardRow> board,
    List<HintGroup> hints, {
    String? text,
    int? bodyStart,
    int contentStart = 0,
  }) {
    final body = message.spokenText ?? '';
    final visible = text ?? body;
    bodyStart ??= body.startsWith(visible) ? 0 : null;
    final parts = <({String text, String? cardId})>[];
    var end = 0;
    final refs = _refs(message, board, hints, visible);
    if (bodyStart != null) {
      final cards = {...message.cardIds, for (final r in board) ...r.cards, for (final h in hints) ...h.cards};
      for (final cue in message.cues) {
        final start = cue.offset + bodyStart;
        if (!cards.contains(cue.target) || start < contentStart || start >= visible.length || cue.offset < 0 || cue.offset >= body.length) continue;
        final word = _word.matchAsPrefix(body, cue.offset);
        if (word == null || !visible.startsWith(word[0]!, start)) continue;
        final end = start + word[0]!.length;
        if (refs.any((r) => start < r.end && end > r.start)) continue;
        refs.add((start: start, end: end, label: word[0]!, cardId: cue.target));
      }
    }
    // Older model lines sometimes gave an invented board address after a named clue.
    // A public gesture identifying that name takes precedence over the redundant address.
    for (final match in _coordinates.allMatches(visible)) {
      final r = int.tryParse(match[1]!);
      final c = int.tryParse(match[2]!);
      final named = refs.where((ref) => ref.end <= match.start &&
          _addressSuffix.hasMatch(visible.substring(ref.end, match.start)) &&
          (match[0]!.startsWith('(') || visible.substring(ref.end, match.start).contains('—'))).lastOrNull;
      if (named != null) {
        final i = refs.indexOf(named);
        final label = (named.label + visible.substring(named.end, match.start)).replaceFirst(RegExp(r'[\s—]+$'), '');
        refs[i] = (start: named.start, end: match.end, label: label, cardId: named.cardId);
      } else if (r != null && c != null && r < board.length && c < board[r].cards.length) {
        refs.add((start: match.start, end: match.end, label: T.category(board[r].category), cardId: board[r].cards[c]));
      }
    }
    refs.sort((a, b) => a.start.compareTo(b.start));
    for (final r in refs) {
      if (r.start < end) continue;
      parts.add((text: visible.substring(end, r.start), cardId: null));
      parts.add((text: r.label, cardId: r.cardId));
      end = r.end;
    }
    parts.add((text: visible.substring(end), cardId: null));
    return parts;
  }

  static final _word = RegExp(r'[а-яёa-z0-9-]+', caseSensitive: false);
  static final _coordinates = RegExp(r'(?<![а-яёa-z0-9])\(?ряд\s+(\d+)\s*,\s*карта\s+(\d+)\)?', caseSensitive: false);
  static final _addressSuffix = RegExp(r'^\s*(?:[а-яё-]+\s*){0,2}[»"]?\s*[—–-]?\s*$', caseSensitive: false);

  /// Где в тексте стоят названия карт, которые станут картинками (позиции в code units).
  /// Печать реплики перескакивает их целиком: картинка появляется сразу, а не «мотив 1» буквами.
  static List<({int start, int end})> cardSpans(ChatMessage message, List<BoardRow> board, List<HintGroup> hints, String text) =>
      [for (final r in _refs(message, board, hints, text)) (start: r.start, end: r.end)];

  static List<({int start, int end, String label, String cardId})> _refs(
      ChatMessage message, List<BoardRow> board, List<HintGroup> hints, String text) {
    // Карты по названию («место 2», «Подсказка р.1 №2») подставляются картинками в любой реплике.
    final pattern = RegExp(
      r'(?<![а-яёa-z])(подсказк(?:а|у|е|и|ой|ою)\s+р\.\s*(\d+)\s*№\s*(\d+)|(мотив(?:а|у|ом|е)?|мест(?:о|а|у|ом|е)|способ(?:а|у|ом|е)?|тайн(?:а|у|е|ы|ой|ою))(?:\s*[,—:]\s*(?:карт[ау]\s*)?|\s+)(\d+(?!\d)|один|два|три|четыре|пять|шесть|семь|перв[а-яё]*|втор[а-яё]*|трет[а-яё]*|четв[её]рт[а-яё]*|пят[а-яё]+|шест[а-яё]+|седьм[а-яё]*)|вот эт[оу]|(Зацепка))(?![а-яёa-z])',
      caseSensitive: false,
    );
    final refs = <({int start, int end, String label, String cardId})>[];
    for (final match in pattern.allMatches(text)) {
      String? cardId;
      var label = match[0]!;
      if (match[2] != null) {
        final round = int.tryParse(match[2]!);
        final index = (int.tryParse(match[3]!) ?? 0) - 1;
        for (final hint in hints) {
          if (hint.round == round && index >= 0 && index < hint.cards.length) {
            cardId = hint.cards[index];
            final word = match[0]!.split(RegExp(r'\s+')).first;
            label = round == 0 ? word.replaceFirst(RegExp('подсказк', caseSensitive: false), 'зацепк') : '$word из раунда $round';
            break;
          }
        }
      } else if (match[4] != null) {
        final index = (int.tryParse(match[5]!) ?? _number(match[5]!)) - 1;
        for (final row in board) {
          final category = T.categories[row.category]?.toLowerCase();
          if (category != null && match[4]!.toLowerCase().startsWith(category.substring(0, 4)) && index >= 0 && index < row.cards.length) {
            cardId = row.cards[index];
            label = match[4]!;
            break;
          }
        }
      } else if (match[6] != null) {
        // Первая улика Призрака: «Зацепка» в реплике — та же карта, что «Подсказка р.0 №1».
        for (final hint in hints) {
          if (hint.round == 0 && hint.cards.isNotEmpty) {
            cardId = hint.cards.first;
            label = match[6]!;
            break;
          }
        }
      } else {
        final index = message.cardNotes.indexWhere((n) => n.startsWith('кидал'));
        if (index >= 0 && index < message.cardIds.length) cardId = message.cardIds[index];
      }
      if (cardId == null) continue;
      refs.add((start: match.start, end: match.end, label: label, cardId: cardId));
    }
    return refs;
  }

  /// «мотив два», «место третье» — номер словом, как пишут люди.
  static int _number(String word) {
    const exact = {'один': 1, 'два': 2, 'три': 3, 'четыре': 4, 'пять': 5, 'шесть': 6, 'семь': 7};
    final w = word.toLowerCase();
    if (exact[w] case final n?) return n;
    for (final (prefix, n) in const [('перв', 1), ('втор', 2), ('трет', 3), ('четв', 4), ('пят', 5), ('шест', 6), ('седьм', 7)]) {
      if (w.startsWith(prefix)) return n;
    }
    return 0;
  }

  @override
  Widget build(BuildContext context) => Text.rich(
        TextSpan(children: [
          for (var i = 0; i < parts.length; i++) ...[
            ..._mentioned(parts[i].text + (parts[i].cardId == null ? '' : ' ')),
            if (parts[i].cardId case final cardId?)
              WidgetSpan(
                alignment: PlaceholderAlignment.middle,
                child: Padding(
                  padding: const EdgeInsets.symmetric(vertical: 3, horizontal: 2),
                  child: Semantics(
                    label: 'Карта: ${parts[i].text}. Открыть',
                    button: true,
                    child: Tooltip(
                      message: parts[i].text,
                      child: GestureDetector(
                        key: Key('$keyPrefix-${message.id}-$i'),
                        onTap: () => showCardZoom(context, cardId, caption: parts[i].text),
                        child: CardImage(cardId: cardId, size: 44, radius: 6),
                      ),
                    ),
                  ),
                ),
              ),
          ],
        ]),
        style: const TextStyle(fontSize: 14, height: 1.4),
      );

  /// Текст с выделенными упоминаниями игроков (длинные имена — первыми, чтобы «Бот Ватсон» не дробился).
  List<InlineSpan> _mentioned(String text) {
    if (mentions.isEmpty || text.isEmpty) return [TextSpan(text: text)];
    final names = mentions.keys.where((n) => n.trim().length > 1).toList()..sort((a, b) => b.length.compareTo(a.length));
    if (names.isEmpty) return [TextSpan(text: text)];
    final pattern = RegExp('(?<![а-яёa-z0-9])(${names.map(RegExp.escape).join('|')})(?![а-яёa-z0-9])', caseSensitive: false);
    final out = <InlineSpan>[];
    var end = 0;
    for (final m in pattern.allMatches(text)) {
      out.add(TextSpan(text: text.substring(end, m.start)));
      final key = mentions.keys.firstWhere((n) => n.toLowerCase() == m[0]!.toLowerCase(), orElse: () => m[0]!);
      final color = mentions[key] ?? mentionMe;
      final me = color == mentionMe;
      out.add(TextSpan(
        text: m[0],
        style: TextStyle(
          fontWeight: FontWeight.w700,
          color: me ? const Color(0xFF1B1405) : color,
          backgroundColor: me ? mentionMe : null,
        ),
      ));
      end = m.end;
    }
    out.add(TextSpan(text: text.substring(end)));
    return out;
  }
}
