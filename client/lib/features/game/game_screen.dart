import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/gestures.dart' show PointerDeviceKind;
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../core/api.dart';
import '../../core/config.dart';
import '../../core/sound.dart';
import '../../core/sound_settings_sheet.dart';
import '../../core/realtime.dart';
import '../../core/lobby_preferences.dart';
import '../../core/session.dart' show prefsProvider, sessionProvider;
import '../../core/texts.dart';
import '../../core/voice.dart';
import '../../core/theme.dart';
import '../../models/models.dart';
import '../../widgets/common.dart';
import '../../widgets/connection_banner.dart';
import '../lobby/settings_sheet.dart';
import 'action_panel.dart';
import 'arrest_notice.dart';
import 'chat_card_text.dart';
import 'game_sheets.dart';
import 'game_state.dart';
import 'game_audio.dart';
import 'table_theory.dart';
import 'turn_notice.dart';
import 'voice_chat.dart';

part 'main_table.dart';
part 'seance_table.dart';

/// Экран партии: шапка, игроки, поле, подсказки по раундам, рука и главная кнопка хода.
class GameScreen extends ConsumerStatefulWidget {
  const GameScreen({super.key, required this.gameId});

  final String gameId;

  @override
  ConsumerState<GameScreen> createState() => GameScreenState();
}

class GameScreenState extends ConsumerState<GameScreen> {
  GameSnapshot? _snap;

  /// Живой голосовой чат партии. При входе к другим людям только слушаем.
  VoiceChat? _voiceChat;
  VoiceChat get voiceChat => _voiceChat ??= VoiceChat(ref.read(apiProvider), widget.gameId)..addListener(_onVoice);
  bool get voiceStarted => _voiceChat != null;
  void _listenToPlayers() {
    final snap = _snap;
    if (snap == null || snap.view.phase == 'Finished') return;
    if (snap.roster.any((p) => !p.isBot && p.id != snap.view.me?.id)) {
      unawaited(voiceChat.listen());
    }
  }
  String _speakingKey = '';

  /// Кто говорит вслух — подсвечиваем места; стол перестраиваем, только когда это поменялось.
  void _onVoice() {
    final key = (_voiceChat!.speaking.toList()..sort()).join(',');
    if (key == _speakingKey || !mounted) return;
    setState(() => _speakingKey = key);
  }
  late final GameAudio _audio;
  Timer? _audioTimer;
  bool _audioBaseline = false;
  bool _chatOpen = false;
  bool _audioActive = true;
  String? _error;
  final _subs = <StreamSubscription<Object?>>[];
  late final Realtime _realtime;
  late final AppLifecycleListener _lifecycle;
  final _scroll = ScrollController();
  final _panelKey = GlobalKey();

  /// Лобби партии — чтобы хост мог менять раунды, темп и таймеры прямо в игре.
  Lobby? lobby;

  /// Выбор игрока на текущем шаге: карты руки, улики ночи, письма в ящике, голос, цель.
  final selectedHand = <String>{};
  final selectedMailbox = <String>{};
  final truth = <int, int>{};
  int? voteColumn;
  String? target;
  final marks = <String, CardMark>{};

  /// Мои подозрения из заметок: id игрока → от −2 (точно чист) до 2 (это он!).
  final suspicion = <String, int>{};
  final chat = <ChatMessage>[];
  // Only hub events are live. History may arrive after the table is already visible.
  final liveChatIds = <String>{};
  final chatChanges = ValueNotifier<int>(0);

  /// Ход мысли ботов у доски улик (канал table) — отдельно от чата: без звука и счётчика.
  final thoughts = <ChatMessage>[];
  final thoughtChanges = ValueNotifier<int>(0);
  int unread = 0;

  /// Видно ли это сообщение в чате сейчас: общий канал — всегда; канал команды Убийцы — её участникам ночью и на охоте,
  /// Призраку — только на охоте (как в окне чата).
  bool chatReadable(ChatMessage m) {
    if (m.channel != 'killer_team') return true;
    final v = view;
    if (v == null) return false;
    final hunt = const {'Hunt', 'BlackmailerHunt'}.contains(v.phase);
    final team = const {'Killer', 'Accomplice'}.contains(v.me?.role);
    return (team && (hunt || v.phase == 'Night')) || (v.isGhost && hunt);
  }

  /// Эмодзи, что сейчас летят по столу (последние секунды), и счётчик у аватара отправителя.
  final reactions = <Reaction>[];
  final reactionChanges = ValueNotifier<int>(0);
  DateTime _reactedAt = DateTime(2000);

  static const reactionLife = Duration(seconds: 4);

  void addReaction(Reaction r) {
    final entry = Reaction(gameId: r.gameId, userId: r.userId, emoji: r.emoji, at: DateTime.now());
    reactions.add(entry);
    if (reactions.length > 40) reactions.removeAt(0);
    reactionChanges.value++;
    // Каждое эмодзи живёт свои секунды и исчезает само.
    Timer(reactionLife, () {
      if (!mounted || !reactions.remove(entry)) return;
      reactionChanges.value++;
    });
  }

  /// Сколько эмодзи игрок прислал за последние секунды — значок на аватаре.
  int reactionCount(String userId) => reactions.where((r) => r.userId == userId).length;

  /// Своя реакция: сразу летит у себя, не чаще раза в 0,4 с (сервер режет всплески сам).
  Future<void> react(String emoji) async {
    final now = DateTime.now();
    if (now.difference(_reactedAt) < const Duration(milliseconds: 400)) return;
    _reactedAt = now;
    final me = view?.me?.id;
    if (me != null) addReaction(Reaction(gameId: widget.gameId, userId: me, emoji: emoji, at: now));
    try {
      await _realtime.react(widget.gameId, emoji);
    } catch (_) {
      // Лимит или обрыв связи — реакция не важна, молча пропускаем.
    }
  }

  /// Широкий экран (компьютер): чат постоянно открыт справа, счётчик непрочитанного не нужен.
  bool chatDocked = false;

  /// Ширина, с которой игрок видит стол в три колонки: поле, ход партии, чат.
  static const wideFrom = 1000.0;
  static const dockChatFrom = 1400.0;

  /// Сколько раз экран сигналил «ваш ход» — для вспышки кнопки.
  int turnPulse = 0;
  bool _wasMyTurn = false;

  GameView? get view => _snap?.view;

  List<RosterEntry> get roster => _snap?.roster ?? const [];

  RosterEntry? rosterOf(String? id) {
    for (final r in roster) {
      if (r.id == id) return r;
    }
    return null;
  }

  String nick(String? id) => rosterOf(id)?.nickname ?? '?';

  String colorOf(String? id) => rosterOf(id)?.avatarColor ?? '#3D6A99';

  String? photoOf(String? id) => rosterOf(id)?.avatarId;

  bool isBot(String? id) => rosterOf(id)?.isBot ?? false;

  String? get lobbyId => _snap?.lobbyId;

  void openLobby(String id) => context.go('/lobby/$id');

  @override
  void initState() {
    super.initState();
    _audio = GameAudio(ref.read(soundProvider));
    _audioTimer = Timer.periodic(const Duration(milliseconds: 200), (_) {
      if (_audioActive && !_audioBaseline) _audio.tick(DateTime.now());
    });
    _realtime = ref.read(realtimeProvider);
    _subs.add(_realtime.connected.listen((connected) {
      if (!connected) _audioBaseline = true;
    }));
    _subs.add(_realtime.views.listen((u) {
      if (u.view.gameId != widget.gameId || !mounted) return;
      final current = _snap;
      if (current == null || u.view.version < current.view.version) return;
      if (_audioBaseline || !_audioActive) {
        _audio.baseline(u.view, u.deadline);
        _audioBaseline = false;
      } else {
        _audio.update(u.view, u.deadline);
      }
      setState(() {
        if (u.view.phase != current.view.phase || u.view.round != current.view.round) _resetSelection();
        _snap = current.withView(u.view, u.deadline);
      });
    }));
    _subs.add(_realtime.snapshots.listen((snap) {
      if (!mounted || snap.view.gameId != widget.gameId || snap.view.version < (view?.version ?? 0)) return;
      _audio.baseline(snap.view, snap.deadline);
      _audioBaseline = false;
      setState(() {
        if (snap.view.phase != view?.phase || snap.view.round != view?.round) _resetSelection();
        _snap = snap;
      });
    }));
    _subs.add(_realtime.chat.listen((m) {
      if (!mounted || chat.any((c) => c.id == m.id)) return;
      if (m.channel == 'table') {
        if (thoughts.any((t) => t.id == m.id)) return;
        thoughts.add(m);
        if (thoughts.length > 60) thoughts.removeRange(0, thoughts.length - 60);
        thoughtChanges.value++;
        return;
      }
      // Сообщение канала, который сейчас не показывается (команда Убийцы вне ночи и охоты, Призраку ночью), —
      // без звука и без счётчика: иначе видно, что «что-то написали», а прочитать нельзя.
      final readable = chatReadable(m);
      if (readable && !chatDocked && !_chatOpen && !_audioBaseline && _audioActive &&
          m.authorId != view?.me?.id && DateTime.now().difference(m.createdAt).abs() < const Duration(seconds: 10)) {
        ref.read(soundProvider).play(Sfx.chat);
      }
      liveChatIds.add(m.id);
      chat.add(m);
      if (readable && !chatDocked && !_chatOpen) unread++;
      chatChanges.value++;
    }));
    _subs.add(_realtime.reactions.listen((r) {
      // Свою реакцию уже показали сразу при отправке.
      if (!mounted || r.gameId != widget.gameId || r.userId == view?.me?.id) return;
      addReaction(r);
    }));
    _subs.add(_realtime.lobbyUpdates.listen((l) {
      if (mounted && l.id == lobbyId) setState(() => lobby = l);
    }));
    // Вернулись из фона: связь могла прерваться — подписываемся заново и перечитываем партию.
    _lifecycle = AppLifecycleListener(onResume: _resync, onStateChange: (state) {
      _audioActive = state == AppLifecycleState.resumed;
      _audioBaseline = true;
    });
    _load();
  }

  @override
  void setState(VoidCallback fn) {
    super.setState(fn);
    _checkTurn();
  }

  /// Ход перешёл к игроку: вибрация, вспышка кнопки и прокрутка к панели действий.
  void _checkTurn() {
    final v = view;
    final mine = v != null && needsMe(v);
    if (mine && !_wasMyTurn) {
      turnPulse++;
      HapticFeedback.mediumImpact();
      if (ActionPanel.cta(this) == null) {
        WidgetsBinding.instance.addPostFrameCallback((_) {
          final ctx = _panelKey.currentContext;
          if (ctx != null && ctx.mounted) {
            Scrollable.ensureVisible(ctx, duration: const Duration(milliseconds: 350), alignmentPolicy: ScrollPositionAlignmentPolicy.keepVisibleAtEnd);
          }
        });
      }
    }
    _wasMyTurn = mine;
  }

