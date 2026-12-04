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
  }) {
    text ??= message.spokenText ?? '';
    final parts = <({String text, String? cardId})>[];
    var end = 0;
    for (final r in _refs(message, board, hints, text)) {
      parts.add((text: text.substring(end, r.start), cardId: null));
      parts.add((text: r.label, cardId: r.cardId));
      end = r.end;
    }
    parts.add((text: text.substring(end), cardId: null));
    return parts;
  }

  /// Где в тексте стоят названия карт, которые станут картинками (позиции в code units).
  /// Печать реплики перескакивает их целиком: картинка появляется сразу, а не «мотив 1» буквами.
  static List<({int start, int end})> cardSpans(ChatMessage message, List<BoardRow> board, List<HintGroup> hints, String text) =>
      [for (final r in _refs(message, board, hints, text)) (start: r.start, end: r.end)];

  static List<({int start, int end, String label, String cardId})> _refs(
      ChatMessage message, List<BoardRow> board, List<HintGroup> hints, String text) {
    // Карты по названию («место 2», «Подсказка р.1 №2») подставляются картинками в любой реплике.
    final pattern = RegExp(
      r'(?<![а-яёa-z])(Подсказка р\.(\d+) №(\d+)|(мотив|место|способ|тайн[ау])(?:\s*[,—:]\s*(?:карт[ау]\s*)?|\s+)(\d+(?!\d)|один|два|три|четыре|пять|шесть|семь|перв[а-яё]*|втор[а-яё]*|трет[а-яё]*|четв[её]рт[а-яё]*|пят[а-яё]+|шест[а-яё]+|седьм[а-яё]*)|вот эт[оу]|(Зацепка))(?![а-яёa-z])',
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
            label = round == 0 ? 'Зацепка' : 'Подсказка р.$round';
            break;
          }
        }
      } else if (match[4] != null) {
        final index = (int.tryParse(match[5]!) ?? _number(match[5]!)) - 1;
        for (final row in board) {
          final word = match[4]!.toLowerCase().startsWith('тайн') ? 'тайна' : match[4]!.toLowerCase();
          if (T.categories[row.category]?.toLowerCase() == word && index >= 0 && index < row.cards.length) {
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
