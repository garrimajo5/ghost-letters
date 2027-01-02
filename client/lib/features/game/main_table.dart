part of 'game_screen.dart';

/// Новый стол по наброску владельца. Боком: меню слева сверху, лесенка подсказок
/// по рядам, поле с вертикальными подписями (Тайна, Мотив, Способ, Место), справа
/// игроки, главная кнопка и чат, снизу веер руки. Вертикально — игроки сверху,
/// кнопка и чат под веером. Ход партии (панель) открывается глазиком на месте стола;
/// выбор карт и игроков при этом сохраняется — он хранится в экране партии.
class _MainTable extends StatefulWidget {
  const _MainTable({required this.screen, this.seance = false});

  final GameScreenState screen;

  /// Сборка «Досье»: спиритический сеанс — круглый стол, сектора подсказок, игроки по кругу.
  final bool seance;

  @override
  State<_MainTable> createState() => _MainTableState();
}

class _MainTableState extends State<_MainTable> {
  /// null — по фазе: панель сама открывается там, где действие только в ней.
  bool? _panel;
  String? _phase;
  final _say = _Say();
  late final _typing = _Typing(screen);
  bool _emoji = false;
  bool _dragging = false;

  GameScreenState get screen => widget.screen;

  @override
  void initState() {
    super.initState();
    _say.addListener(_refresh);
    _typing.sync(initial: true);
    _typing.addListener(_refresh);
    screen.chatChanges.addListener(_chat);
    screen.chatChanges.addListener(_refresh);
    screen.reactionChanges.addListener(_refresh);
  }

  void _chat() => _typing.sync();

  void _refresh() {
    if (mounted) setState(() {});
  }

  @override
  void dispose() {
    screen.chatChanges.removeListener(_refresh);
    screen.chatChanges.removeListener(_chat);
    _typing.dispose();
    screen.reactionChanges.removeListener(_refresh);
    _say.dispose();
    super.dispose();
  }

  // Охота на Свидетеля видна всем: панель показывает, кого ищет команда Убийцы.
  static bool _panelPhase(GameView v) => v.can('RevealHints') ||
      const {'VoteTie', 'Hunt', 'BlackmailerHunt', 'AwardNomination', 'AwardVoting', 'Finished'}.contains(v.phase);

  bool _panelOpen(GameView v) => _panel ?? _panelPhase(v);

  void _toggle(GameView v) => setState(() => _panel = !_panelOpen(v));

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    if (_phase != v.phase) {
      _phase = v.phase;
      _panel = null;
      _say.reset();
      _typing.reset();
    }
    _say.vanished = {
      for (final l in v.me?.letters ?? const <MyLetter>[]) ...[
        if (l.revealed == false) l.cardId,
        if (l.revealed != null)
          if (screen.marks[l.cardId]?.claim case final String claim)
            if (!v.hints.any((h) => h.cards.contains(claim))) claim,
      ],
    };
    final size = MediaQuery.sizeOf(context);
    final landscape = size.width > size.height;
    final night = v.phase == 'Night' && (v.can('ChooseTruth') || v.can('TeamSuggest'));
    final open = _panelOpen(v);
    final stage = v.finale?.currentStage;
    final suspectVote = stage != null && !stage.isRow;
    final seance = widget.seance;
    // Сеанс на телефоне боком: веер и кнопки — поверх нижнего края, как у основного стола (иначе на круг и поле
    // остаётся полэкрана).
    final compactSeance = seance && landscape && size.height < 560;
    final overlay = landscape && (!seance || compactSeance);
    final fanStrip = (size.height * 0.17).clamp(50.0, 130.0) * .75;
    final board = suspectVote
        ? _SuspectBoard(screen: screen)
        : _TableArea(screen: screen, landscape: landscape, say: _say, staircase: !seance, typing: _typing,
            maxCard: seance ? (compactSeance ? 90 : 130) : 260, fanOverlay: compactSeance ? true : null);
    final Widget center;
    if (open && v.can('RevealHints') && _panel == null) {
      // Призрак выбирает подсказки, глядя на стол: письма сверху, под ними — поле с истинными уликами.
      center = LayoutBuilder(builder: (context, box) => Column(children: [
            ConstrainedBox(
              constraints: BoxConstraints(maxHeight: box.maxHeight * 0.42),
              child: SingleChildScrollView(
                key: const Key('main-panel'),
                controller: screen._scroll,
                padding: const EdgeInsets.fromLTRB(12, 4, 12, 4),
                child: KeyedSubtree(key: screen._panelKey, child: ActionPanel(screen: screen)),
              ),
            ),
            Expanded(child: board),
          ]));
    } else if (open) {
      center = _panelView(v);
    } else if (!seance) {
      center = board;
    } else {
      final circle = _SeanceCircle(screen: screen);
      center = landscape
          // Большой экран: круг и поле рядом, по центру, в спокойном масштабе — как в прототипе.
          ? LayoutBuilder(builder: (context, box) {
              final side = [box.maxHeight - (compactSeance ? fanStrip : 0), box.maxWidth * .45, 560.0].reduce((a, b) => a < b ? a : b).floorToDouble();
              return Center(
                child: ConstrainedBox(
                  constraints: const BoxConstraints(maxWidth: 1360),
                  child: Row(crossAxisAlignment: CrossAxisAlignment.center, children: [
                    SizedBox(width: side, height: side, child: circle),
                    const SizedBox(width: 16),
                    Expanded(child: SizedBox(height: box.maxHeight, child: board)),
                  ]),
                ),
              );
            })
          : LayoutBuilder(builder: (context, box) {
              final side = (box.maxHeight * 0.44 < box.maxWidth ? box.maxHeight * 0.44 : box.maxWidth).floorToDouble();
              return Column(children: [
                SizedBox(height: side, child: circle),
                Expanded(child: board),
              ]);
            });
    }
    final hand = v.me != null;
    // Большой экран: веер крупнее, чтобы рука не терялась внизу.
    final fanHeight = landscape ? (size.height * 0.17).clamp(50.0, 130.0) : 84.0;
    final dropCenter = _dropZone(v, center);
    return ScrollConfiguration(
      // Никаких полос прокрутки: ленты листаются пальцем или мышью.
      behavior: ScrollConfiguration.of(context).copyWith(scrollbars: false, dragDevices: PointerDeviceKind.values.toSet()),
      child: Scaffold(
        key: Key(seance ? 'seance-table' : 'main-table'),
        backgroundColor: seance ? _SeanceColors.bg : night ? AppColors.night : AppColors.bg,
        body: SafeArea(
          child: Stack(children: [
            Positioned.fill(child: Column(children: [
            const ConnectionBanner(),
            _TopBar(screen: screen, panelOpen: open, seance: seance, onEye: () => _toggle(v)),
            if (seance && !compactSeance)
              Expanded(child: dropCenter)
            else if (overlay)
              // Веер и кнопки лежат поверх стола: под картами виден стол, а не отдельная полоса (стол листается).
              Expanded(
                child: Stack(children: [
                  Positioned.fill(
                    child: seance ? dropCenter : Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                      Expanded(child: dropCenter),
                      // Справа — игроки; кнопка хода и чат — внизу у веера (эмодзи теперь — карта в руке).
                      SizedBox(
                        width: _sideWidth(size),
                        child: Padding(padding: EdgeInsets.only(bottom: fanHeight * .7), child: _PlayersColumn(screen: screen)),
                      ),
                    ]),
                  ),
                  Positioned(
                    left: 0,
                    right: 0,
                    bottom: 0,
                    child: // В итогах карт на руке нет (только эмодзи) — веер узкий, а строке хода с длинной подписью — вся ширина.
              Row(crossAxisAlignment: CrossAxisAlignment.end, children: [
                if (isFinale(v))
                  SizedBox(
                    width: fanHeight * 1.3 + 40,
                    child: hand
                        ? _Fan(
                            screen: screen,
                            say: _say,
                            onEmoji: () => setState(() => _emoji = !_emoji),
                            onDrag: (on) => setState(() => _dragging = on),
                            height: fanHeight,
                          )
                        : SizedBox(height: fanHeight),
                  )
                else
                Expanded(
                  child: hand
                      ? _Fan(
                          screen: screen,
                          say: _say,
                          onEmoji: () => setState(() => _emoji = !_emoji),
                          onDrag: (on) => setState(() => _dragging = on),
                          height: fanHeight,
                        )
                      : SizedBox(height: fanHeight),
                ),
                if (isFinale(v))
                  Expanded(
                    child: Padding(
                      padding: const EdgeInsets.fromLTRB(6, 4, 8, 8),
                      child: _Actions(screen: screen, row: true, onStatus: () => setState(() => _panel = true)),
                    ),
                  )
                else
                SizedBox(
                  width: _sideWidth(size),
                  child: Padding(
                    padding: const EdgeInsets.fromLTRB(6, 4, 8, 8),
                    child: _Actions(screen: screen, onStatus: () => setState(() => _panel = true)),
                  ),
                ),
              ]),
                  ),
                ]),
              )
            else ...[
              _PlayersRow(screen: screen),
              Expanded(child: dropCenter),
            ],
            if (hand && !overlay)
              _Fan(
                screen: screen,
                say: _say,
                onEmoji: () => setState(() => _emoji = !_emoji),
                onDrag: (on) => setState(() => _dragging = on),
                height: fanHeight,
              ),
            if (!overlay)
              Padding(
                padding: const EdgeInsets.fromLTRB(12, 4, 12, 10),
                child: _Actions(screen: screen, row: true, onStatus: () => setState(() => _panel = true)),
              ),
            ])),
            // Эмодзи проплывают по столу снизу вверх и не мешают нажатиям.
            Positioned.fill(child: IgnorePointer(child: _FlyingReactions(screen: screen))),
            // Выбор эмодзи — прямо над картой-смайликом (может перекрыть стол — это нестрашно).
            if (_emoji)
              Positioned(
                left: overlay && isFinale(v) ? 8 : null,
                right: overlay && isFinale(v) ? null : overlay ? _sideWidth(size) + 8 : 8,
                bottom: fanHeight + (!overlay ? 70 : 0) - 6,
                child: _EmojiBar(screen: screen, onClose: () => setState(() => _emoji = false)),
              ),
          ]),
        ),
      ),
    );
  }

  /// Что сделает карта, вытащенная из веера на стол; null — сейчас сыграть нечего.
  String? _dropLabel(GameView v) {
    if (_say.active) return 'Кидал эту';
    if (v.can('SendLetter')) return lettersPerPlayer(v) > 1 && screen.selectedHand.isEmpty ? 'Первое письмо' : 'Отправить письмо';
    if (v.can('GiveFirstClue')) return 'Выложить зацепку';
    if (v.can('Discard')) return 'Сбросить карту';
    return null;
  }

  void _played(GameView v, String card) {
    if (_say.active) {
      if (!_say.isSource(card)) _say.pick(card, hint: false);
      return;
    }
    if (_dropLabel(v) == null) return;
    final limit = v.can('SendLetter') ? lettersPerPlayer(v) : 1;
    if (!screen.selectedHand.contains(card)) _toggleHand(screen, card, limit);
    // Набрали нужное число карт — ход сделан той же кнопкой, что и внизу.
    if (screen.selectedHand.length == limit) ActionPanel.cta(screen)?.onPressed?.call();
  }

  Widget _dropZone(GameView v, Widget child) => DragTarget<String>(
        // Карта-эмодзи не играется: её «вытаскивают» ради реакции.
        onWillAcceptWithDetails: (d) => d.data != _FanState._emojiId && _dropLabel(v) != null,
        onAcceptWithDetails: (d) => _played(v, d.data),
        builder: (context, candidates, _) {
          final over = candidates.isNotEmpty;
          final label = _dropLabel(v);
          return Stack(children: [
            Positioned.fill(child: child),
            // Пока карту тянут, посреди стола — куда её нести: почтовый ящик, мусорка, зацепка.
            if ((_dragging || over) && label != null)
              Positioned.fill(
                child: IgnorePointer(
                  child: AnimatedContainer(
                    key: over ? const Key('drop-zone') : const Key('drop-hint'),
                    duration: const Duration(milliseconds: 150),
                    margin: const EdgeInsets.all(6),
                    decoration: BoxDecoration(
                      color: AppColors.bg.withValues(alpha: over ? .55 : .35),
                      borderRadius: BorderRadius.circular(16),
                      border: Border.all(color: AppColors.amber.withValues(alpha: over ? 1 : .5), width: over ? 3 : 2),
                    ),
                    alignment: Alignment.center,
                    child: Column(mainAxisSize: MainAxisSize.min, children: [
                      AnimatedScale(
                        duration: const Duration(milliseconds: 150),
                        scale: over ? 1.15 : 1,
                        child: Icon(_dropIcon(v), key: Key('drop-icon-${_dropIcon(v).codePoint}'), size: 96,
                            color: over ? AppColors.amberLight : AppColors.amber.withValues(alpha: .8)),
                      ),
                      const SizedBox(height: 6),
                      Text(label, style: heading(20, color: AppColors.amberLight, spacing: 1)),
                    ]),
                  ),
                ),
              ),
          ]);
        },
      );

  IconData _dropIcon(GameView v) {
    if (_say.active) return Icons.record_voice_over_outlined;
    if (v.can('SendLetter')) return Icons.markunread_mailbox_outlined;
    if (v.can('Discard')) return Icons.delete_outline;
    if (v.can('GiveFirstClue')) return Icons.style_outlined;
    return Icons.pan_tool_outlined;
  }

  Widget _panelView(GameView v) => ListView(
        key: const Key('main-panel'),
        controller: screen._scroll,
        // Снизу запас: последние строки прокручиваются выше кнопок и веера, ничего не закрыто.
        padding: const EdgeInsets.fromLTRB(12, 4, 12, 120),
        children: [
          KeyedSubtree(key: screen._panelKey, child: ActionPanel(screen: screen)),
          TableStatements(screen: screen),
          if (v.me != null && v.me!.letters.isNotEmpty && !isFinale(v)) ...[
            const SizedBox(height: 10),
            _MyLetters(screen: screen),
          ],
        ],
      );
}

/// Верхняя строка: меню слева, раунд и фаза, таймер, глазик «стол / ход партии» всегда на одном месте.
class _TopBar extends StatelessWidget {
  const _TopBar({required this.screen, required this.panelOpen, required this.onEye, this.seance = false});