  Future<void> _resync() async {
    _audioBaseline = true;
    _listenToPlayers();
    try {
      await _realtime.resync();
    } catch (_) {
      // Не вышло — обновление придёт, когда хаб переподключится.
    }
  }

  Future<void> _load() async {
    try {
      final snap = await _realtime.subscribeGame(widget.gameId);
      if (!mounted) return;
      // Снимок — сразу, чтобы обновления по хабу, пришедшие во время загрузки чата, не терялись.
      final current = _snap;
      setState(() => _snap = current != null && current.view.version > snap.view.version ? current : snap);
      _listenToPlayers();

      _audio.baseline(_snap!.view, _snap!.deadline);
      _audioBaseline = false;
      final api = ref.read(apiProvider);
      // Каждая секция появляется сразу после своего ответа, независимо от остальных.
      Future<void> loadHistory() async {
        final history = await api.chat(widget.gameId);
        if (!mounted) return;
        final known = {for (final m in history) m.id};
        final live = chat.where((m) => !known.contains(m.id)).toList();
        chat
          ..clear()
          ..addAll(history.where((m) => m.channel != 'table'))
          ..addAll(live);
        chatChanges.value++;
      }

      Future<void> loadThoughts() async {
        final history = await api.thoughts(widget.gameId);
        if (!mounted) return;
        final known = {for (final m in history) m.id};
        final live = thoughts.where((m) => !known.contains(m.id)).toList();
        thoughts
          ..clear()
          ..addAll(history)
          ..addAll(live);
        thoughtChanges.value++;
      }

      Future<void> loadMarks() async {
        final savedMarks = await api.marks(widget.gameId);
        if (!mounted) return;
        setState(() => marks
          ..clear()
          ..addEntries(savedMarks.map((m) => MapEntry(m['cardId'] as String, CardMark.fromJson(m)))));
      }

      Future<void> loadNotes() async {
        final notes = await api.notes(widget.gameId);
        if (!mounted) return;
        setState(() => suspicion
          ..clear()
          ..addEntries(notes.map((n) => MapEntry(n['targetUserId'] as String, ((n['suspicion'] as num?) ?? 0).toInt()))));
      }

      Future<void> loadLobby() async {
        final lobbyId = snap.lobbyId;
        if (lobbyId != null && snap.view.me != null) {
          try {
            final l = await _realtime.subscribeLobby(lobbyId);
            if (mounted) setState(() => lobby = l);
          } catch (_) {
            // Лобби нужно только для настроек хоста.
          }
        }
      }

      Future<void> section(Future<void> Function() load, String label) async {
        try {
          await load();
        } catch (_) {
          if (mounted) {
            ScaffoldMessenger.of(context).showSnackBar(SnackBar(
              content: Text('Не удалось загрузить $label.'),
              action: SnackBarAction(label: 'Повторить', onPressed: () {
                if (mounted) unawaited(section(load, label));
              }),
            ));
          }
        }
      }
      await Future.wait([
        section(loadHistory, 'историю чата'),
        // Ход мысли ботов показывает только стол «Досье»; без него партия работает как раньше.
        loadThoughts().catchError((Object _) {}),
        if (snap.view.me != null) section(loadMarks, 'пометки карт'),
        if (snap.view.me != null) section(loadNotes, 'заметки'),
        loadLobby(),
      ]);
    } catch (e) {
      if (mounted) setState(() => _error = ApiError.from(e).message);
    }
  }

  void _resetSelection() {
    selectedHand.clear();
    selectedMailbox.clear();
    truth.clear();
    voteColumn = null;
    target = null;
  }

  @override
  void dispose() {
    _voiceChat?.removeListener(_onVoice);
    _voiceChat?.dispose();
    for (final s in _subs) {
      s.cancel();
    }
    _audioTimer?.cancel();
    _lifecycle.dispose();
    _scroll.dispose();
    chatChanges.dispose();
    reactionChanges.dispose();
    thoughtChanges.dispose();
    _realtime.forgetGame(widget.gameId);
    final l = lobby;
    if (l != null) _realtime.unsubscribeLobby(l.id);
    super.dispose();
  }

  /// Отправить команду. Новое состояние придёт по SignalR; если нет — перечитаем снимок.
  /// Если партия успела измениться (VERSION_CONFLICT), перечитываем её и, если ход ещё нужен, повторяем.
  /// Какой ход сейчас отправляется (null — никакой). Пока он в пути, рука и главная кнопка заблокированы:
  /// раньше ответ сервера иногда шёл ~20 с, и повторные нажатия снимали выбор карты.
  String? sending;

  /// Когда закончился прошлый ход и какой. Плейтест 08.11: «Оставить руку» шло долго, второе нажатие
  /// попадало уже в новую кнопку «Готов» — игрок оказывался готов, не собираясь.
  DateTime? _sentAt;
  String? _sentType;

  Future<void> send(String type, [Json payload = const {}]) async {
    if (sending != null) return;
    final last = _sentAt;
    if (last != null && type != _sentType && DateTime.now().difference(last) < const Duration(milliseconds: 900)) return;
    setState(() => sending = type);
    try {
      await _send(type, payload);
    } finally {
      _sentAt = DateTime.now();
      _sentType = type;
      if (mounted) setState(() => sending = null);
    }
  }

  Future<void> _send(String type, Json payload) async {
    final v = view;
    if (v == null) return;
    final api = ref.read(apiProvider);
    try {
      await api.command(widget.gameId, type, payload, v.version);
    } on ApiError catch (e) {
      if (e.code != 'VERSION_CONFLICT') {
        _snack(e.message);
        return;
      }

      if (!mounted) return;
      final fresh = await runAction(context, () => api.snapshot(widget.gameId));
      if (fresh == null || !mounted) return;
      _audio.baseline(fresh.view, fresh.deadline);
      setState(() => _snap = fresh);
      if (!fresh.view.can(type)) return;
      try {
        await api.command(widget.gameId, type, payload, fresh.view.version);
      } on ApiError catch (e2) {
        _snack(e2.message);
        return;
      }
    }

    if (!mounted) return;
    setState(_resetSelection);
    final fresh = await runAction(context, () => api.snapshot(widget.gameId));
    if (fresh != null && mounted && fresh.view.version >= (view?.version ?? 0)) {
      _audio.update(fresh.view, fresh.deadline);
      setState(() => _snap = fresh);
    }
  }

  /// Выложить изменения доски улик одним постом. TablePost нет в allowedCommands, поэтому при
  /// конфликте версий повторяем, только если доску по-прежнему можно менять. Выбор хода не сбрасываем.
  Future<bool> postTable(List<Json> ops) async {
    final v = view;
    if (v == null || ops.isEmpty) return false;
    final api = ref.read(apiProvider);
    final payload = {'ops': ops};
    try {
      await api.command(widget.gameId, 'TablePost', payload, v.version);
    } on ApiError catch (e) {
      if (e.code != 'VERSION_CONFLICT' || !mounted) {
        _snack(e.message);
        return false;
      }
      final fresh = await runAction(context, () => api.snapshot(widget.gameId));
      if (fresh == null || !mounted) return false;
      _audio.baseline(fresh.view, fresh.deadline);
      setState(() => _snap = fresh);
      if (!fresh.view.table.canPost) return false;
      try {
        await api.command(widget.gameId, 'TablePost', payload, fresh.view.version);
      } on ApiError catch (e2) {
        _snack(e2.message);
        return false;
      }
    }
    if (!mounted) return true;
    final fresh = await runAction(context, () => api.snapshot(widget.gameId));
    if (fresh != null && mounted && fresh.view.version >= (view?.version ?? 0)) {
      _audio.update(fresh.view, fresh.deadline);
      setState(() => _snap = fresh);
    }
    return true;
  }

