import 'dart:async';

import 'package:flutter/material.dart';

import '../../core/texts.dart';
import '../../core/theme.dart';
import '../../models/models.dart';
import 'game_state.dart';

/// Give one instruction per decision. Roster and chat updates do not restart it.
class TurnNotice extends StatelessWidget {
  const TurnNotice({super.key, required this.snapshot});

  final GameSnapshot snapshot;

  static String instruction(GameView v) {
    if (!needsMe(v) || v.phase == 'Finished') return '';
    if (v.can('SendLetter')) {
      final cards = lettersPerPlayer(v) == 2 ? 'две карты' : 'карту';
      return 'Выберите $cards и нажмите «Отправить письмо»';
    }
    if (v.can('Discard')) return 'Выберите карту с крестиком или оставьте руку';
    if (v.can('RevealHints')) return 'Выберите письма для подсказки или пропустите ход';
    if (v.can('EndTurn') || v.can('ReturnFloor')) return 'Ваше слово. Поделитесь версией';
    if (v.can('ReadyNextRound')) return 'Обсудите версии и нажмите «Готов»';
    if (v.can('HurryDiscussion')) return '';
    if (v.can('CastVote')) {
      final stage = v.finale?.currentStage;
      if (stage == null) return '';
      if (!stage.isRow) return 'Выберите игрока для ареста и проголосуйте';
      if (stage.row >= 0 && stage.row < v.board.length) {
        return 'Выберите карту в ряду «${T.category(v.board[stage.row].category)}» и проголосуйте';
      }
    }
    return actionHint(v);
  }

  @override
  Widget build(BuildContext context) {
    final v = snapshot.view;
    final label = instruction(v);
    if (label.isEmpty) return const SizedBox.shrink();
    final vote = v.finale?.currentStage;
    return _Prompt(
      key: ValueKey((v.gameId, v.round, label, vote?.index, vote?.attempt)),
      label: label,
      deadline: snapshot.deadline,
    );
  }
}

class _Prompt extends StatefulWidget {
  const _Prompt({super.key, required this.label, required this.deadline});
  final String label;
  final DateTime? deadline;

  @override
  State<_Prompt> createState() => _PromptState();
}

class _PromptState extends State<_Prompt> {
  Timer? _hide, _warning, _expiry;
  bool _visible = true;
  String? _urgent;

  @override
  void initState() {
    super.initState();
    _showFor(const Duration(seconds: 3));
    _schedule();
  }

  @override
  void didUpdateWidget(_Prompt oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (oldWidget.deadline != widget.deadline) _schedule();
  }

  void _showFor(Duration duration) {
    _hide?.cancel();
    _visible = true;
    _hide = Timer(duration, () => setState(() => _visible = false));
  }

  void _schedule() {
    _warning?.cancel();
    _expiry?.cancel();
    _urgent = null;
    final left = widget.deadline?.difference(DateTime.now());
    if (left == null || left <= Duration.zero) return;
    const lead = Duration(seconds: 10);
    if (left <= lead) {
      _urgent = 'Время на исходе';
      _showFor(const Duration(seconds: 3));
    } else {
      _warning = Timer(left - lead, () => setState(() {
        _urgent = 'Осталось 10 секунд';
        _showFor(const Duration(seconds: 3));
      }));
    }
    _expiry = Timer(left, () => setState(() {
      _urgent = 'Время вышло';
      _showFor(const Duration(seconds: 2));
    }));
  }

  @override
  void dispose() {
    _hide?.cancel();
    _warning?.cancel();
    _expiry?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final accent = _urgent == null ? AppColors.amber : AppColors.redSoft;
    return IgnorePointer(
      child: SafeArea(
        minimum: const EdgeInsets.symmetric(horizontal: 18),
        child: Align(
          alignment: const Alignment(0, -.62),
          child: AnimatedOpacity(
            duration: Duration(milliseconds: MediaQuery.disableAnimationsOf(context) ? 0 : 360),
            opacity: _visible ? 1 : 0,
            child: Semantics(
              liveRegion: true,
              child: Material(
                key: const Key('turn-notice'),
                color: AppColors.surface,
                elevation: 8,
                shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(16), side: BorderSide(color: accent)),
                child: Container(
                  constraints: const BoxConstraints(maxWidth: 430),
                  padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 10),
                  child: Row(mainAxisSize: MainAxisSize.min, children: [
                    Icon(_urgent == null ? Icons.touch_app_outlined : Icons.timer_outlined, color: accent),
                    const SizedBox(width: 10),
                    Flexible(child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
                      if (_urgent != null) Text(_urgent!, style: TextStyle(color: accent, fontWeight: FontWeight.bold)),
                      if (_urgent != 'Время вышло')
                        Text(widget.label, style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 16)),
                    ])),
                  ]),
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }
}