  final GameScreenState screen;
  final bool panelOpen;
  final bool seance;
  final VoidCallback onEye;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final mine = needsMe(v);
    final killerNight = v.phase == 'Night' && (v.can('ChooseTruth') || v.can('TeamSuggest'));
    return Padding(
      padding: const EdgeInsets.fromLTRB(4, 2, 4, 2),
      child: Row(children: [
        PopupMenuButton<String>(
          key: const Key('main-menu'),
          tooltip: 'Меню партии',
          icon: const Icon(Icons.menu, color: AppColors.muted),
          onSelected: (value) async {
            switch (value) {
              case 'leave-viewing':
                await runAction(context, () async {
                  await screen.ref.read(apiProvider).leaveLobby(screen.lobbyId!);
                  if (context.mounted) context.go('/');
                });
              case 'home':
                context.go('/');
              case 'audio':
                SoundSettingsSheet.show(context);
              case 'settings':
                screen.editSettings();
              case 'rules':
                context.push('/rules');
              case 'zoom':
                screen.setZoomed(true);
              case 'view':
                screen.setSeance(!seance);
              case 'big':
                screen.setBigBoard(!screen.bigBoard);
              case 'close':
                if (await confirmCloseGame(context, hasResult: v.finale?.result != null) && context.mounted) {
                  final closed = await runAction(context, () async {
                    await screen.ref.read(apiProvider).closeGame(v.gameId);
                    return true;
                  });
                  if (closed == true && context.mounted) context.go('/');
                }
            }
          },
          itemBuilder: (_) => [
            if (v.me == null && screen.lobbyId != null)
              const PopupMenuItem(value: 'leave-viewing', key: Key('menu-leave-viewing'), child: Text('Завершить просмотр')),
            const PopupMenuItem(value: 'audio', child: Text('Звук и музыка')),
            if (screen.isHost) const PopupMenuItem(value: 'settings', child: Text('Раунды, темп и таймеры')),
            if (v.board.isNotEmpty) const PopupMenuItem(value: 'zoom', child: Text('Стол крупно')),
            PopupMenuItem(value: 'view', key: const Key('menu-view'), child: Text(seance ? 'Вид: основной стол' : 'Вид: спиритический сеанс')),
            if (v.board.isNotEmpty && !seance)
              PopupMenuItem(value: 'big', key: const Key('menu-big'), child: Text(screen.bigBoard ? 'Поле целиком на экране' : 'Поле крупно, листать свайпом')),
            const PopupMenuItem(value: 'rules', child: Text('Правила')),
            // Партия с одними ботами — можно закрыть, не доигрывая.
            if (v.me != null && v.phase != 'Finished' && v.players.every((p) => p.id == v.me!.id || screen.isBot(p.id)))
              const PopupMenuItem(value: 'close', key: Key('menu-close-game'), child: Text('Закрыть партию')),
            const PopupMenuItem(value: 'home', child: Text('На главную')),
          ],
        ),
        Text(
          seance
              ? (v.round <= 0 ? 'СЕАНС' : MediaQuery.sizeOf(context).width >= 700
                  ? 'СЕАНС · РАУНД ${v.round} ИЗ ${v.totalRounds}' : 'СЕАНС · ${v.round}/${v.totalRounds}')
              : v.round > 0 ? 'Р. ${v.round}/${v.totalRounds}' : 'ПАРТИЯ',
          key: const Key('round'),
          style: heading(15, spacing: 1),
        ),
        const SizedBox(width: 8),
        Expanded(
          child: Align(
            alignment: Alignment.centerLeft,
            child: Container(
            key: const Key('phase-pill'),
            padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 4),
            decoration: BoxDecoration(
              color: killerNight ? AppColors.red : (mine ? AppColors.amber : AppColors.surface2),
              borderRadius: BorderRadius.circular(99),
            ),
            child: Text(
              v.me == null
                  ? 'Режим зрителя'
                  : mine ? 'Ваш ход · ${myTurnPhase(v)}' : (v.phase == 'Night' ? nightWaiting : T.shortPhase(v.phase)),
              maxLines: 1,
              overflow: TextOverflow.ellipsis,
              style: TextStyle(fontSize: 12, color: mine && !killerNight ? AppColors.onAmber : AppColors.text),
            ),
          ),
          ),
        ),
        Countdown(deadline: screen._snap!.deadline),
        IconButton(
          key: const Key('main-eye'),
          tooltip: panelOpen ? 'Показать стол' : 'Ход партии',
          icon: Icon(panelOpen ? Icons.visibility_outlined : Icons.list_alt, color: panelOpen ? AppColors.amber : AppColors.muted),
          onPressed: onEye,
        ),
      ]),
    );
  }
}

/// Лесенка подсказок слева и поле: подсказка раунда стоит на высоте своего ряда
/// (зацепка — Тайна, р. 1 — Мотив, р. 2 — Способ, р. 3 — Место), следующие ниже.
class _TableArea extends StatelessWidget {
  const _TableArea({required this.screen, required this.landscape, required this.say, this.staircase = true, this.typing, this.maxCard = 260, this.fanOverlay});

  /// Веер лежит поверх нижнего края стола (боком): поле считаем без этой полосы. По умолчанию — у основного стола.
  final bool? fanOverlay;

  /// Предел размера карты поля (на сеансе поле скромнее — главное место у круга).
  final double maxCard;

  final GameScreenState screen;
  final bool landscape;
  final _Say say;
  final _Typing? typing;

  ChatMessage? get _current {
    if (!const {'Discussion', 'Voting', 'VoteTie'}.contains(screen.view!.phase)) return null;
    final typed = typing?.current;
    // Допечатанная чужая реплика уступает строку, когда слово перешло ко мне.
    if (typed != null && typed.round == screen.view!.round && (typing!.busy || !_myFloorFree(screen))) return typed;
    return _statement(screen);
  }

  /// Лесенка подсказок слева; на сеансе подсказки — в секторах круга.
  final bool staircase;

  /// Связи карты в показе: цвета рамки и номера улик (номера — когда улик несколько: цвета похожи, номер — нет).
  /// У каждой улики свой цвет (первая — зелёная), карты поля — цветами указавших на них улик; исключённая — красная.
  /// Работает и во время своего показа, и для чужой реплики.
  ({List<Color> colors, List<int> numbers}) _linksOf(String id, ChatMessage? statement) {
    final colors = <Color>[];
    final numbers = <int>[];
    void add(Color c, [int? n]) {
      if (!colors.contains(c)) colors.add(c);
      if (n != null && !numbers.contains(n)) numbers.add(n);
    }
    if (say.active) {
      final many = say.sources.length > 1;
      final k = say.sources.indexOf(id);
      if (k >= 0) add(linkColor(k), many ? k + 1 : null);
      final m = say.marks[id];
      if (m != null) {
        final (green, link) = m;
        if (!green) add(AppColors.redBright);
        if (link >= 0) add(green || many ? linkColor(link) : AppColors.redBright, many ? link + 1 : null);
        if (green && link < 0) add(AppColors.believed);
      }
      return (colors: colors, numbers: numbers);
    }
    if (statement == null) return (colors: colors, numbers: numbers);
    final sources = [for (var i = 0; i < statement.cardIds.length; i++) if (theorySource(statement.noteFor(i) ?? '')) i];
    final many = sources.length > 1;
    for (var i = 0; i < statement.cardIds.length; i++) {
      if (statement.cardIds[i] != id || !statement.showsCard(i)) continue;
      if (typing?.current?.id == statement.id && !typing!.isRevealed(i)) continue;
      final note = statement.noteFor(i) ?? '';
      final k = sources.indexOf(i);
      if (k >= 0) {
        add(linkColor(k), many ? k + 1 : null);
        continue;
      }
      // noteFor убирает «:N» — номер улики читаем из исходной заметки.
      final raw = i < statement.cardNotes.length ? statement.cardNotes[i] : '';
      final link = RegExp(r':(\d+)$').firstMatch(raw);
      // Без «:N» карта ни с какой уликой не связана — это просто версия говорящего.
      final n = link != null ? int.parse(link[1]!) : -1;
      final linked = n >= 0 && n < sources.length;
      if (theoryNegative(note)) {
        add(AppColors.redBright);
        if (many && linked) add(linkColor(n), n + 1);
      } else {
        add(linked ? linkColor(n) : AppColors.believed, many && linked ? n + 1 : null);
      }
    }
    return (colors: colors, numbers: numbers);
  }

  /// Нажатие на карту поля в своё слово: показ начинается сам. Без выбранной улики или своего письма —
  /// это просто версия («Выдвинуть версию»); связать с письмом — выбрать его слева в строке показа.
  void _tapBoard(GameView v, String id) {
    if (!say.active) say.start();
    say.cycle(id);
  }

  /// Отметка карты поля: свой показ (пока не отправлен) или последнее заявление говорящего.
  Color? _mark(String id, ChatMessage? statement) {
    if (say.active) {
      final m = say.marks[id];
      return m == null ? null : (m.$1 ? AppColors.believed : AppColors.redBright);
    }
    if (statement == null) return null;
    final i = statement.cardIds.indexOf(id);
    if (i < 0 || !statement.showsCard(i)) return null;
    // Подсветка — когда реплика до карты дошла.
    if (typing?.current?.id == statement.id && !typing!.isRevealed(i)) return null;
    final note = statement.noteFor(i) ?? '';
    if (theorySource(note)) return null;
    return theoryNegative(note) ? AppColors.redBright : AppColors.believed;
  }

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final rows = v.board.isEmpty ? 4 : v.board.length;
    final columns = v.board.isEmpty ? 5 : v.board.first.cards.length;
    final hintCards = staircase ? v.hints.fold<int>(1, (m, h) => h.cards.length > m ? h.cards.length : m).clamp(1, 2) : 0;
    return LayoutBuilder(builder: (context, box) {
      const gap = _Board.gap;
      // Вертикально улики Призрака — полосой под полем (ниже — разговор), сбоку — столбиком слева.
      final below = !landscape && staircase;
      final side = below ? 0 : hintCards;
      // Ширина: подсказки сбоку (до двух карт по 0.8) + подпись + столбцы поля.
      final labels = staircase && !below ? _HintStep.labelWidth : 0.0;
      final byWidth = (box.maxWidth - 16 - _Board.verticalLabel - gap * columns - (side * 3 + 6) - labels) / (columns + side * 0.8);
      final stage = v.finale?.currentStage;
      final voting = stage != null && stage.isRow && const {'Voting', 'VoteTie'}.contains(v.phase);
      // Вертикально под полем много места: там идёт разговор — пузырями, как в мессенджере.
      final dialog = !landscape && staircase && const {'Discussion', 'Voting', 'VoteTie'}.contains(v.phase);
      // На большом экране строка разговора (реплики, показ на столе, голосование) крупнее — вместе с полем.
      final k = _SayStrip.scaleFor(MediaQuery.sizeOf(context));
      final stripHeight = voting || say.active || (!dialog && _current != null) || _canSay(v) ? _SayStrip.height * k : 0.0;
      // Все ряды — в высоту без прокрутки и вертикально тоже: на сеансе под кругом места мало, и четвёртый ряд уходил вниз.
      // С разговором поле берёт две трети высоты под строкой, разговор — треть (см. flex ниже).
      // Боком веер лежит поверх нижнего края стола: поле считаем без этой полосы (кроме сеанса — там веер отдельно).
      final fanOver = landscape && (fanOverlay ?? staircase) ? (MediaQuery.sizeOf(context).height * 0.17).clamp(50.0, 130.0) * .75 : 0.0;
      final usable = dialog ? (box.maxHeight - stripHeight) * 2 / 3 : box.maxHeight - stripHeight - fanOver;
      final byHeight = box.maxHeight.isFinite ? (usable - 12 - (below ? 10 : 0)) / (rows + (below ? 0.75 : 0)) - gap : double.infinity;
      final card = (byWidth < byHeight ? byWidth : byHeight).clamp(28.0, maxCard).floorToDouble();
      // Подпись ступеньки ~14 dp — карта подсказки умещается в высоту ряда.
      // Подсказки почти в рост ряда, подпись раунда — поверх карты: ступеньки идут вплотную.
      final hint = (card * (below ? 0.75 : 0.8)).clamp(0.0, 120.0).floorToDouble();
      final hintsWidth = staircase && !below ? hintCards * (hint + 3) + 6 + labels : 0.0;
      final order = _Board.tableOrder(v);
      final statement = voting ? null : _current;
      // Меня спросили — строка с ответами; вопрос про ряд — ряд подсвечен, нажатие на карту в нём — ответ.
      // Переспрос бота про название карты ждёт ответа и тогда, когда слово уже перешло.
      final asked = !voting && !say.active ? _askedMe(screen, say) : null;
      final ask = asked != null && (asked.alias != null || _canSpeakNow(v)) ? asked : null;
      final strip = voting || say.active || (!dialog && statement != null) || _canSay(v);
      // Боком поле крупнее экрана: листается свайпом в обе стороны, подсказки — всегда видны слева.
      // Листаемое поле крупнее экрана — только когда карты мелкие (телефон боком); иначе поле целиком и по центру.
      final pan = landscape && staircase && screen.bigBoard && card < 110;
      // Крупнее экрана — только на телефоне, где карты мелкие; на большом экране поле целиком влезает по высоте.
      final fieldCard = pan ? (card * 1.4).floorToDouble() : card;
      final Widget hintsColumn = SizedBox(
            width: hintsWidth,
            child: Column(crossAxisAlignment: CrossAxisAlignment.end, children: [
              // Подсказки раунда относятся ко всему столу, а не к ряду: столбик вплотную, без сетки поля.
              for (final group in v.hints)
                Padding(
                  padding: const EdgeInsets.only(bottom: 7),
                  child: SizedBox(
                    height: _HintStep.lines(group, hintCards) * (hint + 3) - 3,
                    child: _HintStep(screen: screen, say: say, hint: group, size: hint, perRow: hintCards, links: (id) => _linksOf(id, statement)),
                  ),
                ),
              if (v.vanishedCount > 0)
                Padding(
                  padding: const EdgeInsets.only(top: 4, right: 4),
                  child: Text('исчезло ×${v.vanishedCount}', key: const Key('main-vanished'), style: const TextStyle(fontSize: 10, color: AppColors.dim)),
                ),
              if (burnedClaims(screen).isNotEmpty) Padding(padding: const EdgeInsets.only(top: 4), child: _BurnedButton(screen: screen)),
            ]),
          );
      final Widget field = SizedBox(
            width: _Board.verticalLabel + (fieldCard + gap) * columns + 1,
            child: _Board(
              screen: screen,
              maxCard: fieldCard,
              order: order,
              vertical: true,
              focusRow: voting ? stage.row : ask?.row,
              reveal: v.truth != null && const {'AwardNomination', 'AwardVoting', 'Finished'}.contains(v.phase),
              decorate: (id, child) {
                // Итоговое голосование — без рамок версий: голос свой, а не за чьё-то заявление.
                final color = voting ? null : _mark(id, statement);
                // На сеансе исключённая карта — тёмно-красная вуаль с крестом, как в прототипе.
                Widget out = color == null
                    ? child
                    : !staircase && color == AppColors.redBright
                    ? Stack(key: Key('say-mark-$id'), children: [
                        child,
                        Positioned.fill(
                          child: IgnorePointer(
                            child: Container(
                              margin: const EdgeInsets.all(2),
                              decoration: BoxDecoration(color: const Color(0x66B0261E), borderRadius: BorderRadius.circular(9)),
                              child: const Center(child: Icon(Icons.close, color: Colors.white, size: 26)),
                            ),
                          ),
                        ),
                      ])
                    : () {
                        final l = _linksOf(id, statement);
                        return _LinkBorder(key: Key('say-mark-$id'), colors: l.colors.ifEmpty(color), numbers: l.numbers, child: child);
                      }();
                // Чья отметка: портрет говорящего на карте, пока его слово (видно, кто её связал или отклонил).
                // В голосовании портрет убираем: голос — свой, а не за последнюю версию.
                if (!voting && !say.active && statement != null && color != null) {
                  final a = statement.authorId;
                  out = Stack(clipBehavior: Clip.none, children: [
                    out,
                    Positioned(
                      left: 2,
                      bottom: 2,
                      child: IgnorePointer(
                        child: Container(
                          key: Key('say-who-$id'),
                          decoration: BoxDecoration(shape: BoxShape.circle, border: Border.all(color: color, width: 1.5)),
                          child: Avatar(nickname: screen.nick(a), color: screen.colorOf(a), photoId: screen.photoOf(a), size: (fieldCard * .3).clamp(16, 26).toDouble()),
                        ),
                      ),
                    ),
                  ]);
                }
                // Показ на столе: нажатие — зелёная («улика указывает»), ещё раз — красная («не эта»), ещё — снять.
                // Своё слово: нажатия по полю сразу собирают показ (без кнопки «Показать»); удержание — приблизить.
                if (ask?.alias != null && (ask!.row == null || v.board[ask.row!].cards.contains(id))) {
                  out = GestureDetector(
                    key: Key('alias-pick-$id'),
                    onTap: () => _answerAlias(context, screen, ask.q, id),
                    onLongPress: () => MarkSheet.show(context, screen, id),
                    child: out,
                  );
                } else if (ask?.row case final row? when v.board[row].cards.contains(id)) {
                  out = GestureDetector(
                    key: Key('ask-pick-$id'),
                    onTap: () => _answerRow(context, screen, ask!.q, row, id),
                    onLongPress: () => MarkSheet.show(context, screen, id),
                    child: out,
                  );
                } else if (say.active || _canSpeakNow(v)) {
                  out = GestureDetector(
                    onTap: () => _tapBoard(v, id),
                    onLongPress: () => MarkSheet.show(context, screen, id),
                    child: out,
                  );
                }
                return typing?.focus == id ? DecoratedBox(key: Key('speech-focus-$id'), position: DecorationPosition.foreground,
                    decoration: BoxDecoration(border: Border.all(color: color ?? AppColors.ice, width: 3), borderRadius: BorderRadius.circular(9)), child: out) : out;
              },
            ),
            );
      // Поле приближается двумя пальцами (щипком) прямо за столом; отпустили почти в исходный размер — вернулось.
      final board = _PinchBoard(child: pan
          ? Row(key: const Key('main-board'), crossAxisAlignment: CrossAxisAlignment.start, children: [
              SingleChildScrollView(padding: EdgeInsets.fromLTRB(4, 2, 4, 8 + fanOver / .75), child: hintsColumn),
              Expanded(
                child: SingleChildScrollView(
                  key: const Key('main-board-pan'),
                  // Снизу запас под веер: последний ряд можно поднять над картами руки.
                  padding: EdgeInsets.fromLTRB(0, 2, 8, 8 + fanOver / .75),
                  child: SingleChildScrollView(scrollDirection: Axis.horizontal, child: field),
                ),
              ),
            ])
          : SingleChildScrollView(
        key: const Key('main-board'),
        padding: const EdgeInsets.fromLTRB(4, 2, 8, 8),
        child: Column(mainAxisSize: MainAxisSize.min, children: [
        Row(mainAxisAlignment: MainAxisAlignment.center, crossAxisAlignment: CrossAxisAlignment.start, children: [
          // Подсказок больше, чем влезает рядом с полем, — своя вертикальная прокрутка, поле стоит на месте.
          if (staircase && !below)
            ConstrainedBox(
              constraints: BoxConstraints(maxHeight: rows * (fieldCard + gap) + 8),
              child: SingleChildScrollView(key: const Key('hints-scroll'), child: hintsColumn),
            ),
          // Поле ровно по своим картам — по центру свободного места, лесенка вплотную слева.
          Flexible(child: field),
        ]),
        if (below && v.hints.isNotEmpty)
          Padding(
            padding: const EdgeInsets.only(top: 6),
            child: SingleChildScrollView(
              key: const Key('main-hints-below'),
              scrollDirection: Axis.horizontal,
              child: Row(crossAxisAlignment: CrossAxisAlignment.end, children: [
                for (final group in v.hints)
                  Padding(
                    padding: const EdgeInsets.only(right: 8),
                    child: SizedBox(
                      height: hint,
                      width: _HintStep.labelWidth + (group.cards.isEmpty ? 1 : group.cards.length) * (hint + 3) + 4,
                      child: _HintStep(screen: screen, say: say, hint: group, size: hint, links: (id) => _linksOf(id, statement)),
                    ),
                  ),
                if (v.vanishedCount > 0)
                  Padding(
                    padding: const EdgeInsets.only(left: 4, bottom: 2),
                    child: Text('исчезло ×${v.vanishedCount}', key: const Key('main-vanished'), style: const TextStyle(fontSize: 10, color: AppColors.dim)),
                  ),
                if (burnedClaims(screen).isNotEmpty) Padding(padding: const EdgeInsets.only(left: 6), child: _BurnedButton(screen: screen)),
              ]),
            ),
          ),
        ]),
      ));
      if (dialog) {
        return Column(children: [
          if (strip)
            _SayStrip.scaled(k, voting ? _VoteStrip(screen: screen, stage: stage) : ask != null ? _AskStrip(screen: screen, say: say, ask: ask) : _SayStrip(screen: screen, say: say, statement: null, typing: typing)),
          Flexible(flex: 2, child: board),
          Expanded(child: _Dialog(screen: screen, typing: typing)),
        ]);
      }
      if (!strip) return board;
      return Column(children: [
        _SayStrip.scaled(k, voting ? _VoteStrip(screen: screen, stage: stage) : ask != null ? _AskStrip(screen: screen, say: say, ask: ask) : _SayStrip(screen: screen, say: say, statement: statement, typing: typing)),
        Expanded(child: board),
      ]);
    });
  }
}