  void _snack(String text) {
    if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(text)));
  }

  bool get isHost => lobby != null && lobby!.hostUserId == view?.me?.id;

  Future<void> editSettings() async {
    final l = lobby;
    if (l == null) return;
    final s = await SettingsSheet.show(context, l.settings, inGame: true, players: view?.players.length);
    if (s == null || !mounted) return;
    final updated = await runAction(context, () => ref.read(apiProvider).saveSettings(l.id, s));
    // Настройки, поменянные посреди партии, тоже запоминаются на следующие столы.
    if (updated != null) {
      final user = ref.read(sessionProvider).user;
      if (user != null) await ref.read(lobbyPreferencesProvider).save(user.id, s);
    }
    if (updated != null && mounted) setState(() => lobby = updated);
  }

  void refresh() => setState(() {});

  /// Прокрутить к месту, где нужно действие: панель хода (выбор игрока, письма Призрака, итоги).
  void scrollToAction() {
    final ctx = _panelKey.currentContext;
    if (ctx != null) {
      Scrollable.ensureVisible(ctx, duration: const Duration(milliseconds: 350), alignment: 0.05);
    } else if (_scroll.hasClients) {
      // Панель ещё не построена (далеко внизу списка) — едем в конец, она там.
      _scroll.animateTo(_scroll.position.maxScrollExtent, duration: const Duration(milliseconds: 350), curve: Curves.easeOut);
    }
  }

  void setSuspicion(String userId, int value) {
    if (mounted) setState(() => suspicion[userId] = value);
  }

  Future<void> openChat() async {
    unread = 0;
    chatChanges.value++;
    if (chatDocked) return;
    _chatOpen = true;
    try { await ChatSheet.show(context, this); } finally { _chatOpen = false; }
  }

  Future<void> saveMark(String cardId, CardMark mark) async {
    setState(() {
      if (mark.isEmpty) {
        marks.remove(cardId);
      } else {
        marks[cardId] = mark;
      }
    });
    await runAction(
      context,
      () => ref.read(apiProvider).saveMarks(widget.gameId, [for (final e in marks.entries) e.value.toJson(e.key)]),
    );
  }

  /// Стол крупно: поле и подсказки во весь экран с приближением пальцами.
  bool zoomed = false;

  /// Настройка «Классический стол»: прежняя раскладка вместо нового стола по наброску.
  // Основной адрес и «Досье» открываются с одного сайта и делят настройки браузера —
  // поэтому у каждой сборки свой ключ («Прежнее досье» не должно включать классический стол).
  static String get classicKey => AppConfig.dossierDesign ? 'dossier.classic' : 'table.classic.v2';

  bool get classicTable => ref.read(prefsProvider).getBool(classicKey) ?? false;

  /// Боком поле крупнее экрана и листается свайпом (по умолчанию) или целиком на экране.
  static const bigBoardKey = 'table.big';

  bool get bigBoard => ref.read(prefsProvider).getBool(bigBoardKey) ?? true;

  Future<void> setBigBoard(bool value) async {
    await ref.read(prefsProvider).setBool(bigBoardKey, value);
    if (mounted) setState(() {});
  }

  /// Вид стола игрока: основной или спиритический сеанс — переключается в меню партии в любой момент.
  static const seanceKey = 'table.seance';

  bool get seance => ref.read(prefsProvider).getBool(seanceKey) ?? false;

  Future<void> setSeance(bool value) async {
    await ref.read(prefsProvider).setBool(seanceKey, value);
    if (mounted) setState(() {});
  }

  /// Имена игроков для подсветки упоминаний в репликах: «Бот Ватсон» и «Ватсон»; моё имя — особым цветом.
  Map<String, Color> get mentions {
    final v = view;
    if (v == null) return const {};
    final out = <String, Color>{};
    for (final p in v.players) {
      final nick = this.nick(p.id);
      final color = p.id == v.me?.id ? ChatCardText.mentionMe : colorFromHex(colorOf(p.id));
      out[nick] = color;
      if (nick.startsWith('Бот ')) out[nick.substring(4)] = color;
    }
    return out;
  }

  /// Пометка карты вместе с проверками из реплик (кроме тех, с которыми я не согласен).
  /// Проверки из чата по картам: пересчитываются, когда меняется чат или подсказки, а не на каждый кадр стола.
  final _evidence = <String, List<CardEvidence>>{};
  Object? _evidenceKey;

  List<CardEvidence> _evidenceFor(String id) {
    final hints = view?.hints ?? const <HintGroup>[];
    final key = (chat.length, chat.lastOrNull?.id, hints.length, hints.fold<int>(0, (n, h) => n + h.cards.length));
    if (key != _evidenceKey) {
      _evidenceKey = key;
      _evidence.clear();
    }
    return _evidence.putIfAbsent(id, () => cardEvidence(chat, id, revealed: {for (final h in hints) ...h.cards}));
  }

  CardMark? effectiveMark(String id) {
    final base = marks[id];
    final auto = _evidenceFor(id).where((e) => !e.contradicted && !(base?.ignored.contains(e.key) ?? false)).toList();
    if (auto.isEmpty) return base;
    final m = base ?? const CardMark();
    // Считаем улики и письма, а не реплики: одно исчезнувшее письмо — один ✕, одна подсказка — одна ✓,
    // сколько бы раз и кто бы о них ни говорил.
    final crosses = {for (final e in auto) if (e.negative) e.sourceCard}.length;
    final checks = {for (final e in auto) if (!e.negative) e.sourceCard}.length;
    return m.copyWith(crosses: m.crosses + crosses, checks: m.checks + checks);
  }

  Future<void> setClassicTable(bool value) async {
    await ref.read(prefsProvider).setBool(classicKey, value);
    if (mounted) setState(() {});
  }

  void setZoomed(bool value) => setState(() => zoomed = value);

  /// Ряд, где сейчас выбирают карту: истина ночью, назвать улики, голосование по ряду.
  bool get choosingTruth =>
      view != null && (view!.can('ChooseTruth') || view!.can('NameTruth') || (view!.phase == 'Night' && view!.can('TeamSuggest')));

  /// Убийца берёт подсказку Сообщника целиком.
  void applyTruth(List<int> columns) {
    HapticFeedback.selectionClick();
    setState(() {
      truth.clear();
      for (var r = 0; r < columns.length; r++) {
        truth[r] = columns[r];
      }
    });
  }

  /// Убийца выбирает игрока, на которого указал Сообщник.
  void pickTarget(String id) => setState(() => target = id);

  void selectTruth(int row, int column) {
    HapticFeedback.selectionClick();
    setState(() {
      if (truth[row] == column) {
        truth.remove(row);
      } else {
        truth[row] = column;
      }
    });
  }

  /// Двойное нажатие ночью: карта крупно, выбрать можно и оттуда.
  void zoomTruthCard(int row, int column, String cardId) {
    final v = view!;
    showCardZoom(
      context,
      cardId,
      caption: '${T.category(v.board[row].category)}, карта ${column + 1}',
      actionLabel: truth[row] == column ? 'Снять выбор' : 'Выбрать',
      onAction: () => selectTruth(row, column),
    );
  }

  void tapCard(int row, int column, String cardId) {
    final v = view!;
    final stage = v.finale?.currentStage;
    if (choosingTruth) {
      // Нажатие или удержание — выбрать (можно перевыбирать в любом порядке), двойное нажатие — рассмотреть.
      selectTruth(row, column);
    } else if (v.can('CastVote') && stage != null && stage.isRow && stage.row == row) {
      // В ряду голосования выбираются только кандидаты; остальные карты не реагируют.
      if (stage.candidateColumns.contains(column)) setState(() => voteColumn = column);
    } else if (v.me != null) {
      MarkSheet.show(context, this, cardId);
    }
  }

  /// Можно выбрать игрока целью: голос за Убийцу, охота, «дать слово», выдвижение.
  bool get pickingPlayer {
    final v = view!;
    return v.can('HuntPick') || v.can('BlackmailerPick') || v.can('GiveFloor') ||
        (v.can('TeamSuggest') && v.phase != 'Night') ||
        (v.can('CastVote') && v.finale?.currentStage?.isRow == false);
  }

  void tapPlayer(String id) {
    final v = view!;
    if (pickingPlayer) {
      setState(() => target = target == id ? null : id);
    } else if (v.me != null && id == v.me!.id) {
      showRole();
    } else if (v.me != null) {
      NoteSheet.show(context, this, id);
    }
  }

  /// Своя роль — в любой момент партии нажатием на свой портрет: карта уже открыта, ниже — кто в команде.
  void showRole() {
    if (view?.me == null) return;
    showModalBottomSheet<void>(
      context: context,
      isScrollControlled: true,
      backgroundColor: AppColors.bg,
      builder: (context) => SizedBox(
        key: const Key('my-role-sheet'),
        height: MediaQuery.sizeOf(context).height * .72,
        child: _RoleScreen(screen: this, open: true),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final snap = _snap;
    if (snap == null) {
      return Scaffold(
        appBar: AppBar(title: const Text('ПАРТИЯ')),
        body: Center(
          child: _error == null
              ? const CircularProgressIndicator()
              : Column(mainAxisSize: MainAxisSize.min, children: [
                  Padding(padding: const EdgeInsets.all(16), child: Text(_error!, textAlign: TextAlign.center)),
                  FilledButton(
                    onPressed: () {
                      setState(() => _error = null);
                      _load();
                    },
                    child: const Text('Повторить'),
                  ),
                  TextButton(onPressed: () => context.go('/'), child: const Text('На главную')),
                ]),
        ),
      );
    }

    return Stack(fit: StackFit.expand, children: [
      _buildTable(context, snap),
      TurnNotice(snapshot: snap),
      ArrestNotice(key: ValueKey(snap.view.gameId), snapshot: snap),
      if (_voiceChat case final voice?)
        Positioned(
          top: 0,
          left: 0,
          right: 0,
          child: ListenableBuilder(
            listenable: voice,
            builder: (context, _) => !voice.playbackBlocked
                ? const SizedBox.shrink()
                : SafeArea(
                    child: Center(
                      child: FilledButton.icon(
                        onPressed: voice.resumePlayback,
                        icon: const Icon(Icons.volume_up),
                        label: const Text('Включить звук игроков'),
                      ),
                    ),
                  ),
          ),
        ),
    ]);
  }

  Widget _buildTable(BuildContext context, GameSnapshot snap) {
    final v = snap.view;
    if (zoomed) return _ZoomedTable(screen: this);
    // Новый стол: основной или сеанс по выбору в меню.
    // Зрителю (и экрану стола) — тот же новый стол, что игрокам: только без руки и своих действий.
    if ((v.me == null || v.phase != 'RoleReveal') && !classicTable) {
      chatDocked = false;
      return _MainTable(screen: this, seance: seance || AppConfig.dossierDesign);
    }
    final night = v.phase == 'Night' && (v.can('ChooseTruth') || v.can('TeamSuggest'));
    final finale = isFinale(v);
    final panelFirst = v.can('RevealHints') || const {'VoteTie', 'AwardNomination', 'AwardVoting', 'Finished'}.contains(v.phase);
    final width = MediaQuery.sizeOf(context).width;
    // Телефон боком: игроки колонкой слева, поле по высоте экрана, ход партии и рука справа.
    final landscape = v.me != null && v.phase != 'RoleReveal' && isCompactLandscape(context);
    final wide = width >= wideFrom && !(v.phase == 'RoleReveal') && !landscape;
    chatDocked = wide && width >= dockChatFrom;
    return Scaffold(
      backgroundColor: night ? AppColors.night : AppColors.bg,
      body: SafeArea(
        child: Column(children: [
          const ConnectionBanner(),
          _Header(screen: this, deadline: snap.deadline),
          // Раздача ролей на телефоне боком: карта роли важнее полосы игроков.
          if (!landscape && !(v.phase == 'RoleReveal' && isCompactLandscape(context))) _PlayersStrip(screen: this),
          if (v.phase == 'RoleReveal' && v.me != null)
            Expanded(child: _RoleScreen(screen: this))
          else if (landscape)
            Expanded(child: _LandscapeTable(screen: this, night: night, finale: finale))
          else if (wide)
            // Компьютер или планшет: поле крупно слева, ход партии и рука справа, на очень широком — ещё и чат.
            Expanded(child: _WideTable(screen: this, night: night, finale: finale))
          else if (v.me == null && MediaQuery.sizeOf(context).width >= 720)
            // Экран стола на планшете или ТВ: поле слева, ход партии и подсказки справа.
            Expanded(
              child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Expanded(
                  child: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 8, 16), children: [
                    _Board(screen: this, maxCard: 150),
                    TableStatements(screen: this),
                  ]),
                ),
                SizedBox(
                  width: 360,
                  child: ListView(padding: const EdgeInsets.fromLTRB(8, 4, 16, 16), children: [
                    ActionPanel(screen: this),
                    const SizedBox(height: 10),
                    _Hints(screen: this),
                  ]),
                ),
              ]),
            )
          else
          Expanded(
            child: ListView(
              controller: _scroll,
              padding: const EdgeInsets.fromLTRB(12, 4, 12, 16),
              children: [
                // Когда главное действие — в панели (письма Призрака, выбор игрока, итоги), панель идёт первой.
                if (panelFirst) ...[
                  KeyedSubtree(key: _panelKey, child: ActionPanel(screen: this)),
                  const SizedBox(height: 10),
                ],
                if (night) const _NightBanner(),
                _Board(screen: this),
                TableStatements(screen: this),
                const SizedBox(height: 10),
                _Hints(screen: this),
                if (v.me != null && v.me!.letters.isNotEmpty && !finale) ...[
                  const SizedBox(height: 10),
                  _MyLetters(screen: this),
                ],
                if (!panelFirst) ...[
                  const SizedBox(height: 10),
                  KeyedSubtree(key: _panelKey, child: ActionPanel(screen: this)),
                ],
              ],
            ),
          ),
          if (!wide && !landscape) _Dock(screen: this),
        ]),
      ),
    );
  }
}

