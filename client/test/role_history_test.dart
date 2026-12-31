import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:ghost_letters/features/bots/game_review_screen.dart';

void main() {
  testWidgets('Role review separates recalculated beliefs from actual votes', (tester) async {
    await tester.pumpWidget(const MaterialApp(
      home: Scaffold(
        body: SingleChildScrollView(
          child: RoleHistoryPanel(entries: [
            {
              'observer': 'Пуаро', 'target': 'Ватсон', 'stage': 'Обсуждение',
              'round': 1, 'black': .72, 'reconstructed': true,
              'reasons': ['Не объяснил письмо'],
            },
            {
              'observer': 'Федя', 'target': 'Марпл', 'stage': 'Голос за арест',
              'round': 4, 'reasons': ['Первый тур'],
            },
          ]),
        ),
      ),
    ));
    await tester.tap(find.text('Кого подозревали и почему'));
    await tester.pumpAndSettle();
    expect(find.textContaining('Пересчёт'), findsOneWidget);
    expect(find.textContaining('72%'), findsOneWidget);
    expect(find.text('Не объяснил письмо'), findsOneWidget);
    await tester.tap(find.text('Федя'));
    await tester.pumpAndSettle();
    expect(find.textContaining('Пересчёт'), findsNothing);
    expect(find.text('Голос за арест'), findsOneWidget);
    expect(find.text('Марпл'), findsOneWidget);
    expect(find.textContaining('72%'), findsNothing);
  });
}