/// Ступенька лесенки: подпись раунда и его подсказки; лишние карты листаются свайпом.
class _HintStep extends StatelessWidget {
  const _HintStep({required this.screen, required this.say, required this.hint, required this.size, this.links, this.perRow});

  /// Сколько карт в строке: больше — переносятся на следующую строку (на большом экране карты не уезжают вбок).
  final int? perRow;

  /// Сколько строк займёт ступенька.
  static int lines(HintGroup hint, int? perRow) =>
      perRow == null || perRow <= 0 || hint.cards.length <= perRow ? 1 : (hint.cards.length + perRow - 1) ~/ perRow;

  final GameScreenState screen;
  final _Say say;
  final HintGroup hint;
  final double size;
  /// Цвет (и номер) улики в показе — те же, что у карт поля, на которые она указывает.
  final ({List<Color> colors, List<int> numbers}) Function(String id)? links;

  /// Ширина полосы с подписью раунда слева от карт.
  static const labelWidth = 16.0;

  @override
  Widget build(BuildContext context) {
    final label = hint.round == 0 ? 'зацепка' : 'р. ${hint.round}';
    final n = lines(hint, perRow);
    final height = n * size + (n - 1) * 3;
    // Раунд — полоской слева во всю высоту ступеньки (и при переносе на несколько строк) и подписью вдоль неё.
    Widget roundLabel() => SizedBox(
          key: Key('hint-strip-${hint.round}'),
          width: labelWidth,
          height: height,
          child: Row(children: [
            Container(
              width: 3,
              margin: const EdgeInsets.symmetric(vertical: 2),
              decoration: BoxDecoration(
                color: (hint.round.isEven ? AppColors.ice : AppColors.amber).withValues(alpha: .75),
                borderRadius: BorderRadius.circular(2),
              ),
            ),
            Expanded(
              child: RotatedBox(
                quarterTurns: 3,
                child: FittedBox(
                  fit: BoxFit.scaleDown,
                  child: Text(label, key: Key('hint-label-${hint.round}'), maxLines: 1,
                      style: TextStyle(fontSize: 10, fontWeight: FontWeight.w600, color: hint.round.isEven ? AppColors.ice : AppColors.amber)),
                ),
              ),
            ),
          ]),
        );

    Widget tile(String c) =>
                    Padding(
                      padding: const EdgeInsets.only(right: 3),
                      child: GestureDetector(
                        key: Key('hint-$c'),
                        onTap: () {
                          if (say.active || _canSpeakNow(screen.view!)) {
                            if (!say.active) say.start();
                            say.pick(c, hint: true);
                          } else {
                            HintSheet.show(context, screen, c, hint.round);
                          }
                        },
                        onLongPress: () => showCardZoom(context, c),
                        child: Stack(clipBehavior: Clip.none, children: [
                          // Подсказка в показе — своим цветом и номером; все выбранные подсказки подсвечены одновременно.
                          (links?.call(c).colors ?? const []).isEmpty
                              ? CardImage(cardId: c, size: size, radius: 7)
                              : _LinkBorder(
                                  key: Key('hint-link-$c'),
                                  colors: links!(c).colors,
                                  numbers: links!(c).numbers,
                                  radius: 7,
                                  child: CardImage(cardId: c, size: size, radius: 7),
                                ),
                          if (context.findAncestorStateOfType<_MainTableState>()?._typing.focus == c)
                            Positioned.fill(child: IgnorePointer(child: DecoratedBox(decoration: BoxDecoration(
                              border: Border.all(color: links?.call(c).colors.firstOrNull ?? AppColors.ice, width: 3), borderRadius: BorderRadius.circular(7))))),
                          if (screen.marks[c]?.claimedBy case final who?)
                            Positioned(
                              right: -3,
                              bottom: -3,
                              child: Avatar(nickname: screen.nick(who), color: screen.colorOf(who), photoId: screen.photoOf(who), size: 16),
                            ),
                        ]),
                      ),
                    );

    // Подпись раунда — узкой полосой слева от карт, а не поверх них: картинку ничто не заслоняет.
    if (n > 1) {
      final cards = hint.cards;
      return Row(mainAxisSize: MainAxisSize.min, mainAxisAlignment: MainAxisAlignment.end, children: [
        roundLabel(),
        Column(key: Key('hint-wrap-${hint.round}'), crossAxisAlignment: CrossAxisAlignment.end, mainAxisSize: MainAxisSize.min, children: [
          for (var i = 0; i < n; i++)
            Padding(
              padding: EdgeInsets.only(bottom: i < n - 1 ? 3 : 0),
              child: SizedBox(
                height: size,
                child: Row(mainAxisSize: MainAxisSize.min, children: [
                  for (final c in cards.skip(i * perRow!).take(perRow!)) tile(c),
                ]),
              ),
            ),
        ]),
      ]);
    }
    return Row(mainAxisSize: MainAxisSize.min, mainAxisAlignment: MainAxisAlignment.end, children: [
      roundLabel(),
      Flexible(child: SizedBox(
        height: size,
        child: hint.cards.isEmpty
            ? Container(
                width: size,
                margin: const EdgeInsets.only(right: 4),
                decoration: BoxDecoration(borderRadius: BorderRadius.circular(8), border: Border.all(color: AppColors.border)),
                alignment: Alignment.center,
                child: const Text('—', style: TextStyle(fontSize: 11, color: AppColors.dim)),
              )
            : ListView(
                scrollDirection: Axis.horizontal,
                reverse: true,
                shrinkWrap: true,
                children: [
                  for (final c in hint.cards.reversed) tile(c),
                ],
              ),
      )),
    ]);
  }
}

/// Кто первым говорил в этом раунде: автор первой реплики раунда, до неё — у кого рация.
String? _firstSpeaker(GameScreenState screen) {
  final v = screen.view!;
  for (final m in screen.chat) {
    if (m.channel == 'public' && m.round == v.round && m.authorId != null) return m.authorId;
  }
  return v.isRadio ? v.radioHolder : null;
}

/// Игроки справа: фото, имя, Призрак, бот, кто говорит (зелёным) и кто говорил первым.
/// Если все не помещаются, строки сжимаются до кружков у края.
/// Игроки боком — по кругу, как за настоящим столом: по часовой от верха в порядке мест,
/// так видно, кто за кем говорит (первый — с меткой «1», стрелка — направление хода).
class _PlayersColumn extends StatelessWidget {
  const _PlayersColumn({required this.screen});

  final GameScreenState screen;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final players = [...v.players]..sort((a, b) => a.seat.compareTo(b.seat));
    final first = _firstSpeaker(screen);
    return LayoutBuilder(builder: (context, box) {
      final n = players.length;
      final w = box.maxWidth, h = box.maxHeight;
      // Широкая колонка (большой экран) — портреты крупнее, чтобы круг не выглядел пустым.
      final tile = (w / 5).clamp(56.0, 96.0);
      final rx = (w - tile) / 2;
      // Почти круг: высокая узкая колонка (большой экран) иначе вытягивает стол в овал.
      final ry = math.min((h - tile - 14) / 2, rx * 1.15);
      if (n == 0 || rx < 20 || ry < 20) return const SizedBox.shrink();
      final center = Offset(w / 2, h / 2);
      // Первый говорящий — сверху: круг поворачивается так, чтобы ход шёл от него по часовой.
      final start = first == null ? 0 : players.indexWhere((p) => p.id == first).clamp(0, n - 1);
      Offset at(int i) {
        final angle = -math.pi / 2 + 2 * math.pi * ((i - start) % n) / n;
        return center + Offset(math.cos(angle) * rx, math.sin(angle) * ry);
      }
      return Stack(key: const Key('main-players'), clipBehavior: Clip.none, children: [
        Positioned.fill(child: IgnorePointer(child: CustomPaint(painter: _SeatRingPainter(rx: rx * .78, ry: ry * .78)))),
        for (var i = 0; i < n; i++)
          Positioned(
            left: at(i).dx - tile / 2,
            top: at(i).dy - tile / 2,
            width: tile,
            child: _SeatTile(screen: screen, player: players[i], first: first == players[i].id, compact: true, avatarSize: tile * .68),
          ),
      ]);
    });
  }
}

/// Пунктирное кольцо стола и стрелка по часовой — куда переходит слово.
class _SeatRingPainter extends CustomPainter {
  _SeatRingPainter({required this.rx, required this.ry});

  final double rx;
  final double ry;

  @override
  void paint(Canvas canvas, Size size) {
    final c = size.center(Offset.zero);
    final paint = Paint()
      ..color = AppColors.border
      ..style = PaintingStyle.stroke
      ..strokeWidth = 1.5;
    final rect = Rect.fromCenter(center: c, width: rx * 2, height: ry * 2);
    const dashes = 36;
    for (var i = 0; i < dashes; i += 2) {
      canvas.drawArc(rect, 2 * math.pi * i / dashes, 2 * math.pi / dashes, false, paint);
    }
    // Стрелка на кольце справа сверху: ход идёт по часовой.
    const a = -math.pi / 4;
    final p = c + Offset(math.cos(a) * rx, math.sin(a) * ry);
    final arrow = Path()
      ..moveTo(p.dx - 6, p.dy - 5)
      ..lineTo(p.dx + 4, p.dy + 1)
      ..lineTo(p.dx - 4, p.dy + 7);
    canvas.drawPath(arrow, paint..strokeWidth = 2);
  }

  @override
  bool shouldRepaint(_SeatRingPainter old) => old.rx != rx || old.ry != ry;
}

/// Вертикальный стол: игроки строкой сверху, лишние листаются.
class _PlayersRow extends StatelessWidget {
  const _PlayersRow({required this.screen});

  final GameScreenState screen;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final players = [...v.players]..sort((a, b) => a.seat.compareTo(b.seat));
    final first = _firstSpeaker(screen);
    return SizedBox(
      height: 70,
      child: ListView(
        key: const Key('main-players'),
        scrollDirection: Axis.horizontal,
        padding: const EdgeInsets.symmetric(horizontal: 8),
        children: [
          for (final p in players)
            SizedBox(width: 66, child: _SeatTile(screen: screen, player: p, first: first == p.id, compact: true)),
        ],
      ),
    );
  }
}

class _SeatTile extends StatelessWidget {
  const _SeatTile({required this.screen, required this.player, required this.first, required this.compact, this.names = true, this.avatarSize});

  final GameScreenState screen;
  final PlayerInfo player;
  final bool first;
  final bool compact;

  /// Кружок без подписи — когда игроки не помещаются (имя — во всплывающей подсказке).
  final bool names;