/// Раздача ролей: большая карта рубашкой вверх, по нажатию — роль, подсказка и кто Призрак.
class _RoleScreen extends StatelessWidget {
  const _RoleScreen({required this.screen, this.open = false});

  final GameScreenState screen;

  /// Карта сразу лицом вверх (показ своей роли посреди партии).
  final bool open;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final me = v.me!;
    final ghost = v.players.where((p) => p.isGhost && p.id != me.id).firstOrNull;
    final team = v.players.where((p) => p.id != me.id && isKillerTeam(p.knownRole)).toList();
    Widget pill(String id, String text) => Container(
          padding: const EdgeInsets.fromLTRB(6, 6, 14, 6),
          decoration: BoxDecoration(color: AppColors.surface, borderRadius: BorderRadius.circular(99)),
          child: Row(mainAxisSize: MainAxisSize.min, children: [
            Avatar(nickname: screen.nick(id), color: screen.colorOf(id), photoId: screen.photoOf(id), size: 32),
            const SizedBox(width: 10),
            Flexible(child: Text(text, style: const TextStyle(fontSize: 14))),
          ]),
        );
    return LayoutBuilder(
      builder: (context, box) => SingleChildScrollView(
        padding: const EdgeInsets.fromLTRB(24, 12, 24, 16),
        child: Column(children: [
          Text(open ? 'ВАША РОЛЬ' : 'РАЗДАЧА РОЛЕЙ', style: const TextStyle(fontSize: 13, color: AppColors.muted, letterSpacing: 2)),
          const SizedBox(height: 16),
          RoleReveal(
            role: me.role,
            open: open,
            // Боком (телефон) текст роли — справа от карты, а не под ней за краем экрана.
            horizontal: box.maxWidth > box.maxHeight * 1.4,
            width: (box.maxHeight * (box.maxWidth > box.maxHeight * 1.4 ? 0.62 : 0.5) / 1.42).clamp(110.0, 260.0),
            footer: Column(children: [
              if (ghost != null) pill(ghost.id, 'Призрак — ${screen.nick(ghost.id)}. Видит истинные улики.'),
              for (final p in team) ...[
                const SizedBox(height: 8),
                pill(p.id, '${T.role(p.knownRole)} — ${screen.nick(p.id)}'),
              ],
            ]),
          ),
        ]),
      ),
    );
  }
}

/// Ночь для Убийцы: тёмная иллюстрация и красный заголовок.
class _NightBanner extends StatelessWidget {
  const _NightBanner();

  @override
  Widget build(BuildContext context) => Padding(
        padding: const EdgeInsets.only(bottom: 10),
        child: ClipRRect(
          borderRadius: BorderRadius.circular(14),
          child: SizedBox(
            height: 120,
            child: Stack(fit: StackFit.expand, children: [
              const Opacity(opacity: 0.55, child: AppImage('night', fit: BoxFit.cover)),
              const DecoratedBox(
                decoration: BoxDecoration(
                  gradient: LinearGradient(
                    begin: Alignment.topCenter,
                    end: Alignment.bottomCenter,
                    colors: [Colors.transparent, AppColors.night],
                  ),
                ),
              ),
              Padding(
                padding: const EdgeInsets.all(14),
                child: Column(mainAxisAlignment: MainAxisAlignment.end, crossAxisAlignment: CrossAxisAlignment.start, children: [
                  const Text('НОЧЬ · ВЫ — УБИЙЦА', style: TextStyle(fontSize: 12, color: AppColors.redSoft, letterSpacing: 2)),
                  const SizedBox(height: 4),
                  Text('ВЫБЕРИТЕ ИСТИННЫЕ УЛИКИ', style: heading(22, spacing: 1)),
                ]),
              ),
            ]),
          ),
        ),
      );
}

/// Шапка: «РАУНД 2 / 4», фаза (или «ВАШ ХОД»), таймер и меню.
class _Header extends StatelessWidget {
  const _Header({required this.screen, required this.deadline});

  final GameScreenState screen;
  final DateTime? deadline;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final mine = needsMe(v);
    final acted = v.players.where((p) => p.hasActed).length;
    final counted = const {'Mailbox', 'Refill', 'Voting', 'VoteTie', 'RoleReveal'}.contains(v.phase);
    final killerNight = v.phase == 'Night' && (v.can('ChooseTruth') || v.can('TeamSuggest'));
    final pillColor = killerNight ? AppColors.red : (mine ? AppColors.amber : AppColors.surface2);
    final pillText = killerNight ? AppColors.text : (mine ? AppColors.onAmber : AppColors.text);

    return Padding(
      padding: const EdgeInsets.fromLTRB(16, 8, 4, 4),
      child: Row(children: [
        if (v.round > 0)
          Text.rich(
            key: const Key('round'),
            TextSpan(children: [
              TextSpan(text: 'РАУНД ${v.round}'),
              TextSpan(text: ' / ${v.totalRounds}', style: const TextStyle(color: AppColors.dim)),
            ]),
            style: heading(MediaQuery.sizeOf(context).width < 360 ? 14 : 18, spacing: 1),
          )
        else
          Text('ПАРТИЯ', style: heading(18, spacing: 1)),
        const SizedBox(width: 8),
        Expanded(
          child: Center(
            child: AnimatedContainer(
              key: const Key('phase-pill'),
              duration: const Duration(milliseconds: 250),
              padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 6),
              decoration: BoxDecoration(color: pillColor, borderRadius: BorderRadius.circular(99)),
              child: Text(
                mine
                    ? 'Ваш ход · ${myTurnPhase(v)}'
                    : '${T.shortPhase(v.phase)}${counted && v.players.isNotEmpty ? ' · $acted из ${v.players.length}' : ''}',
                maxLines: 1,
                overflow: TextOverflow.ellipsis,
                style: TextStyle(fontSize: 13, color: pillText, fontWeight: mine ? FontWeight.w600 : FontWeight.w400),
              ),
            ),
          ),
        ),
        const SizedBox(width: 8),
        Flexible(child: Countdown(deadline: deadline)),
        if (v.board.isNotEmpty)
          IconButton(
            key: const Key('zoom-board'),
            tooltip: 'Стол крупно',
            visualDensity: VisualDensity.compact,
            icon: const Icon(Icons.zoom_in, color: AppColors.muted),
            onPressed: () => screen.setZoomed(true),
          ),
        PopupMenuButton<String>(
          tooltip: 'Меню партии',
          icon: const Icon(Icons.more_horiz, color: AppColors.muted),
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
              case 'new-table':
                screen.setClassicTable(false);
            }
          },
          itemBuilder: (_) => [
            if (v.me == null && screen.lobbyId != null)
              const PopupMenuItem(value: 'leave-viewing', child: Text('Завершить просмотр')),
            if (v.me != null)
              PopupMenuItem(value: 'new-table', child: Text(AppConfig.dossierDesign ? 'Сеанс' : 'Новый стол')),
            const PopupMenuItem(value: 'audio', child: Text('Звук и музыка')),
            if (screen.isHost) const PopupMenuItem(value: 'settings', child: Text('Раунды, темп и таймеры')),
            const PopupMenuItem(value: 'rules', child: Text('Правила')),
            const PopupMenuItem(value: 'home', child: Text('На главную')),
          ],
        ),
      ]),
    );
  }
}

class _PlayersStrip extends StatelessWidget {
  const _PlayersStrip({required this.screen});

  final GameScreenState screen;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final players = [...v.players]..sort((a, b) => a.seat.compareTo(b.seat));
    return SizedBox(
      height: 84,
      child: LayoutBuilder(builder: (context, box) {
        // Помещаются все — раскладываем по ширине, иначе листаем.
        final itemWidth = (box.maxWidth - 16) / players.length >= 50 ? (box.maxWidth - 16) / players.length : 54.0;
        return ListView(
          scrollDirection: Axis.horizontal,
          padding: const EdgeInsets.symmetric(horizontal: 8),
          children: [
            for (final p in players)
              SizedBox(
                width: itemWidth,
                child: _PlayerChip(screen: screen, player: p),
              ),
          ],
        );
      }),
    );
  }
}

class _PlayerChip extends StatelessWidget {
  const _PlayerChip({required this.screen, required this.player});

  final GameScreenState screen;
  final PlayerInfo player;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final p = player;
    final isMe = p.id == v.me?.id;
    final ghost = p.isGhost || p.knownRole == 'Ghost';
    final selected = screen.target == p.id;
    final speaking = (v.floorGrantedTo ?? v.currentSpeaker) == p.id;
    final arrested = v.finale?.arrested.contains(p.id) == true;
    final name = isMe ? 'Вы' : (ghost ? 'Призрак' : screen.nick(p.id));
    final nameColor = isMe ? AppColors.amber : (ghost ? AppColors.ice : AppColors.muted);
    final role = shownRole(v, p);
    final suspicionRole = !isMe && isKillerTeam(role);

