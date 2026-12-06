import 'package:audioplayers/audioplayers.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api.dart';
import '../../core/theme.dart';
import '../../models/models.dart';
import '../../widgets/common.dart';

/// Голос бота для озвучки: голос SpeechKit, интонация и проба.
class BotVoicePicker extends ConsumerStatefulWidget {
  const BotVoicePicker({super.key, this.summonedId, required this.voice, required this.role, this.defaultVoice, required this.onChanged});

  final String voice;
  final String role;
  final String? defaultVoice;
  final String? summonedId;
  final void Function(String voice, String role) onChanged;

  @override
  ConsumerState<BotVoicePicker> createState() => _BotVoicePickerState();
}

class _BotVoicePickerState extends ConsumerState<BotVoicePicker> {
  late final Future<({bool enabled, List<VoiceOption> voices})> _voices = ref.read(apiProvider).botVoices();
  AudioPlayer? _player;
  bool _playing = false;

  @override
  void dispose() {
    _player?.dispose();
    super.dispose();
  }

  Future<void> _listen(String voice, String role) async {
    setState(() => _playing = true);
    try {
      final bytes = await ref.read(apiProvider).voiceSample(voice, role, summonedId: widget.summonedId);
      if (!mounted) return;
      final player = _player ??= AudioPlayer();
      await player.play(BytesSource(bytes, mimeType: 'audio/mpeg'));
    } finally {
      if (mounted) setState(() => _playing = false);
    }
  }

  @override
  Widget build(BuildContext context) => FutureBuilder(
        future: _voices,
        builder: (context, snap) {
          final data = snap.data;
          if (data == null) {
            return snap.hasError
                ? const Text('Голоса не загрузились', style: TextStyle(color: AppColors.muted))
                : const Padding(padding: EdgeInsets.all(8), child: LinearProgressIndicator());
          }
          final byId = {for (final v in data.voices) v.id: v};
          final auto = byId[widget.defaultVoice]?.label;
          final current = byId[widget.voice];
          final listenVoice = current?.id ?? widget.defaultVoice ?? '';
          return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            if (!data.enabled)
              const Padding(
                padding: EdgeInsets.only(bottom: 6),
                child: Text('Прослушивание недоступно. Голос можно выбрать сейчас — он прозвучит, когда озвучку включат.',
                    style: TextStyle(fontSize: 12, color: AppColors.muted)),
              ),
            DropdownButtonFormField<String>(
              key: const Key('bot-voice'),
              initialValue: current?.id ?? (widget.defaultVoice != null ? '' : null),
              isExpanded: true,
              decoration: const InputDecoration(labelText: 'Голос'),
              items: [
                if (widget.defaultVoice != null) DropdownMenuItem(value: '', child: Text(auto == null ? 'Автоматически' : 'Автоматически ($auto)')),
                for (final v in data.voices)
                  DropdownMenuItem(value: v.id, child: Text('${v.label} · ${v.male ? 'мужской' : 'женский'}')),
              ],
              onChanged: (v) => widget.onChanged(v ?? '', byId[v]?.roles.firstOrNull?.id ?? ''),
            ),
            if (current != null && current.roles.length > 1)
              DropdownButtonFormField<String>(
                key: Key('bot-voice-role-${current.id}'),
                initialValue: current.roles.any((r) => r.id == widget.role) ? widget.role : current.roles.first.id,
                isExpanded: true,
                decoration: const InputDecoration(labelText: 'Амплуа'),
                items: [for (final r in current.roles) DropdownMenuItem(value: r.id, child: Text(r.label))],
                onChanged: (r) => widget.onChanged(current.id, r ?? ''),
              ),
            Align(
              alignment: Alignment.centerLeft,
              child: TextButton.icon(
                key: const Key('bot-voice-listen'),
                icon: const Icon(Icons.play_arrow),
                label: Text(_playing ? 'Озвучиваю…' : 'Прослушать'),
                onPressed: !data.enabled || _playing || listenVoice.isEmpty
                    ? null
                    : () => runAction(context, () => _listen(listenVoice, current == null ? '' : widget.role)),
              ),
            ),
          ]);
        },
      );
}
