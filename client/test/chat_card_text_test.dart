import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:ghost_letters/features/game/chat_card_text.dart';
import 'package:ghost_letters/models/models.dart';
import 'package:ghost_letters/widgets/common.dart';

ChatMessage message(String text, {bool annotated = true}) => ChatMessage.fromJson({
      'id': 'm', 'channel': 'public', 'authorId': 'bot', 'kind': 'text',
      'text': text, 'cardIds': ['orig_1'], 'cardNotes': annotated ? ['кидал эту'] : <String>[],
      'createdAt': '2026-10-09T12:00:00Z', 'round': 1,
    });

const board = [BoardRow('Motive', ['orig_2']), BoardRow('Method', ['orig_3'])];
const hints = [HintGroup(1, ['orig_4'])];

void main() {
  test('ссылка Ивры в падеже показывает карту способа и четвёртое письмо раунда', () {
    const text = 'К способу 3, подтверждённому подсказкой р.1 №4.';
    final parts = ChatCardText.parse(message(text), const [BoardRow('Method', ['a', 'b', 'crab'])],
        const [HintGroup(1, ['c', 'd', 'e', 'seahorse'])]);
    expect(parts.where((p) => p.cardId != null).toList(), [
      (text: 'способу', cardId: 'crab'),
      (text: 'подсказкой из раунда 1', cardId: 'seahorse'),
    ]);
  });

  test('названное письмо важнее придуманного адреса на поле', () {
    const line = 'Солнечные часы — ряд 1, карта 0. Второй выбор (ряд 0, карта 0).';
    final m = ChatMessage(id: 'old', channel: 'public', authorId: 'bot', kind: 'text', text: line,
      cardIds: const [], cues: const [(target: 'orig_4', offset: 0, atMs: null)], createdAt: DateTime(2026), round: 1);
    final parts = ChatCardText.parse(m, board, hints);
    expect(parts.map((p) => p.cardId).whereType<String>(), ['orig_4','orig_2']);
    expect(parts.map((p) => p.text).join(), 'Солнечные часы. Второй выбор Мотив.');
  });
  test('проверки, варианты формулировок, версия и подсказки ссылаются на верные карты', () {
    final m = message('Моё письмо — вот это. Проверял: мотив 1.\n'
        '• мотив 1 — по деталям: цветок. Версия: Способ — карта 1.\n'
        'Ставлю на способ, карта 1. По-моему, Способ: 1.\n'
        'Подсказка р.1 №1 → способ 1. Связная версия: мотив 1; способ 1.');
    final parts = ChatCardText.parse(m, board, hints);
    expect(parts.map((p) => p.cardId).whereType<String>(),
        ['orig_1', 'orig_2', 'orig_2', 'orig_3', 'orig_3', 'orig_3', 'orig_4', 'orig_3', 'orig_2', 'orig_3']);
    expect(parts.map((p) => p.text).join(), isNot(contains('карта 1')));
    expect(m.text, contains('карта 1'), reason: 'цитата сохраняет исходный читаемый текст');
  });

  test('позиции названий карт — чтобы печать вставляла картинку целиком', () {
    const text = 'Проверял: мотив 1, а не место 3.';
    final spans = ChatCardText.cardSpans(message(text), board, hints, text);
    expect(spans.map((s) => text.substring(s.start, s.end)), ['мотив 1']);
  });

  test('«Зацепка» в реплике — карта первой улики Призрака', () {
    final parts = ChatCardText.parse(message('Зацепка → мотив 1: цветы.'), board, const [HintGroup(0, ['orig_9']), ...hints]);
    expect(parts.map((p) => p.cardId).whereType<String>(), ['orig_9', 'orig_2']);
    // Без зацепки на столе слово остаётся текстом.
    expect(ChatCardText.parse(message('Зацепка'), board, hints).single.cardId, isNull);
  });

  test('неизвестные ссылки и обычные сообщения остаются текстом', () {
    for (final text in ['мотив 0; место 9; Подсказка р.9 №1', 'мотив 999999999999999999999999', 'мотив 1abc']) {
      final parts = ChatCardText.parse(message(text), board, hints);
      expect(parts.map((p) => p.text).join(), text);
      expect(parts.every((p) => p.cardId == null), isTrue);
    }
    // Карта по названию подставляется и без заметок к реплике.
    expect(ChatCardText.parse(message('мотив 1', annotated: false), board, hints).map((p) => p.cardId).whereType<String>(), ['orig_2']);
  });

  testWidgets('миниатюры помещаются в узкий текст и открываются нажатием', (tester) async {
    final m = message('Проверял: мотив 1 — по деталям: цветок.\nВерсия: способ 1.');
    await tester.pumpWidget(MaterialApp(home: Scaffold(body: Center(child: SizedBox(
      width: 200,
      child: ChatCardText(message: m, parts: ChatCardText.parse(m, board, hints)),
    )))));
    await tester.pumpAndSettle();
    expect(find.byType(CardImage), findsNWidgets(2));
    expect(tester.takeException(), isNull);
    await tester.tap(find.byKey(const Key('chat-inline-m-1')));
    await tester.pumpAndSettle();
    expect(find.byType(CardImage), findsNWidgets(3));
    expect(tester.takeException(), isNull);
  });

  test('номер словом и «тайну» после предлога — тоже картинкой', () {
    const wide = [BoardRow('Motive', ['m1', 'm2', 'm3', 'm4', 'm5']), BoardRow('Secret', ['s1', 's2', 's3'])];
    final parts = ChatCardText.parse(message('Хм, мотив пять похоже правда. Ставлю на тайну 2, а мотив второй — нет.', annotated: false), wide, hints);
    expect(parts.map((p) => p.cardId).whereType<String>(), ['m5', 's2', 'm2']);
    expect(parts.map((p) => p.text).join(), contains('тайну'));
  });
}