    return GestureDetector(
      key: Key('player-${p.id}'),
      behavior: HitTestBehavior.opaque,
      onTap: () => screen.tapPlayer(p.id),
      child: Column(mainAxisAlignment: MainAxisAlignment.center, children: [
        Stack(clipBehavior: Clip.none, children: [
          AnimatedContainer(
            duration: const Duration(milliseconds: 200),
            padding: const EdgeInsets.all(2),
            decoration: BoxDecoration(
              shape: BoxShape.circle,
              boxShadow: selected ? [BoxShadow(color: AppColors.amber.withValues(alpha: 0.6), blurRadius: 10, spreadRadius: 1)] : null,
              border: Border.all(
                color: selected ? AppColors.amber : (speaking ? AppColors.ice : Colors.transparent),
                width: 2,
              ),
            ),
            child: Opacity(
              opacity: arrested ? 0.5 : 1,
              child: Avatar(
                nickname: screen.nick(p.id),
                color: screen.colorOf(p.id), photoId: screen.photoOf(p.id),
                size: 40,
                ring: isMe ? AppColors.amber : (ghost ? AppColors.ice : null),
              ),
            ),
          ),
          // Рация одна: в обсуждении — у говорящего, до него — у того, кто её получил.
          if (v.phase == 'Discussion' && v.isRadio ? speaking : v.radioHolder == p.id)
            const Positioned(top: -4, right: -4, child: _Radio()),
          if (p.hasActed)
            Positioned(
              bottom: -2,
              right: -2,
              child: Container(
                width: 16,
                height: 16,
                decoration: BoxDecoration(color: AppColors.ice, shape: BoxShape.circle, border: Border.all(color: AppColors.bg, width: 1.5)),
                alignment: Alignment.center,
                child: const Icon(Icons.check, size: 10, color: AppColors.bg),
              ),
            ),
          if (suspicionRole)
            Positioned(top: -4, left: -6, child: CountBadge(text: role == 'Killer' ? 'У' : 'С', color: AppColors.red))
          else if (!isMe && isGreenRole(role))
            Positioned(top: -4, left: -6, child: CountBadge(text: T.role(role).characters.first, color: AppColors.green))
          else if (!isMe && (screen.suspicion[p.id] ?? 0) > 0)
            Positioned(
              top: -4,
              left: -6,
              child: CountBadge(key: Key('suspect-${p.id}'), text: screen.suspicion[p.id]! >= 2 ? 'У!' : 'У?', color: AppColors.red),
            ),
          if (v.raisedHands.contains(p.id))
            const Positioned(left: -6, bottom: -2, child: Icon(Icons.pan_tool, size: 15, color: AppColors.amber)),
          // Призрак — значок-призрак у аватара, как реакция в мессенджере.
          if (ghost) Positioned(left: -6, bottom: -4, child: GhostBadge(key: Key('ghost-badge-${p.id}'))),
          if (arrested)
            const Positioned(left: -4, bottom: -2, child: Icon(Icons.lock, size: 15, color: AppColors.redBright)),
        ]),
        const SizedBox(height: 3),
        Text(
          name,
          maxLines: 1,
          overflow: TextOverflow.ellipsis,
          style: TextStyle(fontSize: 11, color: selected ? AppColors.amber : nameColor, fontWeight: selected ? FontWeight.w600 : null),
        ),
        if (role != null && !ghost && !isMe)
          Text(T.role(role), maxLines: 1, style: TextStyle(fontSize: 9, color: suspicionRole ? AppColors.redSoft : AppColors.dim)),
      ]),
    );
  }
}

class _Radio extends StatelessWidget {
  const _Radio();

  @override
  Widget build(BuildContext context) => Container(
        width: 20,
        height: 20,
        decoration: BoxDecoration(shape: BoxShape.circle, border: Border.all(color: AppColors.bg, width: 2)),
        child: const AppImage('radio', circle: true, width: 16, height: 16),
      );
}

/// Поле улик: жетоны категорий слева, номера столбцов сверху. Карты всегда умещаются по ширине.
class _Board extends StatelessWidget {
  const _Board({required this.screen, this.maxCard = 96, this.decorate, this.order, this.vertical = false, this.focusRow, this.reveal = false});

  /// Итоги: истина показана отдельно (золотая рамка и «истина»), своя версия — значком, а не рамкой.
  final bool reveal;

  /// Голосование по ряду на новом столе: этот ряд подсвечен, остальные приглушены.
  final int? focusRow;

  final GameScreenState screen;
  final double maxCard;
  final Widget Function(String, Widget)? decorate;

  /// Порядок показа рядов (индексы в v.board); null — как пришло с сервера.
  final List<int>? order;

  /// Новый стол: подписи рядов вертикально, без жетонов и номеров столбцов.
  final bool vertical;

  static const gap = 5.0;
  static const labelWidth = 46.0;
  static const verticalLabel = 18.0;

  /// Порядок рядов на новом столе — как в партии: названия рядов случайны, а загадывают
  /// и голосуют всегда сверху вниз.
  static List<int> tableOrder(GameView v) => [for (var i = 0; i < v.board.length; i++) i];

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final columns = v.board.isEmpty ? 5 : v.board.first.cards.length;
    final stage = v.finale?.currentStage;
    final outcomes = v.finale?.outcomes ?? const <VoteOutcome>[];
    final killerNight = v.phase == 'Night' && (v.can('ChooseTruth') || v.can('TeamSuggest'));
    // Сообщник ночью не выделяет карты рамкой — ставит «большой палец»; Убийца видит пальцы на картах.
    final suggesting = v.phase == 'Night' && v.can('TeamSuggest');
    // Итоговое голосование: на картах — никаких рамок версий и заметок, только белая рамка истины у чёрных,
    // Эксперта и Призрака (и свой голос).
    final plain = stage != null && stage.isRow && const {'Voting', 'VoteTie'}.contains(v.phase);
    final me = v.me?.id;
    List<String> thumbs(int r, int c) => [
          if (v.phase == 'Night')
            for (final s in v.teamSuggestions)
              if (s.from != me && s.columns != null && s.columns!.length > r && s.columns![r] == c) s.from,
          if (suggesting && screen.truth[r] == c && me != null) me,
        ];

    return LayoutBuilder(builder: (context, box) {
      // Карта = (ширина − колонка жетонов − промежутки) / столбцы, но не больше 96.
      var label = vertical ? verticalLabel : labelWidth;
      var size = ((box.maxWidth - label - gap * columns) / columns).clamp(24.0, maxCard).floorToDouble();
      // Крупные карты (планшет, компьютер) — жетоны рядов крупнее вместе с ними.
      if (size > 96 && !vertical) {
        label = (size * 0.55).clamp(labelWidth, 100.0).floorToDouble();
        size = ((box.maxWidth - label - gap * columns) / columns).clamp(24.0, maxCard).floorToDouble();
      }
      final token = label - 12;
      final rowsOrder = order ?? [for (var i = 0; i < v.board.length; i++) i];
      return Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        if (!vertical) ...[Row(children: [
          SizedBox(width: label),
          for (var c = 0; c < columns; c++)
            Container(
              width: size,
              margin: const EdgeInsets.only(left: gap),
              alignment: Alignment.center,
              child: Text('${c + 1}', style: heading(11, color: AppColors.dim, spacing: 0)),
            ),
        ]),
        const SizedBox(height: 4)],
        for (final r in rowsOrder)
          _focus(r, Padding(
            padding: const EdgeInsets.only(bottom: gap),
            child: Row(children: [
              if (vertical)
                _dimOutside(r, false, SizedBox(
                  width: label,
                  height: size,
                  child: RotatedBox(
                    quarterTurns: 3,
                    child: FittedBox(
                      // Низкий ряд (телефон боком): длинная подпись ужимается, а не обрезается.
                      fit: BoxFit.scaleDown,
                      child: Text(
                        T.category(v.board[r].category).toUpperCase(),
                        key: Key('row-label-$r'),
                        maxLines: 1,
                        overflow: TextOverflow.fade,
                        softWrap: false,
                        style: heading(11, color: AppColors.ice, spacing: 1.5),
                      ),
                    ),
                  ),
                ))
              else
              SizedBox(
                width: label,
                child: Column(mainAxisSize: MainAxisSize.min, children: [
                  AppImage(categoryToken(v.board[r].category), key: Key('token-$r'), width: token, height: token, circle: true),
                  const SizedBox(height: 1),
                  Text(
                    T.category(v.board[r].category).toUpperCase(),
                    maxLines: 1,
                    overflow: TextOverflow.fade,
                    softWrap: false,
                    style: heading((token * 0.25).clamp(8.5, 15.0), color: AppColors.ice, spacing: 0.5),
                  ),
                ]),
              ),
              for (var c = 0; c < v.board[r].cards.length; c++)
                Padding(
                  padding: const EdgeInsets.only(left: gap),
                  child: GestureDetector(
                    key: Key('board-$r-$c'),
                    onTap: () => screen.tapCard(r, c, v.board[r].cards[c]),
                    onDoubleTap: screen.choosingTruth ? () => screen.zoomTruthCard(r, c, v.board[r].cards[c]) : null,
                    onLongPress: v.me == null
                        ? null
                        : screen.choosingTruth
                            ? () => screen.selectTruth(r, c)
                            : () {
                            final id = v.board[r].cards[c];
                            final m = screen.marks[id] ?? const CardMark();
                            HapticFeedback.selectionClick();
                            screen.saveMark(id, m.copyWith(believed: !m.believed));
                          },
                    child: _dimOutside(r, outcomes.any((o) => o.kind == 'Row' && o.row == r && o.column == c), _decorate(v.board[r].cards[c], BoardCard(
                      cardId: v.board[r].cards[c],
                      size: size,
                      onChecks: v.me != null && v.phase == 'Discussion' ? () => MarkSheet.show(context, screen, v.board[r].cards[c]) : null,
                      mark: screen.effectiveMark(v.board[r].cards[c]),
                      isTruth: v.truth != null && v.truth!.length > r && v.truth![r] == c,
                      thumbs: thumbs(r, c),
                      reveal: reveal,
                      chosen: (!suggesting && screen.truth[r] == c) ||
                          (stage != null && stage.isRow && stage.row == r && (screen.voteColumn ?? v.finale?.myVoteColumn) == c),
                      chosenColor: killerNight ? AppColors.redBright : AppColors.amber,
                      voted: outcomes.any((o) => o.kind == 'Row' && o.row == r && o.column == c),
                      dimmed: stage != null && stage.isRow && stage.row == r && !stage.candidateColumns.contains(c),
                      active: !plain && stage != null && stage.isRow && stage.row == r && stage.candidateColumns.contains(c),
                      plain: plain,
                    ))),
                  ),
                ),
            ]),
          )),
      ]);
    });
  }

  /// Голосуем по ряду: остальные ряды приглушены, но выбранная столом карта прошлых рядов остаётся яркой —
  /// видно, на чём стол уже сошёлся.
  Widget _dimOutside(int row, bool voted, Widget child) {
    final f = focusRow;
    if (f == null || row == f || voted) return child;
    return Opacity(opacity: .4, child: child);
  }

  Widget _focus(int row, Widget child) {
    final f = focusRow;
    if (f == null || row != f) return child;
    return Container(
      key: Key('focus-row-$row'),
      decoration: BoxDecoration(
        borderRadius: BorderRadius.circular(12),
        boxShadow: [BoxShadow(color: AppColors.amber.withValues(alpha: .35), blurRadius: 16, spreadRadius: 1)],
      ),
      child: child,
    );
  }

  Widget _decorate(String id, Widget child) => decorate?.call(id, child) ?? child;
}

/// Карта поля с пометками: ✕ — красный бейдж слева, ✓ — зелёный справа, «считаю истинной» — зелёная рамка.
class BoardCard extends StatelessWidget {
  const BoardCard({
    super.key,
    required this.cardId,
    required this.size,
    required this.mark,
    this.onChecks,
    this.isTruth = false,
    this.chosen = false,
    this.chosenColor = AppColors.amber,
    this.voted = false,
    this.dimmed = false,
    this.active = false,
    this.thumbs = const [],
    this.reveal = false,
    this.plain = false,
  });

