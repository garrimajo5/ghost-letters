import 'dart:typed_data';

import 'package:dio/dio.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:ghost_letters/core/api.dart';
import 'package:ghost_letters/features/game/voice_chat.dart';
import 'package:livekit_client/livekit_client.dart';

class _Api implements Api {
  final uploads = <MultipartFile>[];
  int requests = 0;
  @override
  Future<({String url, String token, bool canSpeak})> voiceAccess(String gameId) async {
    requests++;
    return (url: 'test', token: 'test', canSpeak: true);
  }

  @override
  Future<void> voiceTranscript(String id, MultipartFile file) async => uploads.add(file);
  @override
  dynamic noSuchMethod(Invocation i) => super.noSuchMethod(i);
}

class _Mic implements LocalAudioTrack {
  AudioFrameCallback? receive;
  @override
  Future<void> Function() addAudioRenderer({required AudioFrameCallback onFrame, AudioRendererOptions options = const AudioRendererOptions()}) {
    expect(options.sampleRate, 16000);
    receive = onFrame;
    return () async { receive = null; };
  }
  @override
  dynamic noSuchMethod(Invocation i) => super.noSuchMethod(i);
}

class _Publication implements LocalTrackPublication<LocalAudioTrack> {
  @override
  final _Mic track = _Mic();
  @override
  dynamic noSuchMethod(Invocation i) => super.noSuchMethod(i);
}

class _Player implements LocalParticipant {
  @override
  ParticipantPermissions permissions = const ParticipantPermissions(canPublish: true);
  final changes = <bool>[];
  final publication = _Publication();

  @override
  bool isMicrophoneEnabled() => changes.lastOrNull == true;
  @override
  Future<LocalTrackPublication?> setMicrophoneEnabled(bool enabled, {AudioCaptureOptions? audioCaptureOptions}) async {
    changes.add(enabled);
    return publication;
  }
  @override
  dynamic noSuchMethod(Invocation i) => super.noSuchMethod(i);
}

class _Room with EventsEmittable<RoomEvent> implements Room {
  @override
  final _Player localParticipant = _Player();
  @override
  Future<void> connect(String url, String token, {ConnectOptions? connectOptions, RoomOptions? roomOptions, FastConnectOptions? fastConnectOptions}) async {
    expect(connectOptions?.autoSubscribe, isTrue);
  }
  @override
  Future<void> disconnect() async {}
  @override
  Future<bool> dispose() => events.dispose();
  @override
  dynamic noSuchMethod(Invocation i) => super.noSuchMethod(i);
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  test('A listener can unblock remote audio without activating the microphone or rejoining after leave', () async {
    final api = _Api();
    final room = _Room();
    final chat = VoiceChat(api, 'game', createRoom: () => room);
    await chat.listen();
    expect(chat.joined, isTrue);
    room.events.streamCtrl.add(const AudioPlaybackStatusChanged(isPlaying: false));
    await Future<void>.delayed(Duration.zero);
    expect(chat.playbackBlocked, isTrue);
    room.events.streamCtrl.add(const AudioPlaybackStatusChanged(isPlaying: true));
    await Future<void>.delayed(Duration.zero);
    expect(chat.playbackBlocked, isFalse);
    expect(room.localParticipant.changes, isEmpty);
    await chat.leave();
    await chat.listen();
    expect(chat.joined, isFalse);
    expect(api.requests, 1);
    chat.dispose();
  });

  test('A spoken turn uses the published track for transcription and stops on losing the floor', () async {
    final api = _Api();
    final room = _Room();
    final player = room.localParticipant;
    player.permissions = const ParticipantPermissions(canPublish: false);
    final chat = VoiceChat(api, 'game', createRoom: () => room);
    await chat.listen();
    await chat.toggleMic();
    expect(player.changes, isEmpty);
    Future<void> permission(bool allowed) async {
      final old = player.permissions;
      player.permissions = ParticipantPermissions(canPublish: allowed);
      room.events.streamCtrl.add(ParticipantPermissionsUpdatedEvent(
          participant: player, permissions: player.permissions, oldPermissions: old));
      await Future<void>.delayed(Duration.zero);
    }
    await permission(true);
    expect(chat.live, isTrue);
    final track = player.publication.track;
    track.receive!(AudioFrame(sampleRate: 16000, channels: 1, data: Uint8List(32000), format: AudioFormat.Int16));
    await permission(false);
    expect(player.changes, [true, false]);
    expect(track.receive, isNull);
    expect(chat.live, isFalse);
    expect(api.uploads.single.length, 32044);
    final data = await api.uploads.single.finalize().fold(BytesBuilder(), (b, d) => b..add(d));
    final header = ByteData.sublistView(data.toBytes());
    expect(header.getUint32(24, Endian.little), 16000);
    expect(header.getUint32(40, Endian.little), 32000);
    await chat.leave();
    chat.dispose();
  });
}