  /// Размер портрета (на большом экране — крупнее).
  final double? avatarSize;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final p = player;
    final isMe = p.id == v.me?.id;
    final ghost = p.isGhost || p.knownRole == 'Ghost';
    final bot = screen.isBot(p.id);
    final speaking = (v.floorGrantedTo ?? v.currentSpeaker) == p.id;
    final selected = screen.target == p.id;
    final arrested = v.finale?.arrested.contains(p.id) == true;
    // Говорит вслух (голосовой чат) — зелёное кольцо, как у того, кто держит рацию.
    final talking = screen.voiceStarted && screen.voiceChat.speaking.contains(p.id);
    final mentioned = context.findAncestorStateOfType<_MainTableState>()?._typing.focus == p.id;
    final ring = selected || mentioned ? AppColors.amber : (speaking || talking ? AppColors.believed : Colors.transparent);
    final name = isMe ? 'Вы' : screen.nick(p.id);
    final meta = [
      if (ghost) 'Призрак',
      if (bot) 'бот',
      if (first) 'первым',
      if (!ghost && !isMe && shownRole(v, p) != null) T.role(shownRole(v, p)),
    ].join(' · ');
    final avatar = Stack(clipBehavior: Clip.none, children: [
      Container(
        padding: const EdgeInsets.all(2),
        decoration: BoxDecoration(shape: BoxShape.circle, border: Border.all(color: ring, width: 2)),
        child: Opacity(
          opacity: arrested ? 0.5 : 1,
          child: Avatar(
            nickname: screen.nick(p.id),
            color: screen.colorOf(p.id),
            photoId: screen.photoOf(p.id),
            // Портреты крупнее: ботов и людей должно быть хорошо видно.
            size: avatarSize ?? (compact ? 38 : 44),
            ring: isMe ? AppColors.amber : (ghost ? AppColors.ice : (isKillerTeam(shownRole(v, p)) ? AppColors.redSoft : null)),
          ),
        ),
      ),
      if (ghost) Positioned(left: -5, bottom: -4, child: GhostBadge(key: Key('ghost-badge-${p.id}'), size: 16)),
      if (bot)
        Positioned(
          right: -5,
          top: -4,
          child: Container(
            key: Key('bot-badge-${p.id}'),
            padding: const EdgeInsets.all(1.5),
            decoration: const BoxDecoration(color: AppColors.surface2, shape: BoxShape.circle),
            child: Icon(isSummoned(p.id) ? Icons.cyclone_outlined : Icons.smart_toy_outlined, size: 12, color: AppColors.ice,
              semanticLabel: isSummoned(p.id) ? 'Призванный' : 'Бот'),
          ),
        ),
      // Известная роль — значком на портрете (в узком ряду подписи под именем нет места).
      if (!ghost && !isMe && shownRole(v, p) != null)
        Positioned(
          left: -5,
          bottom: -4,
          child: Tooltip(
            message: T.role(shownRole(v, p)),
            child: Container(
              key: Key('seat-role-${p.id}'),
              width: 16,
              height: 16,
              alignment: Alignment.center,
              decoration: BoxDecoration(
                color: isKillerTeam(shownRole(v, p)) ? AppColors.red : isGreenRole(shownRole(v, p)) ? AppColors.green : AppColors.surface2,
                shape: BoxShape.circle,
                border: Border.all(color: AppColors.bg, width: 1.5),
              ),
              child: Text(T.role(shownRole(v, p)).characters.first,
                  style: const TextStyle(fontSize: 9, fontWeight: FontWeight.w700, color: AppColors.text)),
            ),
          ),
        ),
      if (p.hasActed)
        const Positioned(right: -3, bottom: -3, child: Icon(Icons.check_circle, size: 14, color: AppColors.ice)),
      if (first)
        Positioned(left: -5, top: -4, child: CountBadge(key: Key('first-${p.id}'), text: '1', color: AppColors.green)),
      if (arrested) const Positioned(left: -4, bottom: -2, child: Icon(Icons.lock, size: 14, color: AppColors.redBright)),
      if (screen.reactionCount(p.id) case final n when n > 0)
        Positioned(
          right: -12,
          bottom: -8,
          child: Container(
            key: Key('react-badge-${p.id}'),
            padding: const EdgeInsets.symmetric(horizontal: 4, vertical: 1),
            decoration: BoxDecoration(color: AppColors.surface2, borderRadius: BorderRadius.circular(99), border: Border.all(color: AppColors.bg)),
            child: Text('${screen.reactions.lastWhere((r) => r.userId == p.id).emoji}${n > 1 ? '×$n' : ''}',
                style: const TextStyle(fontSize: 11)),
          ),
        ),
      if (v.raisedHands.contains(p.id) || v.floorGrantedTo == p.id)
        Positioned(
          right: -3, bottom: -3,
          child: Tooltip(
            message: v.floorGrantedTo == p.id ? 'Слово предоставлено' : 'Поднята рука',
            child: DecoratedBox(
              decoration: const BoxDecoration(shape: BoxShape.circle, color: AppColors.surface2),
              child: Padding(padding: const EdgeInsets.all(2), child: Icon(
                v.floorGrantedTo == p.id ? Icons.mic : Icons.pan_tool,
                key: Key('floor-badge-${p.id}'), size: 16, color: AppColors.amber)),
            ),
          ),
        ),
    ]);
    final nameStyle = TextStyle(
      fontSize: 12,
      color: speaking ? AppColors.believed : (selected ? AppColors.amber : (isMe ? AppColors.amber : AppColors.text)),
      fontWeight: speaking || selected ? FontWeight.w600 : null,
    );
    return GestureDetector(
      key: Key('player-${p.id}'),
      behavior: HitTestBehavior.opaque,
      // В обсуждении нажатие на игрока — попросить показать версию или передать ему слово.
      onTap: () => _canAsk(v, p) ? _askMenu(context, v, p) : screen.tapPlayer(p.id),
      child: Semantics(
        label: [name, if (meta.isNotEmpty) meta, if (speaking) 'говорит'].join(', '),
        child: Padding(
          padding: const EdgeInsets.symmetric(vertical: 3),
          child: compact
              ? names
                  ? Column(mainAxisSize: MainAxisSize.min, children: [
                      avatar,
                      const SizedBox(height: 2),
                      Text(name, maxLines: 1, overflow: TextOverflow.ellipsis, style: nameStyle.copyWith(fontSize: 10)),
                      // Известная мне роль (Убийце — сообщник, Сообщнику — Убийца, Свидетелю — Убийца).
                      if (avatarSize != null && !ghost && !isMe && shownRole(v, p) != null)
                        Text(T.role(shownRole(v, p)), key: Key('seat-role-text-${p.id}'), maxLines: 1, overflow: TextOverflow.ellipsis,
                            style: TextStyle(fontSize: 10, fontWeight: FontWeight.w600,
                                color: isKillerTeam(shownRole(v, p)) ? AppColors.redSoft : AppColors.muted)),
                    ])
                  : Tooltip(message: name, child: avatar)
              : Row(children: [
                  avatar,
                  const SizedBox(width: 8),
                  Expanded(
                    child: Column(crossAxisAlignment: CrossAxisAlignment.start, mainAxisSize: MainAxisSize.min, children: [
                      Text(name, maxLines: 1, overflow: TextOverflow.ellipsis, style: nameStyle),
                      if (meta.isNotEmpty)
                        Text(meta, maxLines: 1, overflow: TextOverflow.ellipsis,
                            style: TextStyle(fontSize: 10, color: ghost ? AppColors.ice : AppColors.dim)),
                    ]),
                  ),
                ]),
        ),
      ),
    );
  }
}

/// Можно говорить прямо сейчас: обсуждение, я не Призрак, в рации — моё слово.
bool _canSpeakNow(GameView v) =>
    _canSay(v) && (!v.isRadio || v.currentSpeaker == v.me!.id || v.floorGrantedTo == v.me!.id);

bool _canAsk(GameView v, PlayerInfo p) =>
    v.phase == 'Discussion' && v.me != null && v.me!.role != 'Ghost' && p.id != v.me!.id && !p.isGhost && p.knownRole != 'Ghost';

Future<void> _askMenu(BuildContext context, GameView v, PlayerInfo p) async {
  final screen = context.findAncestorStateOfType<GameScreenState>()!;
  final box = context.findRenderObject()! as RenderBox;
  final at = box.localToGlobal(Offset.zero);
  final me = v.me!.id;
  final canWrite = !v.isRadio || v.currentSpeaker == me || v.floorGrantedTo == me;
  final choice = await showMenu<String>(
    context: context,
    position: RelativeRect.fromLTRB(at.dx, at.dy + box.size.height, at.dx + box.size.width, 0),
    items: [
      // Заметка об игроке — в любой момент, даже пока говорят другие.
      PopupMenuItem(value: 'note', key: Key('note-player-${p.id}'), child: const Text('Заметка об игроке')),
      PopupMenuItem(
        value: 'ask',
        key: Key('ask-version-${p.id}'),
        enabled: canWrite,
        child: Text(canWrite ? 'Попросить показать версию' : 'Попросить версию — когда у вас слово'),
      ),
      if (v.can('GiveFloor')) PopupMenuItem(value: 'floor', key: Key('give-floor-${p.id}'), child: const Text('Передать слово')),
    ],
  );
  if (choice == null) return;
  if (choice == 'note') {
    if (screen.mounted) NoteSheet.show(screen.context, screen, p.id);
    return;
  }
  final name = screen.nick(p.id).startsWith('Бот ') ? screen.nick(p.id).substring(4) : screen.nick(p.id);
  if (choice == 'ask') {
    await screen.ref.read(apiProvider).sendChat(v.gameId, '$name, покажи свою версию: на что указывают улики?', channel: 'public');
    // В рации — сразу и слово, чтобы он мог ответить.
    if (v.can('GiveFloor')) await screen.send('GiveFloor', {'to': p.id});
  } else if (choice == 'floor') {
    await screen.send('GiveFloor', {'to': p.id});
  }
}

/// Главная кнопка хода (или строка ожидания) и чат — под игроками.
class _Actions extends StatelessWidget {
  const _Actions({required this.screen, required this.onStatus, this.row = false});

  final GameScreenState screen;
  final VoidCallback onStatus;
  final bool row;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final cta = ActionPanel.cta(screen);
    final waitingForVote = v.phase == 'Discussion' && v.round >= v.totalRounds && !needsMe(v);
    final main = cta != null
        ? _Pulse(
            pulse: screen.turnPulse,
            // Узкая колонка: надпись — в две строки крупным шрифтом, значок прячется; ужимается только длинное слово.
            child: LayoutBuilder(builder: (context, box) {
              final narrow = box.maxWidth < 150;
              final label = Text(cta.label.toUpperCase(),
                  maxLines: 2,
                  textAlign: TextAlign.center,
                  style: const TextStyle(fontSize: 13, height: 1.1, fontWeight: FontWeight.w800, letterSpacing: .3));
              final style = FilledButton.styleFrom(
                padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 6),
                minimumSize: const Size(0, 48),
                backgroundColor: cta.danger ? AppColors.red : null,
                foregroundColor: cta.danger ? Colors.white : null,
              );
              return narrow
                  ? FilledButton(key: const Key('cta'), style: style, onPressed: cta.onPressed, child: label)
                  : FilledButton.icon(
                      key: const Key('cta'),
                      style: style,
                      onPressed: cta.onPressed,
                      icon: Icon(cta.icon ?? Icons.arrow_forward, size: 18),
                      label: label,
                    );
            }),
          )
        : GestureDetector(
            onTap: waitingForVote ? screen.openChat : onStatus,
            child: _StatusBar(text: waitingForVote ? 'Ждём других игроков · Открыть чат' : actionHint(v),
                mine: needsMe(v), pulse: screen.turnPulse),
          );
    // После результата можно сразу выйти: награды и разбор Призрака не держат за столом.
    final over = const {'AwardNomination', 'AwardVoting', 'Finished'}.contains(v.phase);
    return Row(children: [
      if (over) ...[
        IconButton.filledTonal(
          key: const Key('main-home'),
          tooltip: 'В главное меню',
          onPressed: () => context.go('/'),
          icon: const Icon(Icons.home_outlined),
        ),
        const SizedBox(width: 6),
      ],
      Expanded(child: main),
      SizedBox(width: row ? 10 : 6),
      _VoiceButton(screen: screen),
      const SizedBox(width: 4),
      _ChatButton(screen: screen),
    ]);
  }
}

/// Рука веером снизу: выбранная карта приподнята; долгое нажатие — карта крупно.
class _Fan extends StatefulWidget {
  const _Fan({required this.screen, required this.say, required this.onEmoji, required this.height, this.onDrag});

  final GameScreenState screen;
  final _Say say;
  final VoidCallback onEmoji;

  /// Карту тянут из веера (true) или отпустили (false) — стол показывает, куда её нести.
  final ValueChanged<bool>? onDrag;
  final double height;

  @override
  State<_Fan> createState() => _FanState();
}

/// Веер «как в руке»: карты крупнее и внахлёст, нижний край спрятан за краем экрана;
/// карта под мышью или выбранная выдвигается целиком и увеличивается.
class _FanState extends State<_Fan> {
  int? _hover;

  GameScreenState get screen => widget.screen;
  _Say get say => widget.say;
  VoidCallback get onEmoji => widget.onEmoji;
  ValueChanged<bool>? get onDrag => widget.onDrag;
  double get height => widget.height;

  static const _emojiId = '__emoji';

  /// Карта-эмодзи в руке: нажать или вытащить — открыть выбор реакции.
  Widget _emojiCard(double card) {
    final face = Container(
      width: card,
      height: card,
      decoration: BoxDecoration(
        gradient: const LinearGradient(begin: Alignment.topLeft, end: Alignment.bottomRight, colors: [Color(0xFF2A3B55), Color(0xFF16223A)]),
        borderRadius: BorderRadius.circular(9),
        border: Border.all(color: AppColors.border),
        boxShadow: const [BoxShadow(color: Colors.black54, blurRadius: 6, offset: Offset(0, 2))],
      ),
      alignment: Alignment.center,
      child: Text('😊', style: TextStyle(fontSize: card * 0.42)),
    );
    return GestureDetector(
      key: const Key('fan-emoji'),
      onTap: onEmoji,
      child: Draggable<String>(
        data: _emojiId,
        feedback: Opacity(opacity: .9, child: face),
        childWhenDragging: Opacity(opacity: .25, child: face),
        onDragEnd: (_) => onEmoji(),
        child: face,
      ),
    );
  }

  Widget _face(String id, double size, double radius) {
    final image = CardImage(cardId: id, size: size, radius: radius);
    if (say.active || !screen.view!.can('Discard')) return image;
    return _DiscardMark(id: id, size: size, selected: screen.selectedHand.contains(id), child: image);
  }

  /// Карту можно вытащить из веера на стол — как настоящую: отпустили над столом — сыграна.
  Widget _draggable(String id, double card, {required bool enabled, required Widget child}) {
    if (!enabled) return child;
    return Draggable<String>(
      data: id,
      feedback: Transform.rotate(
        angle: -0.08,
        child: Container(
          decoration: BoxDecoration(
            borderRadius: BorderRadius.circular(11),
            boxShadow: const [BoxShadow(color: Colors.black87, blurRadius: 18, offset: Offset(0, 8))],
          ),
          child: _face(id, card * 1.3, 11),
        ),
      ),
      childWhenDragging: Opacity(opacity: 0.25, child: child),
      onDragStarted: () => onDrag?.call(true),
      onDragEnd: (_) => onDrag?.call(false),
      child: child,
    );
  }

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final hand = isFinale(v) ? const <String>[] : v.me!.hand;
    final selectable = v.can('SendLetter') || v.can('Discard') || v.can('GiveFirstClue');
    final limit = v.can('SendLetter') ? lettersPerPlayer(v) : 1;
    // Карты крупнее полосы веера: нижняя четверть уходит за край, как карты в руке.
    final card = (height * 1.3).floorToDouble();
    // Во время показа на столе карта из веера — «кидал эту».
    bool raised(String c) => say.active ? say.isSource(c) : screen.selectedHand.contains(c);
    return SizedBox(
      key: const Key('main-fan'),
      height: height,
      child: ClipRect(
        clipper: const _ClipBelow(),
        child: LayoutBuilder(builder: (context, box) {
        // Призрак говорит только картами: до итогов реакций у него нет.
        final silent = v.me?.role == 'Ghost' && !const {'AwardNomination', 'AwardVoting', 'Finished'}.contains(v.phase);
        // Эмодзи — последняя карта руки: её не сыграть и не сбросить, «вытащил» — выбор реакции.
        final items = [...hand, if (!silent) _emojiId];
        final n = items.length;
        final room = box.maxWidth - 12;
        // Внахлёст: шаг меньше карты, но не меньше трети её ширины.
        final step = n <= 1 ? 0.0 : ((room - card - 24) / (n - 1)).clamp(card * .33, card * .72);
        final width = card + step * (n - 1);
        final left = ((room - width) / 2).clamp(4.0, double.infinity);
        final mid = (n - 1) / 2;
        return Stack(clipBehavior: Clip.none, children: [
          // Выдвинутая карта рисуется последней — поверх соседей.
          for (final i in [for (var j = 0; j < n; j++) if (j != _hover && !raised(items[j])) j, for (var j = 0; j < n; j++) if (j == _hover || raised(items[j])) j])
            AnimatedPositioned(
              key: ValueKey('fan-slot-${items[i]}'),
              duration: const Duration(milliseconds: 140),
              left: left + step * i,
              top: _hover == i || raised(items[i])
                  ? height - card - 4
                  : height - card * .62 + ((i - mid).abs() * 2.0),
              child: MouseRegion(
                onEnter: (_) => setState(() => _hover = i),
                onExit: (_) => setState(() => _hover = _hover == i ? null : _hover),
                child: AnimatedScale(
                duration: const Duration(milliseconds: 140),
                scale: _hover == i ? 1.12 : 1,
                alignment: Alignment.bottomCenter,
                child: Transform.rotate(
                angle: (i - mid) * 0.06,
                alignment: Alignment.bottomCenter,
                child: items[i] == _emojiId ? _emojiCard(card) : GestureDetector(
                  key: Key('hand-${items[i]}'),
                  onTap: say.active
                      ? () => say.pick(items[i], hint: false)
                      : selectable
                          ? () => _toggleHand(screen, items[i], limit)
                          : null,
                  onLongPress: () => showHandGallery(context, hand, hand.indexOf(items[i])),
                  child: _draggable(
                    items[i],
                    card,
                    enabled: selectable || say.active,
                    child: Container(
                      foregroundDecoration: BoxDecoration(
                        borderRadius: BorderRadius.circular(9),
                        border: Border.all(
                          color: raised(items[i]) ? AppColors.amber : AppColors.border,
                          width: raised(items[i]) ? 3 : 1,
                        ),
                      ),
                      decoration: BoxDecoration(
                        borderRadius: BorderRadius.circular(9),
                        boxShadow: const [BoxShadow(color: Colors.black54, blurRadius: 6, offset: Offset(0, 2))],
                      ),
                      child: Opacity(
                        opacity: selectable || say.active || !needsMe(v) ? 1 : 0.6,
                        child: _face(items[i], card, 9),
                      ),
                    ),
                  ),
                ),
              ),
                ),
              ),
            ),
        ]);
      }),
      ),
    );
  }
}