  /// Итоговое голосование: без рамки «считаю истинной» — остаются только истина и свой голос.
  final bool plain;

  /// Итоги партии: истина — золотой рамкой с подписью, своя версия («считаю истинной») — значком.
  final bool reveal;

  /// Кто из команды Убийцы советует эту карту ночью (значок «большой палец»).
  final List<String> thumbs;

  final String cardId;
  final double size;
  final CardMark? mark;
  final VoidCallback? onChecks;
  final bool isTruth;
  final bool chosen;
  final Color chosenColor;
  final bool voted;
  final bool dimmed;
  final bool active;

  @override
  Widget build(BuildContext context) {
    final m = mark;
    final believed = m?.believed == true && !plain;
    final (Color borderColor, double borderWidth) = reveal
        ? (isTruth ? (AppColors.amberLight, 4) : (AppColors.border, 1))
        : chosen
        ? (chosenColor, 3)
        : believed
            ? (AppColors.believed, 3)
            : isTruth
                ? (AppColors.ice, 2.5)
                : active
                    ? (AppColors.amber.withValues(alpha: 0.6), 1.5)
                    : (AppColors.border, 1);
    final crossedOut = (m?.crosses ?? 0) >= 3 && !believed && !plain;
    final radius = (size * 0.16).clamp(4.0, 12.0);
    final badge = size >= 44 ? 10.0 : 8.0;

    return Opacity(
      opacity: dimmed ? 0.3 : (crossedOut ? 0.55 : 1),
      child: Container(
        width: size,
        height: size,
        decoration: BoxDecoration(
          borderRadius: BorderRadius.circular(radius),
          boxShadow: reveal
              ? (isTruth ? [BoxShadow(color: AppColors.amber.withValues(alpha: 0.55), blurRadius: 14, spreadRadius: 2)] : null)
              : chosen || believed
              ? [BoxShadow(color: (chosen ? chosenColor : AppColors.believed).withValues(alpha: 0.35), blurRadius: 0, spreadRadius: 2)]
              : null,
        ),
        // Рамка рисуется поверх картинки и не увеличивает карту — поле не вылезает за экран.
        foregroundDecoration: BoxDecoration(
          borderRadius: BorderRadius.circular(radius),
          border: Border.all(color: borderColor, width: borderWidth),
        ),
        child: Stack(children: [
          CardImage(cardId: cardId, size: size, radius: radius),
          if (m != null && m.crosses > 0)
            Positioned(left: 2, top: 2, child: GestureDetector(onTap: onChecks, child: CountBadge(key: Key('x-$cardId'), icon: Icons.close, text: '${m.crosses}', color: AppColors.red, fontSize: badge))),
          if (m != null && m.checks > 0)
            Positioned(right: 2, top: 2, child: GestureDetector(onTap: onChecks, child: CountBadge(key: Key('v-$cardId'), icon: Icons.check, text: '${m.checks}', color: AppColors.green, fontSize: badge))),
          if (thumbs.isNotEmpty)
            Positioned(
              right: 2,
              bottom: 2,
              child: Container(
                key: Key('thumb-$cardId'),
                padding: const EdgeInsets.symmetric(horizontal: 4, vertical: 2),
                decoration: BoxDecoration(color: AppColors.amber, borderRadius: BorderRadius.circular(99)),
                child: Row(mainAxisSize: MainAxisSize.min, children: [
                  Icon(Icons.thumb_up, size: size * 0.2, color: AppColors.onAmber),
                  if (thumbs.length > 1) Text(' ${thumbs.length}', style: TextStyle(fontSize: size * 0.16, color: AppColors.onAmber, fontWeight: FontWeight.w700)),
                ]),
              ),
            ),
          if (reveal && isTruth)
            Positioned(
              left: 0,
              right: 0,
              bottom: 0,
              child: Container(
                key: Key('truth-$cardId'),
                padding: const EdgeInsets.symmetric(vertical: 2),
                decoration: BoxDecoration(
                  color: AppColors.amber,
                  borderRadius: BorderRadius.vertical(bottom: Radius.circular(radius)),
                ),
                alignment: Alignment.center,
                child: Text('ИСТИНА', style: TextStyle(fontSize: (size * 0.11).clamp(8.0, 14.0), color: AppColors.onAmber, fontWeight: FontWeight.w700, letterSpacing: 1)),
              ),
            ),
          if (reveal && believed)
            Positioned(
              left: 2,
              top: 2,
              child: Container(
                key: Key('mine-$cardId'),
                padding: const EdgeInsets.all(2),
                decoration: const BoxDecoration(color: AppColors.believed, shape: BoxShape.circle),
                child: Icon(Icons.person, size: size * 0.16, color: AppColors.bg),
              ),
            ),
          if (voted)
            Positioned(
              left: 2,
              bottom: 2,
              child: Container(
                padding: const EdgeInsets.all(2),
                decoration: const BoxDecoration(color: AppColors.amber, shape: BoxShape.circle),
                child: Icon(Icons.how_to_vote, size: size * 0.18, color: AppColors.onAmber),
              ),
            ),
        ]),
      ),
    );
  }
}

/// Подсказки Призрака по раундам и жетон «исчезло ×N».
class _Hints extends StatelessWidget {
  const _Hints({required this.screen, this.size = 40});

  final GameScreenState screen;
  final double size;

  GameView get view => screen.view!;

  @override
  Widget build(BuildContext context) {
    if (view.hints.isEmpty && view.vanishedCount == 0) return const SizedBox.shrink();
    return Panel(
      padding: const EdgeInsets.fromLTRB(12, 8, 12, 8),
      child: IntrinsicHeight(
        child: Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Expanded(
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text('ПОДСКАЗКИ ПО РАУНДАМ', style: sectionLabel()),
              const SizedBox(height: 6),
              SingleChildScrollView(
                scrollDirection: Axis.horizontal,
                child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  for (final h in view.hints)
                    Padding(
                      padding: const EdgeInsets.only(right: 14),
                      child: Column(children: [
                        Text(h.round == 0 ? 'зацепка' : 'р. ${h.round}', style: const TextStyle(fontSize: 10, color: AppColors.muted)),
                        const SizedBox(height: 4),
                        if (h.cards.isEmpty)
                          Container(
                            width: size,
                            height: size,
                            decoration: BoxDecoration(
                              borderRadius: BorderRadius.circular(8),
                              border: Border.all(color: AppColors.border),
                            ),
                            alignment: Alignment.center,
                            child: const Text('пусто', style: TextStyle(fontSize: 9, color: AppColors.dim)),
                          )
                        else
                          for (final c in h.cards)
                            Padding(
                              padding: const EdgeInsets.only(bottom: 4),
                              child: GestureDetector(
                                key: Key('hint-$c'),
                                onTap: () => screen.view?.me == null
                                    ? showCardZoom(context, c, caption: h.round == 0 ? 'Первая зацепка' : 'Подсказка раунда ${h.round}')
                                    : HintSheet.show(context, screen, c, h.round),
                                onLongPress: () => showCardZoom(context, c),
                                child: Stack(clipBehavior: Clip.none, children: [
                                  CardImage(cardId: c, size: size, radius: 8),
                                  // Кто сказал, что это его письмо.
                                  if (screen.marks[c]?.claimedBy case final who?)
                                    Positioned(
                                      right: -4,
                                      bottom: -4,
                                      child: Avatar(key: Key('claimed-$c'), nickname: screen.nick(who), color: screen.colorOf(who), photoId: screen.photoOf(who), size: 18),
                                    ),
                                ]),
                              ),
                            ),
                      ]),
                    ),
                ]),
              ),
            ]),
          ),
          if (view.vanishedCount > 0)
            Container(
              width: 70,
              margin: const EdgeInsets.only(left: 8),
              padding: const EdgeInsets.only(left: 10),
              decoration: const BoxDecoration(border: Border(left: BorderSide(color: AppColors.border))),
              child: Column(mainAxisAlignment: MainAxisAlignment.center, children: [
                const AppImage('vanished', width: 36, height: 36, circle: true),
                Text('× ${view.vanishedCount}', style: heading(16, spacing: 0.5)),
                Text('исчезло писем: ${view.vanishedCount}', textAlign: TextAlign.center, style: const TextStyle(fontSize: 9, color: AppColors.muted)),
              ]),
            ),
        ]),
      ),
    );
  }
}

/// Нижняя панель: рука и главная кнопка хода + чат. Когда ждут игрока — янтарная кнопка со вспышкой.
/// Широкий экран игрока: поле во всю высоту, справа панель хода, подсказки и рука; при ширине от 1400 — чат.
class _WideTable extends StatelessWidget {
  const _WideTable({required this.screen, required this.night, required this.finale});

  final GameScreenState screen;
  final bool night;
  final bool finale;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final rows = v.board.isEmpty ? 4 : v.board.length;
    return Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
      Expanded(
        child: LayoutBuilder(builder: (context, box) {
          // Карта такая, чтобы всё поле помещалось по высоте без прокрутки.
          final byHeight = ((box.maxHeight - 56 - (night ? 96 : 0)) / rows - _Board.gap).clamp(56.0, 180.0).floorToDouble();
          return ListView(
            key: const Key('wide-board'),
            padding: const EdgeInsets.fromLTRB(16, 4, 12, 16),
            children: [
              if (night) const _NightBanner(),
              Center(child: _Board(screen: screen, maxCard: byHeight)),
              TableStatements(screen: screen),
            ],
          );
        }),
      ),
      Container(
        width: 420,
        decoration: const BoxDecoration(border: Border(left: BorderSide(color: AppColors.surface2))),
        child: Column(children: [
          Expanded(
            child: ListView(
              controller: screen._scroll,
              padding: const EdgeInsets.fromLTRB(12, 8, 12, 16),
              children: [
                KeyedSubtree(key: screen._panelKey, child: ActionPanel(screen: screen)),
                const SizedBox(height: 10),
                _Hints(screen: screen),
                if (v.me != null && v.me!.letters.isNotEmpty && !finale) ...[
                  const SizedBox(height: 10),
                  _MyLetters(screen: screen),
                ],
              ],
            ),
          ),
          _Dock(screen: screen, showChat: !screen.chatDocked),
        ]),
      ),
      if (screen.chatDocked)
        Container(
          key: const Key('chat-docked'),
          width: 380,
          decoration: const BoxDecoration(
            color: AppColors.surface,
            border: Border(left: BorderSide(color: AppColors.surface2)),
          ),
          child: ChatSheet(screen: screen, embedded: true),
        ),
    ]);
  }
}

