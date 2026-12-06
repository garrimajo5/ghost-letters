import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import '../cards/cards_admin_screen.dart';
import 'bot_lab_screen.dart';
import 'bots_admin_screen.dart';
import 'game_review_screen.dart';
import 'sandbox_screen.dart';

// Direct links to publicly available tools retain their original access rules.
class AdminToolLink extends ConsumerWidget {
  const AdminToolLink(
      {super.key, required this.section, required this.tool, this.game});
  final int section;
  final Widget tool;
  final String? game;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final rights = ref.watch(accessRightsProvider);
    if (rights.isLoading)
      return const Scaffold(body: Center(child: CircularProgressIndicator()));
    return rights.asData?.value.admin == true
        ? AdminCabinet(initial: section, game: game)
        : tool;
  }
}

class AdminCabinet extends ConsumerStatefulWidget {
  const AdminCabinet({super.key, this.initial = 0, this.botTab = 0, this.game});
  final int initial, botTab;
  final String? game;
  @override
  ConsumerState<AdminCabinet> createState() => _AdminCabinetState();
}

class _AdminCabinetState extends ConsumerState<AdminCabinet>
    with SingleTickerProviderStateMixin {
  late final tabs =
      TabController(length: 5, vsync: this, initialIndex: widget.initial)
        ..addListener(_select);
  late final visited = <int>{widget.initial};

  late String? reviewGame = widget.game;

  void _select() => setState(() => visited.add(tabs.index));

  @override
  void dispose() {
    tabs.removeListener(_select);
    tabs.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final rights = ref.watch(accessRightsProvider);
    if (rights.asData?.value.admin != true) {
      return Scaffold(
          appBar: AppBar(),
          body: Center(
              child: rights.isLoading
                  ? const CircularProgressIndicator()
                  : const Text('Нужны права администратора')));
    }
    final pages = [
      BotsAdminScreen(initial: widget.botTab),
      SandboxScreen(onLab: () => tabs.animateTo(2)),
      BotLabScreen(onReview: (code) {
        setState(() => reviewGame = code);
        tabs.animateTo(3);
      }),
      GameReviewScreen(key: ValueKey(reviewGame), code: reviewGame),
      const CardsAdminScreen()
    ];
    return Scaffold(
        appBar: AppBar(
            toolbarHeight: 40,
            title: const Text('Кабинет администратора'),
            bottom: TabBar(
                controller: tabs,
                isScrollable: true,
                tabAlignment: TabAlignment.start,
                tabs: const [
                  Tab(text: 'Боты'),
                  Tab(text: 'Песочница'),
                  Tab(text: 'Лаборатория'),
                  Tab(text: 'Разбор'),
                  Tab(text: 'Карточки')
                ])),
        body: IndexedStack(index: tabs.index, children: [
          for (var i = 0; i < pages.length; i++)
            visited.contains(i) ? pages[i] : const SizedBox.shrink()
        ]));
  }
}