/// Обрезаем только снизу: выдвинутая карта может подняться над полосой веера.
class _ClipBelow extends CustomClipper<Rect> {
  const _ClipBelow();

  @override
  Rect getClip(Size size) => Rect.fromLTRB(-2000, -2000, size.width + 2000, size.height);

  @override
  bool shouldReclip(_ClipBelow oldClipper) => false;
}

/// Показ на столе, пока игрок его собирает: карты-источники (из веера — «кидал эту», подсказки — «улика»)
/// и карты поля — зелёные («указывает») и красные («не эта»), каждая связана со своим источником.
/// Источников может быть сколько угодно: можно связать со столом все подсказки Призрака.
class _Say extends ChangeNotifier {
  /// Сколько карт уходит в одно сообщение (как на сервере).
  static const maxCards = 12;

  bool active = false;
  final sources = <String>[];
  final _hints = <String>{};
  int current = -1;

  /// Карта поля → (зелёная?, индекс источника или −1).
  final marks = <String, (bool, int)>{};

  /// Показ — ответ на вопрос: текст начинается с обращения («Марпл, моя версия: …»), чтобы спросивший понял.
  String? replyTo;

  /// Вопросы мне, которые я закрыл, не ответив (id реплик).
  final dismissed = <String>{};

  void dismiss(String id) {
    dismissed.add(id);
    notifyListeners();
  }

  /// Письма, которые исчезли: проверка ими — «не эта», первое нажатие сразу красное.
  Set<String> vanished = const {};

  String? get source => current >= 0 && current < sources.length ? sources[current] : null;

  bool get hint => source != null && _hints.contains(source);

  bool isHint(String id) => _hints.contains(id);

  bool isSource(String id) => sources.contains(id);

  int get total => sources.length + marks.length;

  void start() {
    active = true;
    notifyListeners();
  }

  void reset() {
    active = false;
    replyTo = null;
    sources.clear();
    _hints.clear();
    current = -1;
    marks.clear();
  }

  void stop() {
    reset();
    notifyListeners();
  }

  /// Нажатие на источник: новый — добавить и сделать текущим; текущий — убрать; другой — сделать текущим.
  void pick(String id, {required bool hint}) {
    final i = sources.indexOf(id);
    if (i < 0) {
      if (total >= maxCards) return;
      sources.add(id);
      if (hint) _hints.add(id);
      current = sources.length - 1;
    } else if (i == current) {
      sources.removeAt(i);
      _hints.remove(id);
      for (final e in marks.entries.toList()) {
        final (green, link) = e.value;
        marks[e.key] = (green, link == i ? -1 : link > i ? link - 1 : link);
      }
      current = sources.isEmpty ? -1 : sources.length - 1;
    } else {
      current = i;
    }
    notifyListeners();
  }

  /// Карту, которую называю своим письмом, сменил: тот же источник, связи остаются.
  void replace(String from, String to) {
    final i = sources.indexOf(from);
    if (i < 0 || from == to) return;
    if (sources.contains(to)) {
      current = i;
      pick(from, hint: false);
      return;
    }
    sources[i] = to;
    _hints.remove(from);
    if (vanished.contains(to)) {
      marks.updateAll((_, mark) => mark.$2 == i ? (false, i) : mark);
    }
    notifyListeners();
  }

  /// Подсказка раунда — моё письмо: дальше она источник «кидал эту», а не «улика».
  void claim(String id) {
    _hints.remove(id);
    notifyListeners();
  }

  void cycle(String id) {
    final m = marks[id];
    final negative = !hint && vanished.contains(source);
    if (m == null || m.$2 != current) {
      if (m != null || total < maxCards) marks[id] = (!negative, current);
    } else if (m.$1 && !hint && !negative) {
      marks[id] = (false, current);
    } else {
      marks.remove(id);
    }
    notifyListeners();
  }

  List<String> get cards => [...sources, ...marks.keys];

  List<String> get notes => [
        for (final c in sources) _hints.contains(c) ? 'улика' : 'кидал',
        for (final (green, link) in marks.values) (green ? 'думаю, эта' : 'исключаю') + (link >= 0 ? ':$link' : ''),
      ];
}

/// Колонка игроков боком: на телефоне узкая, на большом экране — шире (круг игроков не теряется в углу).
double _sideWidth(Size size) => (size.width * 0.24).clamp(150.0, math.max(260.0, size.height * .5));

/// Сообщения, собранные на столе, начинаются так — в чате они помечаются «со стола».
const tablePostPrefix = 'Со стола: ';

/// Может ли игрок сейчас показывать на столе: обсуждение, не Призрак.
bool _canSay(GameView v) => v.phase == 'Discussion' && v.me != null && v.me!.role != 'Ghost';

/// Последняя публичная реплика раунда: говорящего, а без него — любая (с картами или без).
ChatMessage? _statement(GameScreenState screen) {
  final v = screen.view!;
  if (!const {'Discussion', 'Voting', 'VoteTie'}.contains(v.phase)) return null;
  ChatMessage? last, speaker;
  for (final m in screen.chat) {
    if (m.channel != 'public' || m.authorId == null || m.round != v.round) continue;
    if (m.cardIds.isEmpty && (m.text ?? '').trim().isEmpty) continue;
    last = m;
    if (m.authorId == (v.floorGrantedTo ?? v.currentSpeaker)) speaker = m;
  }
  // Слово у меня, а я ещё ничего не показал: строка свободна под крупную кнопку «Показать на столе»,
  // а не занята прошлой чужой репликой с маленьким значком.
  if (speaker == null && _myFloorFree(screen)) return null;
  return speaker ?? last;
}

bool _myFloorFree(GameScreenState screen) {
  final v = screen.view!;
  if (!v.isRadio || v.me == null || (v.floorGrantedTo ?? v.currentSpeaker) != v.me!.id) return false;
  return !screen.chat.any((m) => m.channel == 'public' && m.round == v.round && m.authorId == v.me!.id);
}

/// Подпись карты поля для текста: «Мотив 2».
String _cardName(GameView v, String id) {
  for (final row in v.board) {
    final c = row.cards.indexOf(id);
    if (c >= 0) return '${T.category(row.category)} ${c + 1}';
  }
  return 'карта';
}

/// Текст показа для чата: люди читают его, боты — заметки к картам.
String _sayText(GameView v, _Say say) {
  // Источник называется так, чтобы в чате он стал картинкой: «вот эту» — моё письмо, «Подсказка р.1 №2» — улика.
  String sourceName(int i) {
    final id = say.sources[i];
    if (!say.isHint(id)) return say.vanished.contains(id) ? 'Кидал вот эту — исчезла' : 'Кидал вот эту';
    final hint = v.hints.where((h) => h.cards.contains(id)).firstOrNull;
    if (hint == null) return 'Улика';
    return hint.round == 0 ? 'Зацепка' : 'Подсказка р.${hint.round} №${hint.cards.indexOf(id) + 1}';
  }

  String part(int link) {
    final green = [for (final e in say.marks.entries) if (e.value.$1 && e.value.$2 == link) _cardName(v, e.key)];
    final red = [for (final e in say.marks.entries) if (!e.value.$1 && e.value.$2 == link) _cardName(v, e.key)];
    final linked = link >= 0;
    final points = [
      if (green.isNotEmpty) '${linked ? 'указывает —' : 'думаю, это'} ${green.join(', ')}',
      if (red.isNotEmpty) 'не ${red.join(', ')}',
    ].join(', ');
    if (!linked) return points;
    return points.isEmpty ? sourceName(link) : '${sourceName(link)}: $points';
  }

  final parts = [for (var i = 0; i < say.sources.length; i++) part(i), if (say.marks.values.any((m) => m.$2 < 0)) part(-1)]
      .where((p) => p.isNotEmpty);
  if (say.replyTo case final to?) return '$to, моя версия: ${parts.join('; ')}.';
  final text = parts.join('; ');
  return '$tablePostPrefix${text.isEmpty ? text : text[0].toUpperCase() + text.substring(1)}.';
}

/// Строка над полем: что говорящий показал на столе, а во время своего показа — источники и «Отправить».
class _SayStrip extends StatelessWidget {
  const _SayStrip({required this.screen, required this.say, required this.statement, this.typing});

  static const height = 46.0;

  /// Во сколько раз крупнее строка на большом экране (телефон — 1).
  static double scaleFor(Size size) => [size.width / 900, size.height / 560].reduce((a, b) => a < b ? a : b).clamp(1.0, 1.8).toDouble();

  /// Строка целиком, крупнее в [k] раз: разметка та же, что на телефоне, — только увеличена.
  static Widget scaled(double k, Widget child) {
    if (k <= 1) return child;
    return LayoutBuilder(
      builder: (context, box) => SizedBox(
        key: const Key('say-strip-scaled'),
        width: box.maxWidth,
        height: (height + 2) * k,
        child: FittedBox(
          alignment: Alignment.topCenter,
          child: SizedBox(width: box.maxWidth / k, height: height + 2, child: child),
        ),
      ),
    );
  }

  final GameScreenState screen;
  final _Say say;
  final ChatMessage? statement;
  final _Typing? typing;

  /// Чёрные роли: им ложь о своём письме — обычный приём.
  static bool _black(GameView v) => isBlackRole(v.me?.role);

  /// «Соврать о письме»: выбрать, какую карту называть своим письмом, и сразу начать показ на столе.
  Future<void> _lie(BuildContext context, MyLetter letter) async {
    if (!say.active) say.start();
    final before = screen.marks[letter.cardId]?.claim ?? letter.cardId;
    final confirmed = await LetterSheet.show(context, screen, letter);
    if (!context.mounted) return;
    final after = screen.marks[letter.cardId]?.claim ?? letter.cardId;
    if (say.active && (after != before || confirmed == true)) say.pick(after, hint: false);
  }

