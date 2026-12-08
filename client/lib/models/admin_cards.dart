import 'models.dart';

class CardFeature {
  const CardFeature(
      {required this.tag, required this.label, required this.weight, this.depictedPart});
  factory CardFeature.fromJson(Json j) => CardFeature(
      tag: j['tag'] as String,
      label: j['label'] as String,
      weight: (j['weight'] as num).toDouble(), depictedPart: j['depictedPart'] as String?);
  final String tag;
  final String label;
  final double weight;
  final String? depictedPart;
  Json toJson() => {'tag': tag, 'label': label, 'weight': weight, if (depictedPart != null) 'depictedPart': depictedPart};
}

class AdminCard {
  const AdminCard(
      {required this.id,
      required this.imageKey,
      required this.setCode,
      required this.isActive,
      required this.version,
      this.title,
      this.tags = const [],
      this.colors,
      this.colorCues,
      this.shapes,
      this.meanings = const [],
      this.details = const [],
      this.names = const []});
  factory AdminCard.fromJson(Json j) {
    final a = Map<String, dynamic>.from(j['annotation'] as Map);
    List<CardFeature> features(String key) => (a[key] as List)
        .map((e) => CardFeature.fromJson(Map<String, dynamic>.from(e as Map)))
        .toList();
    Map<String, double>? weights(String key) => (a[key] as Map?)
        ?.map((k, v) => MapEntry(k as String, (v as num).toDouble()));
    return AdminCard(
        id: j['id'] as String,
        imageKey: j['imageKey'] as String,
        setCode: j['setCode'] as String,
        title: j['title'] as String?,
        isActive: j['isActive'] as bool,
        version: j['version'] as int,
        tags: (a['tags'] as List).cast<String>(),
        colors: weights('colors'),
        colorCues: weights('colorCues'),
        shapes: weights('shapes'),
        meanings: features('meanings'),
        details: features('details'),
        names: ((a['names'] as List?) ?? const []).cast<String>());
  }
  final String id;
  final String imageKey;
  final String setCode;
  final String? title;
  final bool isActive;
  final int version;
  final List<String> tags;
  final Map<String, double>? colors, shapes, colorCues;
  final List<CardFeature> meanings;
  final List<CardFeature> details;

  /// Как карту называют вслух: основное название и синонимы (боты говорят ими голосом).
  final List<String> names;
  Json toJson() => {
        'id': id,
        'imageKey': imageKey,
        'title': title,
        'setCode': setCode,
        'isActive': isActive,
        'version': version,
        'annotation': {
          'tags': tags,
          if (colors != null) 'colors': colors,
          if (colorCues != null) 'colorCues': colorCues,
          if (shapes != null) 'shapes': shapes,
          'meanings': meanings.map((m) => m.toJson()).toList(),
          'details': details.map((d) => d.toJson()).toList(),
          'names': names
        }
      };
}

class AdminCardSet {
  const AdminCardSet(this.code, this.title);
  final String code;
  final String title;
}

class AdminCardPage {
  const AdminCardPage(
      {required this.cards, required this.total, required this.sets});
  factory AdminCardPage.fromJson(Json j) => AdminCardPage(
      cards: (j['cards'] as List)
          .map((e) => AdminCard.fromJson(Map<String, dynamic>.from(e as Map)))
          .toList(),
      total: j['total'] as int,
      sets: (j['sets'] as List)
          .map((e) => AdminCardSet(e['code'] as String, e['title'] as String))
          .toList());
  final List<AdminCard> cards;
  final int total;
  final List<AdminCardSet> sets;
}
