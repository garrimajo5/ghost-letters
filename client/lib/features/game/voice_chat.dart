import 'dart:async';
import 'dart:typed_data';

import 'package:dio/dio.dart' show DioMediaType, MultipartFile;
import 'package:flutter/foundation.dart';
import 'package:livekit_client/livekit_client.dart';

import '../../core/api.dart';

/// LiveKit carries the conversation. Speech recognition gets a copy of the
/// published microphone track, never a second recording session or remote audio.
class VoiceChat extends ChangeNotifier {
  VoiceChat(this._api, this.gameId, {Room Function()? createRoom})
      : _createRoom = createRoom ?? (() => Room(roomOptions: const RoomOptions(adaptiveStream: true, dynacast: true)));

  final Api _api;
  final String gameId;
  final Room Function() _createRoom;

  Room? _room;
  EventsListener<RoomEvent>? _listener;
  bool connecting = false;
  bool get joined => _room != null && !connecting;
  bool canSpeak = false;
  bool micWanted = false;
  bool playbackBlocked = false;
  bool _disposed = false;
  bool _left = false;
  int _generation = 0;
  Set<String> speaking = {};
  String? error;

  bool get live => joined && canSpeak && micWanted && (_room?.localParticipant?.isMicrophoneEnabled() ?? false);

  /// Enter as a listener. Neither joining nor receiving the floor grants
  /// microphone consent. A deliberate long-press leaves until the next tap.
  Future<void> listen() async {
    if (!_left) await join();
  }

  Future<void> join({bool microphone = false}) async {
    if (_disposed || joined || connecting) return;
    _left = false;
    final generation = ++_generation;
    connecting = true;
    micWanted = microphone;
    error = null;
    _notify();
    try {
      final access = await _api.voiceAccess(gameId);
      if (generation != _generation) return;
      final room = _room = _createRoom();
      final listener = _listener = room.createListener();
      listener
        ..on<ParticipantPermissionsUpdatedEvent>((e) {
          if (generation != _generation || e.participant is! LocalParticipant) return;
          canSpeak = e.permissions.canPublish;
          if (joined) unawaited(_applyMic());
          _notify();
        })
        ..on<AudioPlaybackStatusChanged>((e) {
          if (generation != _generation) return;
          playbackBlocked = !e.isPlaying;
          _notify();
        })
        ..on<ActiveSpeakersChangedEvent>((e) {
          if (generation != _generation) return;
          speaking = {for (final p in e.speakers) p.identity};
          _notify();
        })
        ..on<RoomReconnectedEvent>((_) {
          if (generation != _generation) return;
          canSpeak = room.localParticipant?.permissions.canPublish ?? false;
          unawaited(_applyMic());
          _notify();
        })
        ..on<RoomDisconnectedEvent>((_) {
          if (generation == _generation) unawaited(_reset());
        });
      await room.connect(access.url, access.token, connectOptions: const ConnectOptions(autoSubscribe: true));
      if (generation != _generation) return;
      connecting = false;
      canSpeak = room.localParticipant?.permissions.canPublish ?? access.canSpeak;
      _notify();
      if (micWanted && canSpeak) await _applyMic();
    } catch (_) {
      if (generation != _generation) return;
      error = 'Голосовой чат недоступен. Нажмите, чтобы повторить';
      await _reset();
    }
  }

  /// Browsers may require a user gesture to start remote audio.
  Future<void> resumePlayback() async {
    final room = _room;
    if (room == null || !joined) return;
    // AudioPlaybackStatusChanged is also emitted when a later track is blocked.
    await room.startAudio();
  }

  Future<void> leave() async {
    _left = true;
    await _reset(disconnect: true);
  }

  Future<void> toggleMic() async {
    if (!joined) return;
    micWanted = !micWanted;
    error = null;
    _notify();
    await _applyMic();
  }

  Future<void> _micChanges = Future.value();

  Future<void> _applyMic() {
    final generation = _generation;
    return _micChanges = _micChanges.then((_) async {
      final local = _room?.localParticipant;
      if (generation != _generation || local == null) return;
      final enable = canSpeak && micWanted;
      if (!enable) _stopTranscript();
      try {
        if (enable || local.isMicrophoneEnabled()) {
          final publication = await local.setMicrophoneEnabled(enable);
          if (generation != _generation) return;
          if (enable && micWanted && canSpeak) {
            final track = publication?.track;
            if (track is! LocalAudioTrack || !local.isMicrophoneEnabled()) {
              throw StateError('No published microphone');
            }
            _startTranscript(track);
          }
        }
      } catch (_) {
        if (generation != _generation) return;
        error = 'Нет доступа к микрофону';
        micWanted = false;
        _stopTranscript();
        // Never keep publishing when the user has asked to mute.
        if (local.isMicrophoneEnabled()) await _reset(disconnect: true);
      }
      _notify();
    });
  }

  LocalAudioTrack? _track;
  Future<void> Function()? _detach;
  final _pcm = BytesBuilder();
  static const _sampleRate = 16000;
  static const _bytesPerSecond = _sampleRate * 2;

  void _startTranscript(LocalAudioTrack track) {
    if (identical(track, _track)) return;
    _stopTranscript();
    _track = track;
    _detach = track.addAudioRenderer(
      options: const AudioRendererOptions(sampleRate: _sampleRate),
      onFrame: (frame) {
        if (!identical(track, _track) || !canSpeak || !micWanted) return;
        if (frame.sampleRate != _sampleRate || frame.channels != 1 || frame.format != AudioFormat.Int16) return;
        _pcm.add(frame.data);
        if (_pcm.length >= 25 * _bytesPerSecond) _flushTranscript();
      },
    );
  }

  void _stopTranscript() {
    _track = null;
    final detach = _detach;
    _detach = null;
    if (detach != null) unawaited(detach().catchError((Object _) {}));
    _flushTranscript();
  }

  void _flushTranscript() {
    final pcm = _pcm.takeBytes();
    if (pcm.length < _bytesPerSecond ~/ 5) return;
    final wav = ByteData(44 + pcm.length)
      ..setUint32(0, 0x52494646) // RIFF
      ..setUint32(4, 36 + pcm.length, Endian.little)
      ..setUint32(8, 0x57415645) // WAVE
      ..setUint32(12, 0x666d7420) // fmt
      ..setUint32(16, 16, Endian.little)
      ..setUint16(20, 1, Endian.little)
      ..setUint16(22, 1, Endian.little)
      ..setUint32(24, _sampleRate, Endian.little)
      ..setUint32(28, _bytesPerSecond, Endian.little)
      ..setUint16(32, 2, Endian.little)
      ..setUint16(34, 16, Endian.little)
      ..setUint32(36, 0x64617461) // data
      ..setUint32(40, pcm.length, Endian.little);
    final bytes = wav.buffer.asUint8List()..setRange(44, wav.lengthInBytes, pcm);
    final file = MultipartFile.fromBytes(bytes, filename: 'speech.wav', contentType: DioMediaType.parse('audio/wav'));
    unawaited(_api.voiceTranscript(gameId, file).catchError((Object _) {}));
  }

  Future<void> _reset({bool disconnect = false}) async {
    _generation++;
    final room = _room;
    final listener = _listener;
    _room = null;
    _listener = null;
    connecting = false;
    canSpeak = false;
    micWanted = false;
    playbackBlocked = false;
    speaking = {};
    _stopTranscript();
    _notify();
    await listener?.dispose();
    try {
      if (disconnect) await room?.disconnect();
    } finally {
      await room?.dispose();
    }
  }

  void _notify() {
    if (!_disposed) notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    unawaited(leave());
    super.dispose();
  }
}