  Future<void> _send(BuildContext context) async {
    final v = screen.view!;
    final sent = await runAction(
      context,
      () => screen.ref.read(apiProvider).sendChat(v.gameId, _sayText(v, say), channel: 'public', cards: say.cards, cardNotes: say.notes),
    );
    if (sent != null) say.stop();
  }

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final children = <Widget>[];
    if (say.active) {
      final letter = v.me?.letters.where((l) => l.round == v.round).lastOrNull;
      // Что я называю своим письмом: если заранее сменил — сразу она; удержание — сменить.
      final thrown = letter == null ? null : screen.marks[letter.cardId]?.claim ?? letter.cardId;
      Future<void> change() async {
        if (letter == null) return;
        final before = screen.marks[letter.cardId]?.claim ?? letter.cardId;
        await LetterSheet.show(context, screen, letter);
        final after = screen.marks[letter.cardId]?.claim ?? letter.cardId;
        if (!say.active || after == before) return;
        if (say.isSource(before)) {
          say.replace(before, after);
        } else {
          say.pick(after, hint: false);
        }
      }
      children.addAll([
        for (final id in say.sources)
          Padding(
            padding: const EdgeInsets.only(right: 4),
            child: GestureDetector(
              key: Key('say-source-$id'),
              onTap: () => say.pick(id, hint: say.isHint(id)),
              onLongPress: id == thrown ? change : () => showCardZoom(context, id),
              child: Container(
                foregroundDecoration: BoxDecoration(
                  borderRadius: BorderRadius.circular(6),
                  border: Border.all(color: id == say.source ? AppColors.amber : AppColors.border, width: id == say.source ? 2.5 : 1),
                ),
                child: CardImage(key: id == say.source ? const Key('say-source') : null, cardId: id, size: 36, radius: 6),
              ),
            ),
          ),
        if (say.sources.isEmpty && thrown != null)
          GestureDetector(
            key: const Key('say-my-letter'),
            onTap: () => say.pick(thrown, hint: false),
            onLongPress: change,
            child: Tooltip(
              message: 'Моё письмо. Удержание — сменить карту, которую называю своей',
              child: Stack(clipBehavior: Clip.none, children: [
                Opacity(opacity: 0.7, child: CardImage(cardId: thrown, size: 36, radius: 6)),
                // Называю своим не то, что кидал, — себе напоминание: это ложь.
                if (letter != null && thrown != letter.cardId)
                  const Positioned(right: -4, top: -4, child: Icon(Icons.theater_comedy, key: Key('say-lying'), size: 16, color: AppColors.redBright)),
              ]),
            ),
          ),
        // Назвать своим письмом другую карту может каждый; чёрным — красным, детективу — неприметно.
        if (say.sources.isEmpty && letter != null)
          TextButton.icon(
            key: const Key('say-lie'),
            style: TextButton.styleFrom(foregroundColor: _black(v) ? AppColors.redBright : AppColors.muted, padding: const EdgeInsets.symmetric(horizontal: 6)),
            onPressed: change,
            icon: const Icon(Icons.theater_comedy_outlined, size: 18),
            label: Text(thrown != letter.cardId ? 'Другая ложь' : 'Соврать'),
          ),
        const SizedBox(width: 4),
        Expanded(
          child: Text(
            say.source == null
                ? letter != null && _black(v)
                    ? 'Нажмите своё письмо, чтобы связать его с полем, — или «Соврать»: назвать своим другую карту'
                    : 'Карты поля — ваша версия; улика слева — связать её с картами'
                : say.hint
                    ? 'Улика → карты поля: нажатие — указывает сюда, ещё раз — снять. Ещё улика — своим цветом'
                    : say.vanished.contains(say.source)
                        ? 'Моё письмо исчезло → карты поля: нажатие — «не эта», ещё раз — снять'
                        : 'Кидал эту → карты поля: раз — указывает, два — не эта',
            maxLines: 2,
            overflow: TextOverflow.ellipsis,
            style: const TextStyle(fontSize: 11, color: AppColors.muted),
          ),
        ),
        // Подсказку этого раунда никто не назвал своей — можно присвоить: она станет моим письмом.
        if ((say.hint && screen.marks[say.source]?.claimedBy == null ? _claimable(v, say.source) : null) case final hint?)
          TextButton(
            key: const Key('say-claim'),
            onPressed: () {
              final letter = v.me!.letters.where((l) => l.round == v.round).last;
              screen.saveMark(letter.cardId, (screen.marks[letter.cardId] ?? const CardMark()).copyWith(claim: hint));
              say.claim(hint);
            },
            child: const Text('Присвоить'),
          ),
        IconButton(key: const Key('say-cancel'), tooltip: 'Отменить показ', icon: const Icon(Icons.close), onPressed: say.stop),
        // Кнопка появляется, когда есть что отправить: отмеченные карты поля — «Выдвинуть версию».
        if (say.total > 0)
          FilledButton(
            key: const Key('say-send'),
            onPressed: () => _send(context),
            child: Text(say.sources.isEmpty ? 'Выдвинуть версию' : 'Связать'),
          ),
      ]);
    } else {
      final m = statement;
      if (m != null) {
        final typing = this.typing;
        children.addAll([
          Avatar(nickname: screen.nick(m.authorId), color: screen.colorOf(m.authorId), photoId: screen.photoOf(m.authorId), size: 26),
          const SizedBox(width: 6),
          Expanded(
            child: GestureDetector(
              onTap: typing?.complete,
              child: ListenableBuilder(listenable: typing?.textTicks ?? ValueNotifier(0), builder: (context, _) {
                final typed = typing?.current?.id == m.id ? typing!.text : _Typing.fullText(screen, m);
                final text = typing?.current?.id == m.id ? _Typing.tail(screen, m, typed) : typed;
                final trimmed = typed.trimRight().length - text.trimRight().length;
                final prefix = _Typing.prefixOf(screen, m).length;
                final removed = (m.spokenText ?? '').startsWith(tablePostPrefix) ? tablePostPrefix.length : 0;
                // Карты в реплике («место 2», «Подсказка р.2 №1») — картинками, а не словами.
                final parts = ChatCardText.parse(m, v.board, v.hints, text: text, bodyStart: prefix - trimmed - removed, contentStart: prefix);
                if (parts.every((p) => p.cardId == null)) {
                  return Text(text, key: const Key('say-statement'), maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 12));
                }
                return Text.rich(
                  TextSpan(children: [
                    for (var i = 0; i < parts.length; i++)
                      if (parts[i].cardId case final id?) ...[
                        TextSpan(text: parts[i].text),
                        WidgetSpan(
                          alignment: PlaceholderAlignment.middle,
                          child: Padding(
                            padding: const EdgeInsets.symmetric(horizontal: 1),
                            child: Tooltip(
                              message: parts[i].text,
                              child: GestureDetector(
                                key: Key('say-inline-${m.id}-$i'),
                                onTap: () => showCardZoom(context, id, caption: parts[i].text),
                                child: CardImage(cardId: id, size: 20, radius: 3),
                              ),
                            ),
                          ),
                        )
                      ] else
                        TextSpan(text: parts[i].text),
                  ]),
                  key: const Key('say-statement'),
                  maxLines: 2,
                  overflow: TextOverflow.ellipsis,
                  style: const TextStyle(fontSize: 12),
                );
              }),
            ),
          ),
        ]);
      } else {
        children.add(const Spacer());
      }
      final letters = v.me?.letters.where((l) => l.round == v.round).toList() ?? [];
      if (_canSay(v) && letters.isNotEmpty)
        children.add(PopupMenuButton<(MyLetter, bool)>(
          key: const Key('say-letter-menu'),
          tooltip: 'Рассказать о своём письме',
          onSelected: (choice) {
            final (letter, bluff) = choice;
            if (bluff) {
              _lie(context, letter);
            } else {
              final mark = screen.marks[letter.cardId];
              if (mark?.claim != null) screen.saveMark(letter.cardId, mark!.copyWith(clearClaim: true));
              say.start();
              say.pick(letter.cardId, hint: false);
            }
          },
          itemBuilder: (_) => [
            for (final letter in letters) ...[
              PopupMenuItem(
                value: (letter, false),
                child: ListTile(
                  contentPadding: EdgeInsets.zero,
                  leading: CardImage(cardId: letter.cardId, size: 36, radius: 5),
                  title: Text(letter.revealed == false ? 'Показать негативную проверку' : 'Показать своё письмо'),
                  subtitle: Text(letter.revealed == false ? 'Отметьте на поле, что проверяли' : _cardName(v, letter.cardId)),
                ),
              ),
              PopupMenuItem(
                key: Key('say-bluff-${letter.cardId}'),
                value: (letter, true),
                child: ListTile(contentPadding: EdgeInsets.zero, leading: const Icon(Icons.theater_comedy_outlined),
                    title: const Text('Соврать о письме'), subtitle: Text(letters.length == 1
                        ? 'Назвать своей другую карту' : 'Назвать другую карту вместо «${_cardName(v, letter.cardId)}»')),
              ),
            ],
          ],
          child: const Padding(padding: EdgeInsets.symmetric(horizontal: 6, vertical: 8),
              child: Text('Моё письмо ▾', style: TextStyle(color: AppColors.amber))),
        ));
      if (_canSay(v))
        // Рядом с чужим заявлением места мало — только значок; на пустой строке — с подписью.
        children.add(m != null
            ? IconButton(
                key: const Key('say-start'),
                tooltip: 'Показать на столе',
                onPressed: say.start,
                icon: const Icon(Icons.touch_app_outlined, color: AppColors.amber),
              )
            : TextButton.icon(
                key: const Key('say-start'),
                onPressed: say.start,
                icon: const Icon(Icons.touch_app_outlined, size: 18),
                label: const Text('Показать на столе'),
              ));
    }
    return Container(
      height: height,
      margin: const EdgeInsets.fromLTRB(6, 0, 8, 2),
      padding: const EdgeInsets.symmetric(horizontal: 6),
      decoration: BoxDecoration(
        color: say.active ? const Color(0xFF3A2B12) : AppColors.surface,
        borderRadius: BorderRadius.circular(12),
        border: Border.all(color: say.active ? AppColors.amber : AppColors.border),
      ),
      child: Row(children: children),
    );
  }
}

/// Голосование по ряду прямо на поле: какой ряд, сколько проголосовали, «Воздержаться».
class _VoteStrip extends StatelessWidget {
  const _VoteStrip({required this.screen, required this.stage});

  final GameScreenState screen;
  final VoteStage stage;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final finale = v.finale!;
    final voted = v.players.where((p) => p.hasActed).length;
    final can = v.can('CastVote');
    final label = 'Этап ${stage.index + 1} из ${finale.stagesTotal}: ${T.category(v.board[stage.row].category)}'
        '${stage.attempt > 1 ? ' · переголосование' : ''} — ${can ? 'выберите карту в подсвеченном ряду' : finale.hasMyVote ? 'ваш голос принят' : 'голосуют'}';
    return Container(
      key: const Key('vote-strip'),
      height: _SayStrip.height,
      margin: const EdgeInsets.fromLTRB(6, 0, 8, 2),
      padding: const EdgeInsets.symmetric(horizontal: 10),
      decoration: BoxDecoration(
        color: can ? const Color(0xFF3A2B12) : AppColors.surface,
        borderRadius: BorderRadius.circular(12),
        border: Border.all(color: can ? AppColors.amber : AppColors.border),
      ),
      child: Row(children: [
        const Icon(Icons.how_to_vote_outlined, size: 18, color: AppColors.amber),
        const SizedBox(width: 8),
        Expanded(child: Text(label, maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 12))),
        Text('$voted из ${v.players.length}', style: const TextStyle(fontSize: 11, color: AppColors.muted)),
        if (can)
          TextButton(
            key: const Key('vote-abstain'),
            onPressed: () => screen.send('CastVote', {'column': null, 'suspect': null}),
            child: const Text('Воздержаться'),
          ),
      ]),
    );
  }
}

/// Реплики за столом в человеческом темпе, как в визуальной новелле: печатаются по буквам со звуком,
/// карты подсвечиваются в тот момент, когда реплика до них доходит («Мотив 2»), остальные — по одной
/// после текста. Пришло несколько реплик подряд — идут по очереди, с паузой на чтение.
/// Разговор раунда под полем: чужие реплики слева с аватаром, свои — справа, как в мессенджере.
/// Реплику, которую ещё «печатают», видно по буквам; ждущие в очереди появятся, когда до них дойдёт.
class _Dialog extends StatelessWidget {
  const _Dialog({required this.screen, this.typing});

  final GameScreenState screen;
  final _Typing? typing;

  @override
  Widget build(BuildContext context) {
    final typing = this.typing;
    if (typing == null) return const SizedBox.shrink();
    return ListenableBuilder(
      listenable: Listenable.merge([typing, typing.textTicks]),
      builder: (context, _) {
        final v = screen.view!;
        final queued = typing.queuedIds;
        final lines = [
          for (final m in screen.chat)
            if (m.channel == 'public' && m.authorId != null && m.round == v.round && !queued.contains(m.id) &&
                (m.cardIds.isNotEmpty || (m.text ?? '').trim().isNotEmpty || m.kind != 'text'))
              m,
        ];
        if (lines.isEmpty) return const SizedBox.shrink();
        return ListView.builder(
          key: const Key('main-dialog'),
          reverse: true,
          padding: const EdgeInsets.fromLTRB(10, 4, 10, 6),
          itemCount: lines.length,
          itemBuilder: (context, i) => _bubble(context, lines[lines.length - 1 - i], typing),
        );
      },
    );
  }

  Widget _bubble(BuildContext context, ChatMessage m, _Typing typing) {
    final v = screen.view!;
    final mine = m.authorId == v.me?.id;
    final typed = typing.current?.id == m.id && typing.busy;
    final text = (m.spokenText ?? '').replaceFirst(tablePostPrefix, '');
    // Пока бот «печатает» — та же лента с картинками карт, только обрезанная по набранному.
    final shown = typed
        ? (typing.text.startsWith(_Typing.prefixOf(screen, m)) ? typing.text.substring(_Typing.prefixOf(screen, m).length) : typing.text)
        : text;
    final Widget body = !typed && m.kind != 'text' && text.isEmpty
        ? const Row(mainAxisSize: MainAxisSize.min, children: [
            Icon(Icons.mic_none, size: 15, color: AppColors.muted),
            SizedBox(width: 4),
            Text('голосовое', style: TextStyle(fontSize: 13)),
          ])
        : ChatCardText(message: m, parts: ChatCardText.parse(m, v.board, v.hints, text: shown), keyPrefix: 'dialog-inline', mentions: screen.mentions);
    final bubble = Container(
      key: Key('dialog-${m.id}'),
      constraints: BoxConstraints(maxWidth: MediaQuery.sizeOf(context).width * .78),
      padding: const EdgeInsets.fromLTRB(10, 6, 10, 7),
      margin: const EdgeInsets.symmetric(vertical: 3),
      decoration: BoxDecoration(
        color: mine ? AppColors.amber.withValues(alpha: .16) : AppColors.surface2,
        border: Border.all(color: mine ? AppColors.amber.withValues(alpha: .4) : AppColors.border),
        borderRadius: BorderRadius.only(
          topLeft: const Radius.circular(12),
          topRight: const Radius.circular(12),
          bottomLeft: Radius.circular(mine ? 12 : 3),
          bottomRight: Radius.circular(mine ? 3 : 12),
        ),
      ),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, mainAxisSize: MainAxisSize.min, children: [
        if (!mine)
          Text(screen.nick(m.authorId), style: TextStyle(fontSize: 11, fontWeight: FontWeight.w600, color: colorFromHex(screen.colorOf(m.authorId)))),
        body,
        if (m.cardIds.isNotEmpty)
          Wrap(spacing: 4, runSpacing: 4, children: [
            for (var i = 0; i < m.cardIds.length; i++)
              if (m.showsCard(i) && (!typed || typing.isRevealed(i))) GestureDetector(onTap: () => showCardZoom(context, m.cardIds[i], caption: m.noteFor(i)),
                child: CardImage(key: Key('dialog-card-${m.id}-$i'), cardId: m.cardIds[i], size: 36, radius: 5)),
          ]),
      ]),
    );
    final avatar = Avatar(nickname: screen.nick(m.authorId), color: screen.colorOf(m.authorId), photoId: screen.photoOf(m.authorId), size: 26);
    return Row(
      mainAxisAlignment: mine ? MainAxisAlignment.end : MainAxisAlignment.start,
      crossAxisAlignment: CrossAxisAlignment.end,
      children: mine
          ? [Flexible(child: bubble)]
          : [avatar, const SizedBox(width: 6), Flexible(child: bubble)],
    );
  }
}

class _Typing extends ChangeNotifier {
  _Typing(this.screen);

  final GameScreenState screen;
  static const tick = Duration(milliseconds: 40);

  ChatMessage? current;

  /// Каждая новая буква: слушают только строки с текстом, а не весь стол — иначе поле перестраивается 25 раз в секунду.
  final textTicks = ValueNotifier<int>(0);
  List<String> _letters = [];
  int shown = 0;
  final revealed = <int>{};
  final _mentionAt = <int, int>{};
  final _textCues = <({int start, String target, int? time})>[];
  String? focus;
  bool _withAudio = false;
  /// Начало названия карты → его конец (в буквах): картинку печать вставляет сразу, целиком.
  final _jumps = <int, int>{};
  final _queue = <ChatMessage>[];
  final _seen = <String>{};
  Timer? _timer;
  int _hold = 0, _pause = 0;
  /// До каких пор звучит голос текущей реплики: следующая не начинается и не обрывает его на полуслове.
  DateTime? _voiceUntil;

  /// Голос бота ждёт тишины: пока в голосовом чате говорит человек, бот «печатает…» и не перебивает.
  ChatMessage? _voiceWaiting;
  Voice? _botVoice;
  DateTime _lastTalk = DateTime.fromMillisecondsSinceEpoch(0);

  /// Сколько тишины нужно после человека, прежде чем бот заговорит.
  static const silence = Duration(milliseconds: 1200);

  bool get _peopleTalking =>
      screen.voiceStarted && screen.voiceChat.speaking.any((id) => !screen.isBot(id));
  bool _disposed = false;

  bool get busy => _timer != null;

  /// Реплики, до которых очередь ещё не дошла: в разговоре их пока не видно.
  Set<String> get queuedIds => {for (final m in _queue) m.id};

  /// Перед репликой — «печатает…», как в мессенджере: человек не выдаёт абзац мгновенно.
  String get text => _pause > 0 && current != null
      ? '${prefixOf(screen, current!)}печатает${'.' * (1 + (_pause ~/ 6) % 3)}'
      : _letters.take(shown).join();

  bool get thinking => _pause > 0;

  bool isRevealed(int index) => revealed.contains(index);

  static String prefixOf(GameScreenState screen, ChatMessage m) => '${screen.nick(m.authorId)}: ';

  /// В строке две строки текста: пока реплика печатается, видна строка, которую пишут сейчас (с именем),
  /// а не застывшее начало длинного объяснения.
  static String tail(GameScreenState screen, ChatMessage m, String typed) {
    final lines = typed.split('\n');
    if (lines.length < 2) return typed;
    final last = lines.last.isEmpty ? lines[lines.length - 2] : lines.last;
    return prefixOf(screen, m) + last;
  }

  static String fullText(GameScreenState screen, ChatMessage m) =>
      prefixOf(screen, m) + (m.spokenText ?? '').replaceFirst(tablePostPrefix, '');

  void sync({bool initial = false}) {
    final v = screen.view;
    if (v == null) return;
    final all = screen.chat.where((m) => m.channel == 'public' && m.authorId != null && m.round == v.round &&
        (m.cardIds.isNotEmpty || (m.text ?? '').trim().isNotEmpty)).toList();
    final fresh = all.where((m) => _seen.add(m.id)).toList();
    if (initial) {
      _show(all.lastOrNull, animate: false);
      return;
    }
    // History arrives asynchronously. Display its last line silently, without
    // replacing a live message that arrived while the request was in flight.
    final incoming = fresh.where((m) => screen.liveChatIds.contains(m.id)).toList();
    if (incoming.isEmpty && fresh.isNotEmpty && current == null && _queue.isEmpty) {
      _show(fresh.last, animate: false);
      return;
    }
    for (final m in incoming) {
      if (m.authorId == v.me?.id) {
        // Свою реплику не ждём: показываем сразу.
        _queue.clear();
        _show(m, animate: false);
      } else {
        _queue.add(m);
      }
    }
    if (_queue.length > 6) _queue.removeRange(0, _queue.length - 6);
    if (_timer == null && _queue.isNotEmpty) _show(_queue.removeAt(0));
  }

