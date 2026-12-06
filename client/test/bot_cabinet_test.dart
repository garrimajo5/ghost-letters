import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:ghost_letters/models/models.dart';

import 'support/fakes.dart';
import 'support/fixtures.dart';

/// Кабинет ботов (только админ) и выбор бота в лобби.
Future<TestApp> _start(WidgetTester tester, {required bool admin, User user = watson}) async {
  tester.view.physicalSize = const Size(1080, 2400);
  tester.view.devicePixelRatio = 2.625;
  addTearDown(tester.view.reset);
  final app = await TestApp.create(user: user);
  addTearDown(app.container.dispose);
  app.api.admin = admin;
  await tester.pumpWidget(app.widget);
  await tester.pumpAndSettle();
  return app;
}

void main() {
  Future<void> reveal(WidgetTester tester, String key, {double delta = 200}) async {
    final target = find.byKey(Key(key));
    await tester.scrollUntilVisible(target, delta, scrollable: find.byType(Scrollable).last);
    await tester.ensureVisible(target);
    // A newly revealed control may still have its old layout before this pump.
    await tester.pumpAndSettle();
  }

  testWidgets('администратор отключает генерацию и озвучку в настройках ботов', (tester) async {
    final app = await _start(tester, admin: true);
    await tester.tap(find.byIcon(Icons.more_horiz).first);
    await tester.pumpAndSettle();
    await tester.tap(find.text('Кабинет администратора'));
    await tester.pumpAndSettle();
    await tester.ensureVisible(find.text('Настройки'));
    await tester.tap(find.text('Настройки'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('OpenAI'));
    await tester.pumpAndSettle();
    expect(find.text('Яндекс'), findsNothing);
    await tester.tap(find.text('Без ИИ').last);
    await tester.pumpAndSettle();
    await tester.tap(find.text('Разрешить озвучку ботов'));
    await tester.tap(find.text('Сохранить настройки'));
    await tester.pumpAndSettle();
    expect(app.api.aiSettings['selected'], 'off');
    expect(app.api.aiSettings['voiceAllowed'], false);
  });

  testWidgets('не админ: пункта «Боты» в меню нет', (tester) async {
    await _start(tester, admin: false);

    await tester.tap(find.byIcon(Icons.more_horiz).first);
    await tester.pumpAndSettle();
    expect(find.text('Кабинет администратора'), findsNothing);
  });

  testWidgets('продвинутые: лор, характер и промпт сохраняются отдельно от обычных ботов', (tester) async {
    final app = await _start(tester, admin: true);
    app.api.profileList = [SummonedProfile.fromJson({'id': 's1', 'name': 'Ивра', 'voice': 'julia', 'voiceRole': 'neutral', 'lore': 'Помнит хор.',
      'character': 'Сдержанная.', 'prompt': 'Говори тихо.', 'systemPrompt': 'Ты Ивра. Помнит хор. Сдержанная. Говори тихо.',
      'dossier': [
        {'label': 'Имя', 'text': 'Ивра'},
        {'label': 'Краткая биография', 'text': 'Помнит хор.', 'editField': 'lore'},
        {'label': 'Характер и поведение', 'text': 'Сдержанная.', 'editField': 'character'},
        {'label': 'Тайна', 'text': 'Ждёт отзвука.'},
      ],
    })];
    await tester.tap(find.byIcon(Icons.more_horiz).first);
    await tester.pumpAndSettle();
    await tester.tap(find.text('Кабинет администратора'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Призванные'));
    await tester.pumpAndSettle();
    expect(find.byKey(const Key('bot-new')), findsNothing);
    await tester.tap(find.text('Ивра'));
    await tester.pumpAndSettle();
    expect(tester.widgetList<Image>(find.byType(Image)).any((i) => i.semanticLabel == 'Портрет Ивра'), isTrue);
    await tester.tap(find.byKey(const Key('bot-voice')));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Кирилл · мужской').last);
    await tester.pumpAndSettle();
    await tester.tap(find.byKey(const Key('bot-voice-role-kirill')));
    await tester.pumpAndSettle();
    await tester.tap(find.text('строго').last);
    await tester.pumpAndSettle();
    await tester.tap(find.byKey(const Key('bot-voice-listen')));
    await tester.pump();
    expect(app.api.named('voiceSample').single.$2, ['kirill', 'strict', 's1']);
    expect(app.api.profileList.single.voice, 'julia');
    await tester.drag(find.byType(ListView).last, const Offset(0, -350));
    await tester.pumpAndSettle();
    expect(find.widgetWithText(TextFormField, 'Краткая биография'), findsOneWidget);
    expect(find.widgetWithText(TextFormField, 'Характер и поведение'), findsOneWidget);
    expect(find.text('Ждёт отзвука.'), findsOneWidget);
    await tester.ensureVisible(find.widgetWithText(TextFormField, 'Промпт для сессии'));
    await tester.enterText(find.widgetWithText(TextFormField, 'Промпт для сессии'), 'Помни победителей.');
    await tester.ensureVisible(find.text('Сохранить'));
    await tester.tap(find.text('Сохранить'));
    await tester.pumpAndSettle();
    expect(app.api.profileList.single.prompt, 'Помни победителей.');
    expect(app.api.profileList.single.voice, 'kirill');
    expect(app.api.profileList.single.voiceRole, 'strict');
    expect(find.text('Ивра'), findsOneWidget);
    await tester.tap(find.text('Ивра'));
    await tester.pumpAndSettle();
    expect(find.text('строго'), findsOneWidget);
  });

  testWidgets('админ: готовые характеры, новый бот со спектрами', (tester) async {
    final app = await _start(tester, admin: true);

    await tester.tap(find.byIcon(Icons.more_horiz).first);
    await tester.pumpAndSettle();
    await tester.tap(find.text('Кабинет администратора'));
    await tester.pumpAndSettle();

    await tester.tap(find.byKey(const Key('bot-presets')));
    await tester.pumpAndSettle();
    expect(find.text('Бот Пуаро'), findsOneWidget);
    expect(find.text('Бот Коломбо'), findsOneWidget);

    await tester.tap(find.byKey(const Key('bot-new')));
    await tester.pumpAndSettle();
    await tester.enterText(find.byKey(const Key('bot-name')), 'Холмс');
    expect(find.text('Смысл 50% · форма 25% · цвет 25%'), findsOneWidget);
    await reveal(tester, 'spectrum-influence');
    await tester.drag(find.byKey(const Key('spectrum-influence')), const Offset(-600, 0));
    await tester.pumpAndSettle();
    // Двигаем «Риск» до конца вправо — «блефует и обвиняет в лоб».
    await reveal(tester, 'spectrum-risk');
    await tester.drag(find.byKey(const Key('spectrum-risk')), const Offset(600, 0));
    await tester.pumpAndSettle();
    // Строгость ассоциаций влево до конца — «одной уликой проверил всё связанное».
    await reveal(tester, 'spectrum-strictness', delta: -200);
    expect(find.text('Строгость ассоциаций'), findsOneWidget);
    await tester.drag(find.byKey(const Key('spectrum-strictness')), const Offset(-600, 0));
    await tester.pumpAndSettle();
    await reveal(tester, 'spectrum-memory');
    await tester.drag(find.byKey(const Key('spectrum-memory')), const Offset(-600, 0));
    await tester.pumpAndSettle();
    await reveal(tester, 'spectrum-details');
    await tester.drag(find.byKey(const Key('spectrum-details')), const Offset(600, 0));
    await tester.pumpAndSettle();
    await reveal(tester, 'spectrum-secondaryMeanings');
    await tester.drag(find.byKey(const Key('spectrum-secondaryMeanings')), const Offset(600, 0));
    await tester.pumpAndSettle();
    await reveal(tester, 'bot-save');
    await tester.tap(find.byKey(const Key('bot-save')));
    await tester.pumpAndSettle();

    final saved = app.api.named('saveBot').single.$2;
    expect(saved[1], 'Холмс');
    expect((saved[2] as BotSpectra).risk, 1.0);
    expect((saved[2] as BotSpectra).social['influence'], 0.0);
    expect((saved[2] as BotSpectra).strictness, 0.0);
    expect((saved[2] as BotSpectra).memory, 0.0);
    expect((saved[2] as BotSpectra).details, 1.0);
    expect(BotSpectra.fromJson((saved[2] as BotSpectra).toJson()).secondaryMeanings, 1.0);
    expect(BotSpectra.fromJson((saved[2] as BotSpectra).toJson()).details, 1.0);
    expect((saved[2] as BotSpectra).toJson()['strictness'], 0.0, reason: 'уходит на сервер');
    await tester.scrollUntilVisible(find.text('Бот Холмс'), 200,
        scrollable: find.descendant(of: find.byType(ListView), matching: find.byType(Scrollable)).first);
    expect(find.text('Бот Холмс'), findsOneWidget, reason: 'вернулись в кабинет, список обновлён');
  });

  testWidgets('лобби: хост выбирает бота с характером', (tester) async {
    final app = await _start(tester, admin: false, user: host);
    app.api.botList = const [
      BotInfo(id: 'p1', nickname: 'Бот Пуаро', avatarColor: '#5C7C99', about: 'Смысл прежде всего', spectra: BotSpectra(), enabled: true),
      BotInfo(id: 'p2', nickname: 'Бот Коломбо', avatarColor: '#E57F4F', about: 'Рискует', spectra: BotSpectra(), enabled: false),
    ];
    app.realtime.lobby = lobby();
    app.api.lobbyResult = lobby();
    app.go('/lobby/l1');
    await tester.pumpAndSettle();

    await tester.ensureVisible(find.byKey(const Key('add-bot')));
    await tester.tap(find.byKey(const Key('add-bot')));
    await tester.pumpAndSettle();

    expect(find.text('Смысл прежде всего'), findsOneWidget);
    expect(find.text('Бот Коломбо'), findsNothing, reason: 'выключенного не предлагаем');
    await tester.tap(find.byKey(const Key('bot-p1')));
    await tester.pumpAndSettle();

    expect(app.api.named('addBot').single.$2, ['l1', 'p1']);
    // Шторка остаётся открытой: позванный пропал из списка, можно позвать ещё одного (случайного) и закрыть.
    expect(find.byKey(const Key('bot-p1')), findsNothing);
    await tester.tap(find.byKey(const Key('bot-random')));
    await tester.pumpAndSettle();
    expect(app.api.named('addBot').length, 2);
    await tester.tap(find.byKey(const Key('bot-done')));
    await tester.pumpAndSettle();
    expect(find.byKey(const Key('bot-random')), findsNothing);
  });

  testWidgets('админ приглашает Призванную из отдельного раздела лобби', (tester) async {
    final app = await _start(tester, admin: true, user: host);
    app.api.summoned = [
      BotCard.fromJson({'id': 'lida', 'nickname': 'Бот Лида', 'avatarColor': '#555372', 'avatarId': 'portrait-lida', 'advanced': true}),
    ];
    app.realtime.lobby = lobby();
    app.api.lobbyResult = lobby();
    app.go('/lobby/l1');
    await tester.pumpAndSettle();
    await tester.ensureVisible(find.byKey(const Key('add-bot')));
    await tester.tap(find.byKey(const Key('add-bot')));
    await tester.pumpAndSettle();
    expect(find.text('ПРИЗВАННЫЕ · ИИ'), findsOneWidget);
    expect(find.byKey(const Key('avatar-photo-portrait-lida')), findsOneWidget);
    await tester.tap(find.byKey(const Key('bot-lida')));
    await tester.pumpAndSettle();
    expect(app.api.named('addBot').single.$2, ['l1', 'lida']);
  });

  testWidgets('админ ставит фото боту: обрезка, превью, загрузка при сохранении; можно убрать', (tester) async {
    final app = await _start(tester, admin: true);
    app.api.botList = const [
      BotInfo(id: 'p1', nickname: 'Бот Пуаро', avatarColor: '#5C7C99', about: '', spectra: BotSpectra(), enabled: true),
    ];
    app.go('/admin/bots');
    await tester.pumpAndSettle();

    await tester.tap(find.text('Бот Пуаро'));
    await tester.pumpAndSettle();
    expect(find.byKey(const Key('bot-photo-remove')), findsNothing, reason: 'фото ещё нет');
    await tester.tap(find.byKey(const Key('bot-photo-pick')));
    await tester.pumpAndSettle();
    expect(find.byKey(const Key('avatar-photo-local')), findsOneWidget, reason: 'превью до сохранения');
    expect(app.api.named('uploadBotAvatar'), isEmpty, reason: 'загружаем только по «Сохранить»');

    await reveal(tester, 'bot-save');
    await tester.tap(find.byKey(const Key('bot-save')));
    await tester.pumpAndSettle();
    expect(app.api.named('uploadBotAvatar').single.$2, ['p1', 4, 'avatar.png']);
    expect(find.byKey(const Key('avatar-photo-photo-p1')), findsOneWidget, reason: 'в списке кабинета — фото');

    await tester.tap(find.text('Бот Пуаро'));
    await tester.pumpAndSettle();
    await tester.tap(find.byKey(const Key('bot-photo-remove')));
    await tester.pumpAndSettle();
    await reveal(tester, 'bot-save');
    await tester.tap(find.byKey(const Key('bot-save')));
    await tester.pumpAndSettle();
    expect(app.api.named('removeBotAvatar').single.$2, ['p1']);
    expect(find.byKey(const Key('avatar-photo-photo-p1')), findsNothing);
  });

  testWidgets('новый бот: фото выбрано до создания — загружается после', (tester) async {
    final app = await _start(tester, admin: true);
    app.go('/admin/bots');
    await tester.pumpAndSettle();

    await tester.tap(find.byKey(const Key('bot-new')));
    await tester.pumpAndSettle();
    await tester.enterText(find.byKey(const Key('bot-name')), 'Холмс');
    await tester.tap(find.byKey(const Key('bot-photo-pick')));
    await tester.pumpAndSettle();
    await reveal(tester, 'bot-save');
    await tester.tap(find.byKey(const Key('bot-save')));
    await tester.pumpAndSettle();

    final created = app.api.botList.single;
    expect(app.api.named('uploadBotAvatar').single.$2.first, created.id);
    expect(created.avatarId, isNotNull);
  });

  testWidgets('кабинет фраз: только админ; фразу можно сразу проиграть голосом бота той же манеры и запретить', (tester) async {
    final guest = await _start(tester, admin: true);
    tester.view.physicalSize = const Size(1280, 1200);
    tester.view.devicePixelRatio = 1;
    await tester.pumpAndSettle();
    await tester.tap(find.byIcon(Icons.more_horiz).first);
    await tester.pumpAndSettle();
    await tester.tap(find.text('Кабинет администратора'));
      await tester.pumpAndSettle();
      await tester.ensureVisible(find.text('Фразы'));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Фразы'));
    await tester.pumpAndSettle();
    expect(find.text('Ну короче, {card} — это оно!'), findsOneWidget);
    expect(find.text('Кажется, {player} темнит'), findsOneWidget);

    await tester.tap(find.byKey(const Key('phrase-play-ph1')));
    await tester.pumpAndSettle();
    expect(guest.api.named('playPhrase').last.$2, ['ph1', null], reason: 'бот той же манеры — на выбор сервера');
    expect(find.text('Пуаро: «Ну короче, клетка — это оно!»'), findsOneWidget);

    await tester.tap(find.byKey(const Key('phrase-speaker-ph1-b2')));
    await tester.pumpAndSettle();
    await tester.tap(find.byKey(const Key('phrase-play-ph1')));
    await tester.pumpAndSettle();
    expect(guest.api.named('playPhrase').last.$2, ['ph1', 'b2']);
    expect(find.text('Марпл: «Ну короче, клетка — это оно!»'), findsOneWidget);

    await tester.tap(find.byKey(const Key('phrase-manner-Calm')));
    await tester.pumpAndSettle();
    expect(find.text('Ну короче, {card} — это оно!'), findsNothing);

    await tester.tap(find.byKey(const Key('phrase-block-ph2')));
    await tester.pumpAndSettle();
    expect(guest.api.named('blockPhrase').single.$2, ['ph2', true]);

    // Проба голоса любым текстом: видно, как прозвучало после пересказа и что было бы в чате.
    await tester.tap(find.byKey(const Key('phrase-manner-all')));
    await tester.pumpAndSettle();
    await reveal(tester, 'probe-play');
    expect(find.byKey(const Key('rephrase-status')), findsOneWidget);
    await tester.enterText(find.byKey(const Key('probe-text')), 'Мотив два — оно.');
    await tester.tap(find.byKey(const Key('probe-bot-b2')));
    await tester.pumpAndSettle();
    await tester.tap(find.byKey(const Key('probe-play')));
    await tester.pumpAndSettle();
    expect(guest.api.named('tryPhrase').single.$2, ['Мотив два — оно.', 'b2']);
    expect(find.text('Пуаро: «Ну, Мотив два — оно.»'), findsOneWidget);
    expect(find.text('В чате было бы: «Мотив два — оно.»'), findsOneWidget);

    // Статус пересказа — под заголовком; нажатие — что сделать, если выключен.
    expect(find.text('Генерация выключена'), findsOneWidget);
    await tester.tap(find.byKey(const Key('rephrase-status')));
    await tester.pumpAndSettle();
    expect(find.byKey(const Key('rephrase-details')), findsOneWidget);
  });
}