/// Стол крупно: поле и подсказки, которые можно приближать и двигать пальцами или кнопками «+»/«−».
/// Нажатия на карты работают как обычно: пометки, выбор истины, голос.
class _ZoomedTable extends StatefulWidget {
  const _ZoomedTable({required this.screen});

  final GameScreenState screen;

  @override
  State<_ZoomedTable> createState() => _ZoomedTableState();
}

class _ZoomedTableState extends State<_ZoomedTable> {
  final _controller = TransformationController();
  double? _fit;
  Size _viewport = Size.zero;

  @override
  void dispose() {
    _controller.dispose();
    super.dispose();
  }

  /// Кнопки «+» и «−» (для мыши и тем, кому неудобно щипать): масштаб вокруг центра экрана.
  void _zoomBy(double factor) {
    final fit = _fit ?? 1;
    final scale = _controller.value.getMaxScaleOnAxis();
    final next = (scale * factor).clamp(fit, 5.0);
    final c = _viewport.center(Offset.zero);
    final scene = _controller.toScene(c);
    // Keep the same point under the centre; rebuild instead of accumulating
    // matrix multiplications. InteractiveViewer expects uniform XYZ scale.
    _controller.value = Matrix4.identity()
      ..setEntry(0, 0, next)
      ..setEntry(1, 1, next)
      ..setEntry(2, 2, next)
      ..setEntry(0, 3, c.dx - scene.dx * next)
      ..setEntry(1, 3, c.dy - scene.dy * next);
  }

  @override
  Widget build(BuildContext context) {
    final screen = widget.screen;
    return Scaffold(
      backgroundColor: AppColors.bg,
      body: SafeArea(
        child: Column(children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 4, 4, 0),
            child: Row(children: [
              Expanded(
                child: Text('СТОЛ КРУПНО', maxLines: 1, overflow: TextOverflow.ellipsis, style: heading(18, spacing: 1)),
              ),
              IconButton(key: const Key('zoom-out'), tooltip: 'Отдалить', icon: const Icon(Icons.zoom_out), onPressed: () => _zoomBy(1 / 1.5)),
              IconButton(key: const Key('zoom-in'), tooltip: 'Приблизить', icon: const Icon(Icons.zoom_in), onPressed: () => _zoomBy(1.5)),
              IconButton(
                key: const Key('zoom-reset'),
                tooltip: 'Исходный масштаб',
                icon: const Icon(Icons.fit_screen),
                onPressed: () {
                  final fit = _fit ?? 1;
                  _controller.value = Matrix4.diagonal3Values(fit, fit, fit);
                },
              ),
              IconButton(
                key: const Key('zoom-close'),
                tooltip: 'Закрыть',
                icon: const Icon(Icons.close),
                onPressed: () => screen.setZoomed(false),
              ),
            ]),
          ),
          Expanded(
            child: LayoutBuilder(builder: (context, box) {
              _viewport = box.biggest;
              // Содержимое раскладываем не уже 760 dp, а на узком экране сначала показываем целиком.
              final width = box.maxWidth < 760 ? 760.0 : box.maxWidth;
              final fit = box.maxWidth / width;
              if (_fit != fit) {
                final first = _fit == null;
                _fit = fit;
                final initial = Matrix4.diagonal3Values(fit, fit, fit);
                if (first) {
                  _controller.value = initial;
                } else {
                  // Повернули экран: подгоняем после кадра (во время сборки менять нельзя).
                  WidgetsBinding.instance.addPostFrameCallback((_) {
                    if (mounted) _controller.value = initial;
                  });
                }
              }
              return InteractiveViewer(
                key: const Key('board-zoom'),
                transformationController: _controller,
                alignment: Alignment.topLeft,
                trackpadScrollCausesScale: true,
                constrained: false,
                minScale: fit,
                maxScale: 5,
                boundaryMargin: const EdgeInsets.all(80),
                child: SizedBox(
                  width: width,
                  child: Padding(
                    padding: const EdgeInsets.all(12),
                    child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                      _Board(screen: screen, maxCard: 200),
                      const SizedBox(height: 12),
                      _Hints(screen: screen, size: 96),
                    ]),
                  ),
                ),
              );
            }),
          ),
        ]),
      ),
    );
  }
}

/// Телефон в альбомной ориентации: колонка игроков, поле во всю высоту, справа панель хода с рукой.
class _LandscapeTable extends StatelessWidget {
  const _LandscapeTable({required this.screen, required this.night, required this.finale});

  final GameScreenState screen;
  final bool night;
  final bool finale;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final rows = v.board.isEmpty ? 4 : v.board.length;
    final players = [...v.players]..sort((a, b) => a.seat.compareTo(b.seat));
    return LayoutBuilder(builder: (context, box) {
      final panelWidth = (box.maxWidth * 0.42).clamp(280.0, 420.0);
      // Поле целиком по высоте: строка номеров столбцов ~15 px, между рядами — зазор.
      final byHeight = ((box.maxHeight - 24 - (night ? 96 : 0)) / rows - _Board.gap).clamp(32.0, 120.0).floorToDouble();
      return Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        SizedBox(
          width: 60,
          child: ListView(
            key: const Key('players-rail'),
            padding: const EdgeInsets.fromLTRB(4, 2, 0, 8),
            children: [
              for (final p in players)
                Padding(padding: const EdgeInsets.only(bottom: 6), child: _PlayerChip(screen: screen, player: p)),
            ],
          ),
        ),
        Expanded(
          child: ListView(
            key: const Key('landscape-board'),
            padding: const EdgeInsets.fromLTRB(6, 0, 8, 8),
            children: [
              if (night) const _NightBanner(),
              Center(child: _Board(screen: screen, maxCard: byHeight)),
              TableStatements(screen: screen),
            ],
          ),
        ),
        Container(
          width: panelWidth,
          decoration: const BoxDecoration(border: Border(left: BorderSide(color: AppColors.surface2))),
          child: Column(children: [
            Expanded(
              child: ListView(
                key: const Key('landscape-panel'),
                controller: screen._scroll,
                padding: const EdgeInsets.fromLTRB(10, 4, 10, 10),
                children: [
                  KeyedSubtree(key: screen._panelKey, child: ActionPanel(screen: screen)),
                  const SizedBox(height: 10),
                  _Hints(screen: screen),
                  if (v.me != null && v.me!.letters.isNotEmpty && !finale) ...[
                    const SizedBox(height: 10),
                    _MyLetters(screen: screen),
                  ],
                ],
              ),
            ),
            _Dock(screen: screen),
          ]),
        ),
      ]);
    });
  }
}

class _Dock extends StatelessWidget {
  const _Dock({required this.screen, this.showChat = true});

  final GameScreenState screen;
  final bool showChat;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final me = v.me;
    final cta = ActionPanel.cta(screen);
    final mine = needsMe(v);
    final lastLetter = me == null || me.letters.isEmpty ? null : me.letters.last;

    return Container(
      decoration: const BoxDecoration(
        color: AppColors.bg,
        border: Border(top: BorderSide(color: AppColors.surface2)),
      ),
      padding: const EdgeInsets.fromLTRB(12, 8, 12, 10),
      child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        if (me != null && me.hand.isNotEmpty && v.phase != 'RoleReveal' && !isFinale(v)) ...[
          Row(crossAxisAlignment: CrossAxisAlignment.end, children: [
            Text('ВАША РУКА', style: sectionLabel(size: 12)),
            const SizedBox(width: 8),
            Text(T.role(me.role), style: TextStyle(fontSize: 11, color: isKillerTeam(me.role) ? AppColors.redSoft : AppColors.muted)),
            const Spacer(),
            if (lastLetter != null)
              Flexible(
                child: Text(
                  'раунд ${lastLetter.round}: ${lastLetter.revealed == null ? 'письмо в ящике' : (lastLetter.revealed! ? 'ваше письмо открыто' : 'ваше письмо исчезло')}',
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: const TextStyle(fontSize: 11, color: AppColors.muted),
                ),
              ),
          ]),
          const SizedBox(height: 6),
          _Hand(screen: screen),
          const SizedBox(height: 8),
        ],
        Row(children: [
          Expanded(
            child: cta != null
                ? _Pulse(
                    pulse: screen.turnPulse,
                    child: FilledButton.icon(
                      key: const Key('cta'),
                      style: cta.danger ? FilledButton.styleFrom(backgroundColor: AppColors.red, foregroundColor: Colors.white) : null,
                      onPressed: cta.onPressed,
                      icon: Icon(cta.icon ?? Icons.arrow_forward, size: 20),
                      label: Text(cta.label.toUpperCase(), maxLines: 1, overflow: TextOverflow.ellipsis),
                    ),
                  )
                : GestureDetector(
                    onTap: screen.scrollToAction,
                    child: _StatusBar(text: actionHint(v), mine: mine, pulse: screen.turnPulse),
                  ),
          ),
          if (showChat) ...[
            const SizedBox(width: 10),
            _VoiceButton(screen: screen),
            const SizedBox(width: 4),
            _ChatButton(screen: screen),
          ],
        ]),
          if (v.can('Nominate') || v.can('AwardVote'))
            TextButton.icon(
              key: const Key('skip-award-action'),
              onPressed: () => v.can('Nominate')
                  ? screen.send('Nominate', {'code': null, 'nominee': null})
                  : screen.send('AwardVote', {'entry': null}),
              icon: const Icon(Icons.skip_next),
              label: const Text('Пропустить'),
            ),
          if (v.phase == 'Finished')
            OutlinedButton.icon(
              key: const Key('finished-main-menu'),
              onPressed: () => context.go('/'),
              icon: const Icon(Icons.home_outlined),
              label: const Text('В главное меню'),
            ),
      ]),
    );
  }
}

/// Строка состояния вместо кнопки: «Ждём других игроков» или «Ваш ход ↑» (действие — в панели выше).
class _StatusBar extends StatelessWidget {
  const _StatusBar({required this.text, required this.mine, required this.pulse});

  final String text;
  final bool mine;
  final int pulse;

  @override
  Widget build(BuildContext context) {
    final bar = Container(
      key: const Key('status-bar'),
      height: 52,
      padding: const EdgeInsets.symmetric(horizontal: 14),
      decoration: BoxDecoration(
        color: mine ? const Color(0xFF3A2B12) : AppColors.surface,
        borderRadius: BorderRadius.circular(14),
        border: Border.all(color: mine ? AppColors.amber : AppColors.border),
      ),
      child: Row(children: [
        Icon(mine ? Icons.touch_app : Icons.hourglass_empty, size: 20, color: mine ? AppColors.amber : AppColors.muted),
        const SizedBox(width: 10),
        Expanded(
          child: Text(
            mine ? 'Ваш ход: $text' : text,
            maxLines: 2,
            overflow: TextOverflow.ellipsis,
            style: TextStyle(fontSize: 13, color: mine ? AppColors.amberLight : AppColors.muted, fontWeight: mine ? FontWeight.w600 : null),
          ),
        ),
        if (mine) const Icon(Icons.keyboard_arrow_up, color: AppColors.amber),
      ]),
    );
    return mine ? _Pulse(pulse: pulse, child: bar) : bar;
  }
}