  void _show(ChatMessage? m, {bool animate = true}) {
    _timer?.cancel();
    _timer = null;
    _voiceUntil = null;
    _voiceWaiting = null;
    current = m;
    revealed.clear();
    _mentionAt.clear();
    focus = null;
    _withAudio = false;
    _textCues.clear();
    _letters = m == null ? [] : fullText(screen, m).characters.toList();
    if (m == null) {
      _notify();
      return;
    }
    final text = _letters.join();
    final v = screen.view!;
    final body = m.spokenText ?? '';
    for (final cue in m.cues) {
      if (cue.offset < 0 || cue.offset >= body.length) continue;
      final start = (prefixOf(screen, m) + body.substring(0, cue.offset)).characters.length;
      _textCues.add((start: start, target: cue.target, time: cue.atMs));
      final i = m.cardIds.indexOf(cue.target);
      if (i >= 0) _mentionAt.putIfAbsent(i, () => start);
    }
    _jumps.clear();
    for (final span in ChatCardText.cardSpans(m, v.board, v.hints, text)) {
      _jumps[text.substring(0, span.start).characters.length] = text.substring(0, span.end).characters.length;
    }
    for (var i = 0; i < m.cardIds.length; i++) {
      final note = m.noteFor(i) ?? '';
      // Карта, которую «кидал», и улика — с первой буквы: о них реплика.
      if (theorySource(note) && !_mentionAt.containsKey(i)) {
        revealed.add(i);
        continue;
      }
      for (final row in v.board) {
        final column = row.cards.indexOf(m.cardIds[i]);
        if (column < 0) continue;
        final category = RegExp.escape(T.category(row.category));
        final match = RegExp('$category\\s*(?:[—–:,-]\\s*)?(?:карт[аыу]\\s+)?${column + 1}(?![0-9])', caseSensitive: false)
            .firstMatch(text);
        if (match != null) _mentionAt.putIfAbsent(i, () => text.substring(0, match.start).characters.length);
      }
    }
    if (!animate) {
      shown = _letters.length;
      revealed.addAll(List.generate(m.cardIds.length, (i) => i));
      _notify();
      return;
    }
    shown = prefixOf(screen, m).characters.length.clamp(0, _letters.length);
    _hold = 0;
    // Пауза «печатает…» — от длины реплики: 0,6–2 с.
    _pause = (15 + _letters.length ~/ 12).clamp(15, 50);
    // Бот говорит голосом: слышно сразу, а текст идёт вровень с речью. Но людей не перебивает —
    // пока в голосовом чате кто-то говорит, бот «печатает…» и ждёт паузы.
    if (m.isVoice && screen.isBot(m.authorId) && screen.ref.read(soundSettingsProvider).botVoices) {
      if (_peopleTalking || DateTime.now().difference(_lastTalk) < silence) {
        if (_peopleTalking) _lastTalk = DateTime.now();
        _voiceWaiting = m;
        _pause = 1;
        _timer = Timer.periodic(tick, (_) => _step());
        _notify();
        return;
      }
      _speak(m);
      return;
    }
    _timer = Timer.periodic(tick, (_) => _step());
    _notify();
  }

  /// Голос бота пошёл: текст печатается вровень с речью.
  void _speak(ChatMessage m) {
    _timer?.cancel();
    _voiceWaiting = null;
    _pause = 0;
    final duration = m.durationMs ?? 0;
    final start = shown;
    final voice = screen.ref.read(voiceProvider);
    _botVoice = voice;
    _withAudio = duration > 0;
    // Allow time to fetch the clip. Playback position drives both the words and
    // the pointer, even when playback begins late.
    _voiceUntil = DateTime.now().add(Duration(milliseconds: duration + 5000));
    void released() {
      if (_disposed || current != m) return;
      _botVoice = null;
      _withAudio = false;
      _voiceUntil = null;
    }
    unawaited(voice.play(m.mediaId!, onComplete: released, onPosition: (pos) {
      if (_disposed || current != m || !_withAudio) return;
      final elapsed = pos.inMilliseconds;
      final past = _textCues.where((c) => c.time != null && c.time! <= elapsed).toList();
      final next = _textCues.where((c) => c.time != null && c.time! > elapsed).firstOrNull;
      final last = past.lastOrNull;
      final from = last == null ? start : (last.start + 1).clamp(start, _letters.length);
      final until = next?.start ?? _textCues.where((c) => c.time == null && c.start > from).firstOrNull?.start ?? _letters.length;
      final span = (next?.time ?? duration) - (last?.time ?? 0);
      final fraction = span <= 0 ? 1.0 : ((elapsed - (last?.time ?? 0)) / span).clamp(0.0, 1.0);
      final cursor = (from + (until - from) * fraction).floor().clamp(shown, _letters.length);
      shown = (_jumps[cursor] ?? cursor).clamp(shown, _letters.length);
      final before = revealed.length;
      for (final cue in past) {
        final index = m.cardIds.indexOf(cue.target);
        if (index >= 0) revealed.add(index);
      }
      final changed = focus != last?.target || before != revealed.length;
      focus = last?.target;
      changed ? _notify() : _tick();
    }).catchError((Object _) { released(); }));
    _timer = Timer.periodic(tick, (_) => _step());
    _notify();
  }

  void _step() {
    final m = current;
    if (m == null || _disposed) return;
    if (_voiceWaiting != null) {
      if (_peopleTalking) _lastTalk = DateTime.now();
      // Ждём тишины, но не бесконечно: через 20 с бот всё-таки скажет.
      if ((_peopleTalking || DateTime.now().difference(_lastTalk) < silence) && ++_hold < 20000 ~/ tick.inMilliseconds) {
        if (_hold % 6 == 0) _tick();
        return;
      }
      _hold = 0;
      _speak(m);
      return;
    }
    if (_pause > 0) {
      _pause--;
      // Конец паузы меняет вид строки («печатает…» → текст) — это видит весь стол.
      if (_pause == 0) {
        _notify();
      } else if (_pause % 6 == 0) {
        _tick();
      }
      return;
    }
    if (_withAudio) {
      if (_voiceUntil != null && DateTime.now().isBefore(_voiceUntil!)) return;
      _withAudio = false;
    }
    if (shown < _letters.length) {
      shown = _jumps[shown] ?? shown + 1;
      if (shown % 5 == 0 && _letters[shown - 1].trim().isNotEmpty) screen.ref.read(soundProvider).play(Sfx.typing);
      final before = revealed.length;
      final oldFocus = focus;
      if (!_withAudio) focus = _textCues.where((c) => c.start <= shown).lastOrNull?.target;
      for (final e in _mentionAt.entries) {
        if (e.value <= shown && (!_withAudio || !m.cues.any((c) => c.target == m.cardIds[e.key] && c.atMs != null))) revealed.add(e.key);
      }
      // Стол перестраиваем, только когда реплика дошла до новой карты (её отметка появляется на поле).
      revealed.length != before || focus != oldFocus ? _notify() : _tick();
      return;
    }
    // Attachments without a spoken mention belong to the finished report.
    if (revealed.length < m.cardIds.length) {
      revealed.addAll(List.generate(m.cardIds.length, (i) => i));
      _notify();
    }
    // Пауза на чтение, затем следующая реплика.
    final voice = _voiceUntil;
    if (++_hold >= 60 && (voice == null || !DateTime.now().isBefore(voice))) {
      _timer?.cancel();
      _timer = null;
      focus = null;
      _withAudio = false;
      if (_queue.isNotEmpty) _show(_queue.removeAt(0));
      _notify();
    }
  }

  /// Новая фаза: прежняя реплика больше не «текущая» (без уведомления — вызывается при сборке).
  void reset() {
    _pause = 0;
    _timer?.cancel();
    _timer = null;
    _queue.clear();
    current = null;
    focus = null;
    _withAudio = false;
    revealed.clear();
  }

  void complete() {
    final m = current;
    if (m == null) return;
    _pause = 0;
    shown = _letters.length;
    revealed.addAll(List.generate(m.cardIds.length, (i) => i));
    _hold = 0;
    _notify();
  }

  void _notify() {
    if (!_disposed) notifyListeners();
  }

  void _tick() {
    if (!_disposed) textTicks.value++;
  }

  @override
  void dispose() {
    _disposed = true;
    // Invalidate pending downloads too, so a clip cannot start on the next screen.
    if (_botVoice case final voice?) unawaited(voice.stopPlaying().catchError((Object _) {}));
    textTicks.dispose();
    _timer?.cancel();
    super.dispose();
  }
}

/// Выбор эмодзи — облачко над картой-смайликом: каждое нажатие — реакция, можно спамить.
class _EmojiBar extends StatelessWidget {
  const _EmojiBar({required this.screen, required this.onClose});

  final GameScreenState screen;
  final VoidCallback onClose;

  @override
  Widget build(BuildContext context) => Material(
        key: const Key('emoji-bar'),
        color: AppColors.surface2,
        elevation: 8,
        borderRadius: BorderRadius.circular(16),
        child: Padding(
          padding: const EdgeInsets.fromLTRB(6, 4, 2, 4),
          child: Row(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
            SizedBox(
              width: 6 * 44,
              child: Wrap(children: [
                for (final e in Reaction.allowed)
                  InkWell(
                    key: Key('emoji-$e'),
                    borderRadius: BorderRadius.circular(99),
                    onTap: () => screen.react(e),
                    child: SizedBox(width: 44, height: 44, child: Center(child: Text(e, style: const TextStyle(fontSize: 26)))),
                  ),
              ]),
            ),
            IconButton(
              tooltip: 'Скрыть эмодзи',
              visualDensity: VisualDensity.compact,
              icon: const Icon(Icons.close, size: 18),
              onPressed: onClose,
            ),
          ]),
        ),
      );
}

/// Летящие эмодзи: каждое поднимается снизу вверх и тает за [GameScreenState.reactionLife].
class _FlyingReactions extends StatelessWidget {
  const _FlyingReactions({required this.screen});

  final GameScreenState screen;

  @override
  Widget build(BuildContext context) => LayoutBuilder(builder: (context, box) {
        return Stack(children: [
          for (final r in screen.reactions)
              _Flying(
                key: ObjectKey(r),
                reaction: r,
                size: box.biggest,
              ),
        ]);
      });
}

class _Flying extends StatelessWidget {
  const _Flying({super.key, required this.reaction, required this.size});

  final Reaction reaction;
  final Size size;

  @override
  Widget build(BuildContext context) {
    // Дорожка по горизонтали — от отправителя и момента, чтобы спам не летел одной колонной.
    final lane = ((reaction.userId.hashCode ^ reaction.at.millisecondsSinceEpoch) % 1000) / 1000;
    return TweenAnimationBuilder<double>(
      tween: Tween(begin: 0, end: 1),
      duration: GameScreenState.reactionLife,
      builder: (context, t, child) => Positioned(
        left: 24 + lane * (size.width - 96),
        top: (size.height - 60) * (1 - t),
        child: Opacity(opacity: t < .8 ? 1 : (1 - t) * 5, child: child),
      ),
      child: Text(reaction.emoji, key: Key('flying-${reaction.emoji}'), style: const TextStyle(fontSize: 34)),
    );
  }
}

/// «Кто Убийца?»: игроки столбцами, под каждым — карты, за которые он голосовал по рядам.
/// Только выбор, без отметок верности: она закрыта до итогов. Нажатие на игрока — голос за него.
class _SuspectBoard extends StatelessWidget {
  const _SuspectBoard({required this.screen});

  final GameScreenState screen;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final finale = v.finale!;
    final stage = finale.currentStage!;
    final players = [...v.players]..sort((a, b) => a.seat.compareTo(b.seat));
    // Номер этапа → ряд; берём последнюю попытку голосования каждого игрока.
    final rowOfStage = {for (final o in finale.outcomes) if (o.kind == 'Row') o.stage: o.row};
    final picks = <String, Map<int, int>>{};
    final attempts = <(String, int), int>{};
    for (final vote in finale.votes) {
      final row = rowOfStage[vote.stage];
      if (row == null || vote.column == null) continue;
      if ((attempts[(vote.voter, row)] ?? -1) > vote.attempt) continue;
      attempts[(vote.voter, row)] = vote.attempt;
      (picks[vote.voter] ??= {})[row] = vote.column!;
    }
    // Голоса этого этапа (последняя попытка): кто за кого — портретами под столбцом подозреваемого.
    final latest = <String, VoteRecord>{};
    for (final vote in finale.votes) {
      if (vote.stage != stage.index || vote.suspect == null) continue;
      if ((latest[vote.voter]?.attempt ?? -1) <= vote.attempt) latest[vote.voter] = vote;
    }
    final order = _Board.tableOrder(v);
    return LayoutBuilder(builder: (context, box) {
      // На большом экране столбцы крупнее: по высоте и ширине окна, вместе с полем.
      final k = _SayStrip.scaleFor(MediaQuery.sizeOf(context));
      final rows = order.isEmpty ? 1 : order.length;
      final byHeight = (box.maxHeight - 150 * k) / rows - 4;
      final byWidth = (box.maxWidth - 16) / (players.isEmpty ? 1 : players.length) - 32;
      final card = [byHeight, byWidth].reduce((a, b) => a < b ? a : b).clamp(22.0, 56.0 * k).floorToDouble();
      final s = (card / 56).clamp(1.0, 1.8).toDouble();
      return Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(12, 4, 12, 4),
          child: Text('КТО УБИЙЦА?', style: heading(16 * s, spacing: 1)),
        ),
        Expanded(
          child: ListView(
            key: const Key('suspect-board'),
            scrollDirection: Axis.horizontal,
            padding: const EdgeInsets.symmetric(horizontal: 8),
            children: [
              for (final p in players)
                _suspect(context, v, stage, p, picks[p.id] ?? const {}, order, card, s,
                    [for (final r in latest.values) if (r.suspect == p.id) r.voter]),
            ],
          ),
        ),
      ]);
    });
  }

  Widget _suspect(BuildContext context, GameView v, VoteStage stage, PlayerInfo p, Map<int, int> picks, List<int> order, double card,
      double s, List<String> voters) {
    final candidate = stage.candidateSuspects.isEmpty || stage.candidateSuspects.contains(p.id);
    final selected = screen.target == p.id;
    final ghost = p.isGhost || p.knownRole == 'Ghost';
    return Opacity(
      opacity: candidate ? 1 : 0.45,
      child: GestureDetector(
        key: Key('suspect-${p.id}'),
        behavior: HitTestBehavior.opaque,
        onTap: candidate ? () => screen.tapPlayer(p.id) : null,
        child: Container(
          width: card + 26,
          margin: const EdgeInsets.only(right: 6),
          padding: const EdgeInsets.symmetric(vertical: 6),
          decoration: BoxDecoration(
            color: selected ? const Color(0xFF3A2B12) : AppColors.surface,
            borderRadius: BorderRadius.circular(12),
            border: Border.all(color: selected ? AppColors.amber : AppColors.border),
          ),
          child: Column(children: [
            Avatar(nickname: screen.nick(p.id), color: screen.colorOf(p.id), photoId: screen.photoOf(p.id), size: 30 * s,
                ring: selected ? AppColors.amber : (ghost ? AppColors.ice : null)),
            const SizedBox(height: 2),
            Text(p.id == v.me?.id ? 'Вы' : screen.nick(p.id), maxLines: 1, overflow: TextOverflow.ellipsis,
                style: TextStyle(fontSize: 10 * s, color: selected ? AppColors.amber : AppColors.text)),
            const SizedBox(height: 4),
            for (final r in order)
              Padding(padding: const EdgeInsets.only(bottom: 4), child: _vote(context, v, p, r, picks[r], card)),
            // Кто голосует за этого игрока — портреты голосовавших.
            if (voters.isNotEmpty) ...[
              const SizedBox(height: 4),
              Icon(Icons.how_to_vote, size: 14 * s, color: AppColors.amber),
              Wrap(key: Key('suspect-voters-${p.id}'), alignment: WrapAlignment.center, spacing: 2, runSpacing: 2, children: [
                for (final id in voters)
                  Tooltip(
                    message: screen.nick(id),
                    child: Avatar(nickname: screen.nick(id), color: screen.colorOf(id), photoId: screen.photoOf(id), size: 18 * s),
                  ),
              ]),
            ],
          ]),
        ),
      ),
    );
  }

  Widget _vote(BuildContext context, GameView v, PlayerInfo p, int r, int? c, double card) {
    if (c == null || c >= v.board[r].cards.length) return SizedBox(width: card, height: card);
    final id = v.board[r].cards[c];
    // Нажатие по столбцу — голос за игрока; карту крупно — долгим нажатием.
    return GestureDetector(
      onLongPress: () => showCardZoom(context, id, caption: '${screen.nick(p.id)} · ${T.category(v.board[r].category)}'),
      child: CardImage(key: Key('suspect-vote-${p.id}-$r'), cardId: id, size: card, radius: 6),
    );
  }
}

