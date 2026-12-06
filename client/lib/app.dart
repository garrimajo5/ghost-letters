import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import 'core/session.dart';
import 'core/config.dart';
import 'core/sound_scope.dart';
import 'core/theme.dart';
import 'features/auth/login_screen.dart';
import 'features/bots/admin_cabinet.dart';
import 'features/bots/bot_lab_screen.dart';
import 'features/bots/game_review_screen.dart';
import 'features/game/game_screen.dart';
import 'features/history/history_screen.dart';
import 'features/home/home_screen.dart';
import 'features/leaderboard/leaderboard_screen.dart';
import 'features/lobby/lobby_screen.dart';
import 'features/profile/profile_screen.dart';
import 'features/rules/rules_screen.dart';
import 'features/updates/updates_screen.dart';

/// Переходы: без сессии — на вход, после входа — на главную.
final routerProvider = Provider<GoRouter>((ref) {
  final signedIn = ValueNotifier<bool>(ref.read(sessionProvider).isSignedIn);
  ref.listen(sessionProvider, (_, next) => signedIn.value = next.isSignedIn);
  ref.onDispose(signedIn.dispose);

  return GoRouter(
    initialLocation: '/',
    refreshListenable: signedIn,
    redirect: (context, state) {
      final atLogin = state.matchedLocation == '/login';
      if (!signedIn.value) return atLogin ? null : '/login';
      return atLogin ? '/' : null;
    },
    routes: [
      GoRoute(path: '/login', builder: (context, state) => const LoginScreen()),
      GoRoute(path: '/', builder: (context, state) => const HomeScreen()),
      GoRoute(path: '/lobby/:id', builder: (_, s) => LobbyScreen(lobbyId: s.pathParameters['id']!)),
      GoRoute(path: '/game/:id', builder: (_, s) => GameScreen(gameId: s.pathParameters['id']!)),
      GoRoute(path: '/history', builder: (_, __) => const HistoryScreen()),
      GoRoute(path: '/rules', builder: (_, __) => const RulesScreen()),
      GoRoute(path: '/updates', builder: (_, __) => const UpdatesScreen()),
      GoRoute(path: '/leaderboard', builder: (_, __) => const LeaderboardScreen()),
      GoRoute(path: '/admin', builder: (_, __) => const AdminCabinet()),
      GoRoute(path: '/admin/sandbox', builder: (_, __) => const AdminCabinet(initial: 1)),
      GoRoute(path: '/admin/lab', builder: (_, __) => const AdminToolLink(section: 2, tool: BotLabScreen())),
      GoRoute(path: '/lab/replay', builder: (_, s) => AdminToolLink(section: 3, game: s.uri.queryParameters['game'], tool: GameReviewScreen(code: s.uri.queryParameters['game']))),
      GoRoute(path: '/admin/bots', builder: (_, __) => const AdminCabinet()),
      GoRoute(path: '/admin/phrases', builder: (_, __) => const AdminCabinet(botTab: 2)),
      GoRoute(path: '/admin/cards', builder: (_, __) => const AdminCabinet(initial: 4)),
      GoRoute(path: '/profile/:id', builder: (_, s) => ProfileScreen(userId: s.pathParameters['id']!)),
    ],
  );
});

class GhostLettersApp extends ConsumerWidget {
  const GhostLettersApp({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) => MaterialApp.router(
        title: 'Письма призрака',
        debugShowCheckedModeBanner: false,
        theme: AppTheme.build(),
        routerConfig: ref.watch(routerProvider),
        builder: (context, child) => SoundScope(router: ref.watch(routerProvider),
          child: AppConfig.dossierDesign ? Banner(message: 'ДОСЬЕ · ТЕСТ',
            location: BannerLocation.topEnd, color: AppColors.amber, child: child!) : child!),
      );
}