/// Короткая вспышка, когда ход переходит к игроку (одна, без бесконечной анимации).
class _Pulse extends StatelessWidget {
  const _Pulse({required this.pulse, required this.child});

  final int pulse;
  final Widget child;

  @override
  Widget build(BuildContext context) {
    if (pulse == 0) return child;
    return TweenAnimationBuilder<double>(
      key: ValueKey(pulse),
      tween: Tween(begin: 1, end: 0),
      duration: const Duration(milliseconds: 1400),
      builder: (context, t, child) {
        // Две волны свечения за время анимации.
        final glow = (t * 2 % 1) * t;
        return DecoratedBox(
          decoration: BoxDecoration(
            borderRadius: BorderRadius.circular(14),
            boxShadow: [BoxShadow(color: AppColors.amber.withValues(alpha: 0.7 * glow), blurRadius: 18 * glow, spreadRadius: 4 * glow)],
          ),
          child: child,
        );
      },
      child: child,
    );
  }
}

/// Голосовой чат: включить; включён — микрофон (говорить можно, только когда слово у вас); удержание — выйти.
class _VoiceButton extends StatelessWidget {
  const _VoiceButton({required this.screen});

  final GameScreenState screen;

  @override
  Widget build(BuildContext context) {
    final voice = screen.voiceChat;
    return ListenableBuilder(
      listenable: voice,
      builder: (context, _) {
        final (icon, color, hint) = !voice.joined
            ? (voice.connecting ? Icons.hourglass_top : Icons.mic_off, voice.connecting ? AppColors.ice : AppColors.redBright,
                voice.error ?? 'Подключиться к голосовому чату и включить микрофон, когда дадут слово')
            : voice.live
                ? (Icons.mic, AppColors.believed, 'Микрофон включён. Нажмите, чтобы выключить')
                : voice.micWanted
                    ? (Icons.mic_none, AppColors.amber, 'Микрофон включится, когда можно говорить. Нажмите, чтобы отменить')
                    : (Icons.headphones, AppColors.ice, voice.error ?? 'Слушаете игроков. Нажмите, чтобы включить микрофон, удерживайте для выхода');
        return Tooltip(
          message: hint,
          child: InkWell(
            key: const Key('voice-chat'),
            onTap: voice.connecting
                ? null
                : () => voice.joined ? voice.toggleMic() : voice.join(microphone: true),
            onLongPress: voice.joined ? voice.leave : null,
            borderRadius: BorderRadius.circular(14),
            child: Container(
              width: 44,
              height: 52,
              decoration: BoxDecoration(
                color: voice.live ? AppColors.believed.withValues(alpha: .18) : AppColors.surface,
                borderRadius: BorderRadius.circular(14),
                border: Border.all(color: voice.live ? AppColors.believed : AppColors.border),
              ),
              child: Icon(icon, color: color),
            ),
          ),
        );
      },
    );
  }
}

class _ChatButton extends StatelessWidget {
  const _ChatButton({required this.screen});

  final GameScreenState screen;

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: screen.chatChanges,
      builder: (context, _) => Tooltip(
        message: 'Чат',
        child: InkWell(
          onTap: screen.openChat,
          borderRadius: BorderRadius.circular(14),
          child: Container(
            width: 52,
            height: 52,
            decoration: BoxDecoration(
              color: AppColors.surface,
              borderRadius: BorderRadius.circular(14),
              border: Border.all(color: AppColors.border),
            ),
            child: Stack(alignment: Alignment.center, children: [
              const Icon(Icons.chat_bubble_outline, color: AppColors.ice),
              if (screen.unread > 0)
                Positioned(
                  top: 5,
                  right: 5,
                  child: Container(
                    constraints: const BoxConstraints(minWidth: 18),
                    height: 18,
                    padding: const EdgeInsets.symmetric(horizontal: 4),
                    decoration: BoxDecoration(color: AppColors.amber, borderRadius: BorderRadius.circular(99)),
                    alignment: Alignment.center,
                    child: Text('${screen.unread}', style: const TextStyle(fontSize: 11, color: AppColors.onAmber, fontWeight: FontWeight.w700)),
                  ),
                ),
            ]),
          ),
        ),
      ),
    );
  }
}

/// Выбор карты руки: письмо (1 карта, вдвоём — 2), сброс, первая зацепка.
void _toggleHand(GameScreenState screen, String c, int limit) {
  if (screen.sending != null) return;
  HapticFeedback.selectionClick();
  if (screen.selectedHand.contains(c)) {
    screen.selectedHand.remove(c);
  } else {
    if (screen.selectedHand.length >= limit) screen.selectedHand.clear();
    screen.selectedHand.add(c);
  }
  screen.refresh();
}

/// The top left corner stays visible even in the overlapping fan.
class _DiscardMark extends StatelessWidget {
  const _DiscardMark({required this.id, required this.size, required this.selected, required this.child});

  final String id;
  final double size;
  final bool selected;
  final Widget child;

  @override
  Widget build(BuildContext context) {
    final diameter = (size * .27).clamp(15.0, 27.0);
    return Semantics(
      label: 'Карта для сброса',
      selected: selected,
      child: Stack(children: [
        child,
        Positioned(
          top: 3, left: 3,
          child: IgnorePointer(
            child: DecoratedBox(
              key: Key('discard-$id'),
              decoration: BoxDecoration(
                shape: BoxShape.circle,
                color: selected ? AppColors.redBright : const Color(0xFFD32F3D),
                border: Border.all(color: Colors.white, width: 1.2),
                boxShadow: const [BoxShadow(color: Colors.black54, blurRadius: 4, offset: Offset(0, 1))],
              ),
              child: SizedBox.square(dimension: diameter, child: Icon(Icons.close_rounded, color: Colors.white, size: diameter * .84)),
            ),
          ),
        ),
      ]),
    );
  }
}

class _Hand extends StatelessWidget {
  const _Hand({required this.screen});

  final GameScreenState screen;

  @override
  Widget build(BuildContext context) {
    final v = screen.view!;
    final me = v.me!;
    final selectable = v.can('SendLetter') || v.can('Discard') || v.can('GiveFirstClue');
    final limit = v.can('SendLetter') ? lettersPerPlayer(v) : 1;
    return LayoutBuilder(builder: (context, box) {
      final size = ((box.maxWidth - 8 * (me.hand.length - 1)) / me.hand.length).clamp(40.0, 62.0).floorToDouble();
      return SizedBox(
        height: size + 8,
        child: ListView(
          scrollDirection: Axis.horizontal,
          padding: const EdgeInsets.only(top: 6),
          children: [
            if ((size + 8) * me.hand.length < box.maxWidth) SizedBox(width: (box.maxWidth - (size + 8) * me.hand.length) / 2),
            for (final c in me.hand)
              GestureDetector(
                key: Key('hand-$c'),
                onLongPress: () => showCardZoom(context, c, caption: 'Карта на руке'),
                onTap: selectable ? () => _toggleHand(screen, c, limit) : null,
                child: AnimatedContainer(
                  duration: const Duration(milliseconds: 150),
                  margin: const EdgeInsets.symmetric(horizontal: 4),
                  transform: Matrix4.translationValues(0, screen.selectedHand.contains(c) ? -6 : 0, 0),
                  foregroundDecoration: BoxDecoration(
                    borderRadius: BorderRadius.circular(10),
                    border: Border.all(
                      color: screen.selectedHand.contains(c) ? AppColors.amber : AppColors.border,
                      width: screen.selectedHand.contains(c) ? 3 : 1,
                    ),
                  ),
                  child: v.can('Discard')
                      ? _DiscardMark(id: c, size: size, selected: screen.selectedHand.contains(c),
                          child: CardImage(cardId: c, size: size, radius: 10))
                      : Opacity(opacity: selectable || !needsMe(v) ? 1 : 0.6, child: CardImage(cardId: c, size: size, radius: 10)),
                ),
              ),
          ],
        ),
      );
    });
  }
}

/// Мои письма по раундам: что отправил и открыл ли Призрак — чтобы не держать в голове.
class _MyLetters extends StatelessWidget {
  const _MyLetters({required this.screen});

  final GameScreenState screen;

  @override
  Widget build(BuildContext context) {
    final me = screen.view!.me!;
    return Panel(
      padding: const EdgeInsets.fromLTRB(12, 8, 12, 8),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Row(children: [
          Text('МОИ ПИСЬМА', style: sectionLabel()),
          const SizedBox(width: 8),
          const Expanded(
            child: Text(
              'Нажмите письмо, чтобы выбрать, какую карту назвать своей',
              textAlign: TextAlign.end,
              maxLines: 2,
              overflow: TextOverflow.ellipsis,
              style: TextStyle(fontSize: 10, color: AppColors.dim),
            ),
          ),
        ]),
        const SizedBox(height: 6),
        SingleChildScrollView(
          scrollDirection: Axis.horizontal,
          child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            for (final l in me.letters)
              Padding(
                padding: const EdgeInsets.only(right: 12),
                child: GestureDetector(
                  key: Key('letter-${l.cardId}'),
                  onTap: () => LetterSheet.show(context, screen, l),
                  onLongPress: () => showCardZoom(context, l.cardId, caption: 'Моё письмо, раунд ${l.round}'),
                  child: Column(children: [
                    Text('р. ${l.round}', style: const TextStyle(fontSize: 10, color: AppColors.muted)),
                    const SizedBox(height: 4),
                    Opacity(opacity: l.revealed == false ? 0.4 : 1, child: CardImage(cardId: l.cardId, size: 40, radius: 8)),
                    const SizedBox(height: 2),
                    Icon(
                      l.revealed == null ? Icons.hourglass_empty : (l.revealed! ? Icons.visibility : Icons.visibility_off),
                      size: 14,
                      color: l.revealed == true ? AppColors.believed : AppColors.dim,
                    ),
                    // Если говорю другим, что отправил другую карту, — она рядом.
                    if (screen.marks[l.cardId]?.claim case final claim?) ...[
                      const SizedBox(height: 2),
                      const Text('говорю:', style: TextStyle(fontSize: 9, color: AppColors.amber)),
                      CardImage(key: Key('claim-of-${l.cardId}'), cardId: claim, size: 26, radius: 5),
                    ],
                  ]),
                ),
              ),
          ]),
        ),
      ]),
    );
  }
}