/// Цвет n-й улики в показе: первая — зелёная, как «указывает сюда», дальше — различимые на тёмном столе.
Color linkColor(int n) => const [
      AppColors.believed,
      Color(0xFF4FC3F7),
      Color(0xFFF2B33D),
      Color(0xFFB39DDB),
      Color(0xFFF5F5F5),
      Color(0xFF80CBC4),
    ][n % 6];

extension _OrFallback on List<Color> {
  List<Color> ifEmpty(Color fallback) => isEmpty ? [fallback] : this;
}

/// Рамка карты из одного или нескольких цветов (по цвету на каждую улику).
class _LinkBorder extends StatelessWidget {
  const _LinkBorder({super.key, required this.colors, required this.child, this.radius = 10, this.numbers = const []});

  final List<Color> colors;
  final Widget child;
  final double radius;

  /// Номера улик кружками в углу: цвета многих улик похожи, номер различим всегда.
  final List<int> numbers;

  @override
  Widget build(BuildContext context) {
    final framed = colors.length == 1
        ? Container(
            foregroundDecoration: BoxDecoration(border: Border.all(color: colors.first, width: 3), borderRadius: BorderRadius.circular(radius)),
            child: child,
          )
        : CustomPaint(foregroundPainter: _SegmentsPainter(colors, radius), child: child);
    if (numbers.isEmpty) return framed;
    return Stack(clipBehavior: Clip.none, children: [
      framed,
      Positioned(
        left: 2,
        top: 2,
        child: IgnorePointer(
          child: Row(mainAxisSize: MainAxisSize.min, children: [
            for (final n in numbers)
              Container(
                key: Key('link-number-$n'),
                margin: const EdgeInsets.only(right: 2),
                width: 16,
                height: 16,
                alignment: Alignment.center,
                decoration: BoxDecoration(color: linkColor(n - 1), shape: BoxShape.circle, border: Border.all(color: AppColors.bg, width: 1.5)),
                child: Text('$n', style: const TextStyle(fontSize: 9, fontWeight: FontWeight.w700, color: AppColors.bg)),
              ),
          ]),
        ),
      ),
    ]);
  }
}

class _SegmentsPainter extends CustomPainter {
  _SegmentsPainter(this.colors, this.radius);

  final List<Color> colors;
  final double radius;

  @override
  void paint(Canvas canvas, Size size) {
    final rect = Offset.zero & size;
    final n = colors.length;
    final paint = Paint()
      ..style = PaintingStyle.stroke
      ..strokeWidth = 3.5
      ..shader = SweepGradient(
        colors: [for (final c in colors) ...[c, c]],
        stops: [for (var i = 0; i < n; i++) ...[i / n, (i + 1) / n]],
      ).createShader(rect);
    canvas.drawRRect(RRect.fromRectAndRadius(rect.deflate(1.75), Radius.circular(radius)), paint);
  }

  @override
  bool shouldRepaint(_SegmentsPainter old) => old.colors.length != colors.length || !old.colors.every(colors.contains);
}

/// Подсказку этого раунда можно присвоить: она открылась в этом раунде, её никто не назвал своей,
/// а моё письмо раунда открылось и я его ещё ни с чем не связал.
String? _claimable(GameView v, String? hint) {
  if (hint == null) return null;
  final round = v.hints.where((h) => h.round == v.round).firstOrNull;
  final letter = v.me?.letters.where((l) => l.round == v.round).lastOrNull;
  if (round == null || !round.cards.contains(hint) || letter == null || letter.revealed != true) return null;
  return hint;
}


/// Вопрос мне: чья реплика, про какой ряд (если про ряд) и зовут ли голосовать вместе («Согласен?»).
typedef _Ask = ({ChatMessage q, int? row, bool agree, bool version, String? alias});

/// Последний вопрос мне в этом раунде, на который я ещё не ответил: «Ватсон, за какую карту в ряду «Место» …?»
_Ask? _askedMe(GameScreenState screen, _Say say) {
  final v = screen.view!;
  final me = v.me?.id;
  if (me == null) return null;
  final mine = screen.nick(me).trim().toLowerCase();
  final short = mine.startsWith('бот ') ? mine.substring(4) : mine;
  ChatMessage? q;
  for (final m in screen.chat) {
    if (m.channel != 'public' || m.round != v.round || m.authorId == null) continue;
    if (m.authorId == me) {
      // Моя расшифровка голоса — не ответ на вопрос: переспрос остаётся.
      if (!(m.text ?? '').startsWith('Голосом: ')) q = null;
      continue;
    }
    final text = (m.text ?? '').trim();
    final head = text.split(',').first.trim().toLowerCase();
    if (text.contains('?') && text.contains(',') && (head == mine || head == short)) q = m;
  }
  if (q == null || say.dismissed.contains(q.id)) return null;
  final text = q.text ?? '';
  int? row;
  final named = RegExp(r'в ряду «([^»]+)»').firstMatch(text)?[1]?.toLowerCase();
  if (named != null) {
    for (var i = 0; i < v.board.length; i++) {
      if (T.category(v.board[i].category).toLowerCase() == named) row = i;
    }
  }
  // Бот переспросил непонятное название: «Аня, «грабли» — это какая карта? Нажмите на неё».
  final alias = RegExp(r'«([^»]+)» — это какая карта').firstMatch(text)?[1];
  return (
    q: q,
    row: row,
    agree: text.contains('Согласен?'),
    version: row == null && alias == null && text.toLowerCase().contains('верси'),
    alias: alias,
  );
}

/// Ответ на переспрос: эта карта — то, что я назвал словом [ask.alias]. Сервер проверит и ответит от бота.
Future<void> _answerAlias(BuildContext context, GameScreenState screen, ChatMessage q, String id) async {
  final v = screen.view!;
  await runAction(context, () => screen.ref.read(apiProvider).voiceAlias(v.gameId, q.id, id));
}

/// Ответ на вопрос про ряд одним нажатием: «Марпл, в ряду «Место» голосую за Место 2.» и карта с заметкой.
Future<void> _answerRow(BuildContext context, GameScreenState screen, ChatMessage q, int row, String id) async {
  final v = screen.view!;
  final to = _callName(screen.nick(q.authorId));
  final category = T.category(v.board[row].category);
  await runAction(
    context,
    () => screen.ref.read(apiProvider).sendChat(v.gameId, '$to, в ряду «$category» голосую за ${_cardName(v, id)}.',
        channel: 'public', cards: [id], cardNotes: const ['думаю, эта']),
  );
}

/// Обращение, как за столом: «Марпл», а не «Бот Марпл».
String _callName(String nick) => nick.startsWith('Бот ') ? nick.substring(4) : nick;

/// Строка над полем, когда меня спросили: кто и о чём, и кнопки ответа.
class _AskStrip extends StatelessWidget {
  const _AskStrip({required this.screen, required this.say, required this.ask});

  final GameScreenState screen;
  final _Say say;
  final _Ask ask;

  Future<void> _reply(BuildContext context, String text) async {
    final v = screen.view!;
    await runAction(context, () => screen.ref.read(apiProvider).sendChat(v.gameId, text, channel: 'public'));
  }

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final q = ask.q;
    final to = _callName(screen.nick(q.authorId));
    final row = ask.row;
    final label = ask.alias != null
        ? '$to: «${ask.alias}» — это какая карта? Нажмите на неё${row != null ? ' в подсвеченном ряду' : ''}'
        : row != null
        ? '$to спрашивает про ряд «${T.category(v.board[row].category)}» — нажмите карту в подсвеченном ряду'
        : ask.agree
            ? '$to зовёт голосовать вместе'
            : '$to спрашивает вас';
    final buttons = <Widget>[
      if (ask.agree) ...[
        TextButton(key: const Key('ask-agree'), onPressed: () => _reply(context, '$to, согласен.'), child: const Text('Согласен')),
        TextButton(key: const Key('ask-disagree'), onPressed: () => _reply(context, '$to, не согласен.'), child: const Text('Не согласен')),
      ] else if (row == null && ask.alias == null)
        FilledButton(
          key: const Key('ask-version'),
          onPressed: () {
            say.start();
            say.replyTo = to;
          },
          child: const Text('Показать версию'),
        ),
      if (ask.alias != null)
        TextButton(key: const Key('alias-skip'), onPressed: () => _reply(context, '$to, не помню, какую имел в виду.'), child: const Text('Не помню'))
      else if (row != null)
        TextButton(key: const Key('ask-unsure'), onPressed: () => _reply(context, '$to, в этом ряду пока не уверен.'), child: const Text('Не уверен')),
    ];
    return Container(
      key: const Key('ask-strip'),
      height: _SayStrip.height,
      margin: const EdgeInsets.fromLTRB(6, 0, 8, 2),
      padding: const EdgeInsets.symmetric(horizontal: 6),
      decoration: BoxDecoration(
        color: const Color(0xFF3A2B12),
        borderRadius: BorderRadius.circular(12),
        border: Border.all(color: AppColors.amber),
      ),
      child: Row(children: [
        Avatar(nickname: screen.nick(q.authorId), color: screen.colorOf(q.authorId), photoId: screen.photoOf(q.authorId), size: 26),
        const SizedBox(width: 6),
        Expanded(
          child: Tooltip(
            message: q.text ?? '',
            child: Text(label, key: const Key('ask-label'), maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 12)),
          ),
        ),
        ...buttons,
        IconButton(key: const Key('ask-close'), tooltip: 'Не отвечать', icon: const Icon(Icons.close, size: 18), onPressed: () => say.dismiss(q.id)),
      ]),
    );
  }
}

/// Щипок по полю — приближение (до ×3), двигать приближенное поле — одним пальцем. Пока поле не приближено,
/// одиночные касания и прокрутка работают как раньше: перетаскивание включается только после щипка.
class _PinchBoard extends StatefulWidget {
  const _PinchBoard({required this.child});

  final Widget child;

  @override
  State<_PinchBoard> createState() => _PinchBoardState();
}

class _PinchBoardState extends State<_PinchBoard> {
  final _controller = TransformationController();
  bool _zoomed = false;

  @override
  void initState() {
    super.initState();
    _controller.addListener(_onChange);
  }

  void _onChange() {
    final zoomed = _controller.value.getMaxScaleOnAxis() > 1.02;
    if (zoomed != _zoomed) setState(() => _zoomed = zoomed);
  }

  @override
  void dispose() {
    _controller.removeListener(_onChange);
    _controller.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => InteractiveViewer(
        key: const Key('main-board-zoom'),
        transformationController: _controller,
        minScale: 1,
        maxScale: 3,
        panEnabled: _zoomed,
        clipBehavior: Clip.hardEdge,
        onInteractionEnd: (_) {
          // Почти исходный размер — ровно исходный, без сдвига: поле снова целиком.
          if (_controller.value.getMaxScaleOnAxis() < 1.08) _controller.value = Matrix4.identity();
        },
        child: widget.child,
      );
}


/// «Сожжённое» со слов игроков: какие карты каждый назвал своим письмом («кидал эту»). Это заявления, а не
/// настоящие письма — их видит только Призрак; карты Призрака (зацепка, подсказки) сюда не попадают.
List<({String author, String card, int round})> burnedClaims(GameScreenState screen) {
  final v = screen.view;
  if (v == null) return const [];
  final ghosts = {for (final p in v.players) if (p.isGhost || p.knownRole == 'Ghost') p.id};
  final hints = {for (final h in v.hints) ...h.cards};
  final seen = <String>{};
  final out = <({String author, String card, int round})>[];
  for (final m in screen.chat) {
    final a = m.authorId;
    if (m.channel != 'public' || a == null || ghosts.contains(a)) continue;
    for (var i = 0; i < m.cardIds.length && i < m.cardNotes.length; i++) {
      final card = m.cardIds[i];
      if (!m.cardNotes[i].startsWith('кидал') || hints.contains(card)) continue;
      // Одно заявление на игрока и раунд: если передумал — последнее.
      final key = '$a/${m.round}';
      if (seen.contains(key)) out.removeWhere((x) => x.author == a && x.round == m.round);
      seen.add(key);
      out.add((author: a, card: card, round: m.round));
    }
  }
  out.sort((x, y) => x.round.compareTo(y.round));
  return out;
}

/// Кнопка у лесенки подсказок: что игроки называли своими письмами.
class _BurnedButton extends StatelessWidget {
  const _BurnedButton({required this.screen});

  final GameScreenState screen;

  @override
  Widget build(BuildContext context) {
    final n = burnedClaims(screen).length;
    return Tooltip(
      message: 'Что игроки называли своими письмами',
      child: InkWell(
        key: const Key('burned-button'),
        borderRadius: BorderRadius.circular(12),
        onTap: () => showBurned(context, screen),
        child: Container(
          constraints: const BoxConstraints(minHeight: 40),
          padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 6),
          decoration: BoxDecoration(
            color: AppColors.surface,
            borderRadius: BorderRadius.circular(12),
            border: Border.all(color: AppColors.amber.withValues(alpha: .6)),
          ),
          // В узкой лесенке (телефон) кнопка ужимается целиком, а не вылезает за край.
          child: FittedBox(
            fit: BoxFit.scaleDown,
            child: Row(mainAxisSize: MainAxisSize.min, mainAxisAlignment: MainAxisAlignment.center, children: [
              const Icon(Icons.local_fire_department_outlined, size: 22, color: AppColors.amber),
              const SizedBox(width: 4),
              Text('$n', style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w600, color: AppColors.text)),
            ]),
          ),
        ),
      ),
    );
  }
}

/// Окно «сожжённых» карт: по раундам — кто какую карту назвал своим письмом.
Future<void> showBurned(BuildContext context, GameScreenState screen) => showModalBottomSheet<void>(
      context: context,
      isScrollControlled: true,
      builder: (context) {
        final claims = burnedClaims(screen);
        final rounds = {for (final c in claims) c.round}.toList()..sort();
        return SafeArea(
          child: ConstrainedBox(
            constraints: BoxConstraints(maxHeight: MediaQuery.sizeOf(context).height * .75),
            child: SingleChildScrollView(
              key: const Key('burned-sheet'),
              padding: const EdgeInsets.fromLTRB(16, 12, 16, 16),
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text('СОЖЖЁННЫЕ — СО СЛОВ ИГРОКОВ', style: heading(14, color: AppColors.ice, spacing: 1.5)),
                const SizedBox(height: 4),
                const Text('Какие карты игроки называли своими письмами. Это заявления: настоящие письма видит только Призрак.',
                    style: TextStyle(fontSize: 12, color: AppColors.muted)),
                for (final r in rounds) ...[
                  const SizedBox(height: 12),
                  Text('Раунд $r', style: const TextStyle(fontSize: 12, color: AppColors.dim)),
                  const SizedBox(height: 6),
                  Wrap(spacing: 10, runSpacing: 10, children: [
                    for (final c in claims.where((c) => c.round == r))
                      GestureDetector(
                        key: Key('burned-${c.author}-${c.round}'),
                        onTap: () => showCardZoom(context, c.card, caption: '${screen.nick(c.author)}: «кидал эту»'),
                        child: SizedBox(
                          width: 76,
                          child: Column(children: [
                            Stack(clipBehavior: Clip.none, children: [
                              CardImage(cardId: c.card, size: 76, radius: 8),
                              Positioned(
                                left: -4,
                                bottom: -4,
                                child: Avatar(nickname: screen.nick(c.author), color: screen.colorOf(c.author), photoId: screen.photoOf(c.author), size: 24),
                              ),
                            ]),
                            const SizedBox(height: 6),
                            Text(screen.nick(c.author), maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 11)),
                          ]),
                        ),
                      ),
                  ]),
                ],
              ]),
            ),
          ),
        );
      },
    );
