import 'package:flutter/material.dart';

import '../../core/texts.dart';
import '../../core/theme.dart';
import '../../models/models.dart';
import '../../widgets/common.dart';

/// Показываем только новые аресты. При доаресте оба решения видны по очереди.
class ArrestNotice extends StatefulWidget {
  const ArrestNotice({super.key, required this.snapshot});

  final GameSnapshot snapshot;

  @override
  State<ArrestNotice> createState() => _ArrestNoticeState();
}

class _ArrestNoticeState extends State<ArrestNotice> with SingleTickerProviderStateMixin {
  List<String> get arrested => widget.snapshot.view.finale?.arrested ?? const [];
  final _seen = <String>{};
  final _pending = <String>[];
  late final AnimationController _animation = AnimationController(
    vsync: this,
    duration: const Duration(milliseconds: 3200),
    animationBehavior: AnimationBehavior.preserve,
  )..addStatusListener((status) {
    if (status != AnimationStatus.completed) return;
    setState(() => _pending.removeAt(0));
    if (_pending.isNotEmpty) _animation.forward(from: 0);
  });

  @override
  void initState() {
    super.initState();
    _seen.addAll(arrested);
  }

  @override
  void didUpdateWidget(ArrestNotice oldWidget) {
    super.didUpdateWidget(oldWidget);
    final idle = _pending.isEmpty;
    _pending.addAll(arrested.where(_seen.add));
    if (idle && _pending.isNotEmpty) _animation.forward(from: 0);
  }

  @override
  void dispose() {
    _animation.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    if (_pending.isEmpty) return const SizedBox.shrink();
    final id = _pending.first;
    final view = widget.snapshot.view;
    final player = widget.snapshot.roster.where((p) => p.id == id).firstOrNull;
    final role = view.finale?.outcomes.where((o) => o.suspect == id).firstOrNull?.revealedRole;
    final name = player?.nickname ?? 'Игрок';
    final title = view.me?.id == id ? 'ВЫ ПОД АРЕСТОМ' : 'ПОД АРЕСТОМ';
    final still = MediaQuery.disableAnimationsOf(context);
    return IgnorePointer(
      child: SafeArea(
        minimum: const EdgeInsets.all(12),
        child: Align(
          alignment: const Alignment(0, -.46),
          child: Semantics(
            liveRegion: true,
            excludeSemantics: true,
            label: '$name. $title${role == null ? '' : '. ${T.role(role)}'}',
            child: AnimatedBuilder(
              animation: _animation,
              builder: (context, child) {
                final t = still ? .5 : _animation.value;
                final entrance = const Interval(0, .1, curve: Curves.easeOutCubic).transform(t);
                final bars = const Interval(.08, .23, curve: Curves.easeOutBack).transform(t);
                final exit = const Interval(.88, 1, curve: Curves.easeIn).transform(t);
                return Opacity(
                  opacity: entrance * (1 - exit),
                  child: Transform.translate(
                    offset: Offset(0, -26 * (1 - entrance) - 12 * exit),
                    child: Container(
                      key: const Key('arrest-notice'),
                      constraints: const BoxConstraints(maxWidth: 350),
                      padding: const EdgeInsets.symmetric(horizontal: 18, vertical: 14),
                      decoration: BoxDecoration(
                        gradient: const LinearGradient(colors: [Color(0xFF44232C), AppColors.panel], stops: [0, .7]),
                        border: Border.all(color: AppColors.redBright, width: 1.5),
                        borderRadius: BorderRadius.circular(18),
                        boxShadow: const [BoxShadow(color: Colors.black54, blurRadius: 24, offset: Offset(0, 8))],
                      ),
                      child: Row(children: [
                        Stack(clipBehavior: Clip.none, children: [
                          Material(
                            type: MaterialType.transparency,
                            child: Avatar(nickname: name, color: player?.avatarColor ?? '#3D6A99', photoId: player?.avatarId, size: 66, ring: AppColors.redSoft),
                          ),
                          Positioned.fill(child: ClipOval(child: Transform.translate(
                            offset: Offset(0, -66 * (1 - bars)),
                            child: Row(mainAxisAlignment: MainAxisAlignment.spaceEvenly, children: [
                              for (var i = 0; i < 4; i++)
                                Container(width: 4, decoration: const BoxDecoration(
                                  gradient: LinearGradient(colors: [AppColors.muted, AppColors.night]),
                                  boxShadow: [BoxShadow(color: Colors.black54, blurRadius: 2)],
                                )),
                            ]),
                          ))),
                          Positioned(right: -3, bottom: -3, child: Transform.scale(
                            scale: const Interval(.18, .27, curve: Curves.easeOutBack).transform(t),
                            child: const CircleAvatar(radius: 14, backgroundColor: AppColors.red, child: Icon(Icons.lock, size: 17, color: Colors.white)),
                          )),
                        ]),
                        const SizedBox(width: 18),
                        Expanded(child: child!),
                      ]),
                    ),
                  ),
                );
              },
              child: Material(
                type: MaterialType.transparency,
                child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Text(title, style: heading(15, color: AppColors.redSoft, spacing: 1.5)),
                  const SizedBox(height: 3),
                  Text(name, maxLines: 2, overflow: TextOverflow.ellipsis,
                    style: const TextStyle(fontSize: 23, height: 1.12, fontWeight: FontWeight.w700, color: AppColors.text)),
                  if (role != null) Text(T.role(role), style: const TextStyle(fontSize: 15, color: AppColors.amberLight)),
                ]),
              ),
            ),
          ),
        ),
      ),
    );
  }
}
