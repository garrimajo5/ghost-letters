"""Validate the reviewed catalog and rank controls with CardTags' production formula.

Default mode fails on structural errors AND unmet full-catalog rank requirements.
--structure-only skips ranking acceptance (useful for checking data independently).
--report PATH saves all top-ten neighbors, pair scores, and rank failures as JSON.
Tie order is deterministic by card ID; tied ranks are also reported explicitly.
"""
import argparse
from collections import Counter
import json
import math
import re
from pathlib import Path
from retag_cards import ACTIONS, PROPERTIES

ROOT = Path(__file__).resolve().parents[2] / 'client/assets/cards'
COLORS = set('red orange yellow green blue purple pink brown black white gray'.split())
UNTRUSTED = {'shape-diagonal', 'shape-compact', 'shape-spiky'}
# Материал предмета — слабый признак, как в CardTags.Materials / BotTuning.MaterialWeight:
# считается отдельно от смысла и с малым весом, разметка по картинке может быть ошибочной.
MATERIALS = set('bone ceramic clay fabric fur glass leather metal paper plastic rubber stone straw wax wood wool gold silver steel'.split())
MATERIAL_WEIGHT = .055
SHARED_ACTION_WEIGHT = .90
MATERIAL_SUBJECTS = {
    'plank': 'wood', 'brushwood': 'wood', 'wooden-crutch': 'wood',
    'gold-leaf-booklet': 'gold', 'gold-bar': 'gold', 'gold-nugget': 'gold', 'silver-bar': 'silver',
}


def is_material(tag):
    return tag in MATERIALS or tag.startswith('material-accent-') and tag.removeprefix('material-accent-') in MATERIALS


class Features(dict):
    """Main tag weights plus visible detail tags for the surface fallback."""
    def __init__(self, main, details):
        super().__init__((tag, 1.0) for tag in main)
        self.details = {tag for tag in details if group(tag) == 0 and not is_material(tag)}


def group(t):
    if t.startswith('material-accent-') and is_material(t):
        return 3
    return 1 if t.startswith('shape-') else 2 if t in COLORS or (t.startswith(('accent-', 'dominant-')) and t.split('-', 1)[1] in COLORS) else 0


def features(tags, details, associations, secondary=.35, scale=.5, reviewed=None):
    result = {}
    for card, values in tags.items():
        removed = {d['tag'] for d in details.get(card, [])}
        main = set(values) - removed
        main -= {'shape-diagonal', 'shape-compact'}
        if not main.intersection({'sharp','cactus','thorn','spike','star','starfish'}):
            main.discard('shape-spiky')
        own = Features(main, removed)
        for d in associations.get(card, []):
            if group(d['tag']) == 0 and d['tag'] not in own:
                own[d['tag']] = min(.95, d['weight']) * secondary * scale
        own.graded = reviewed is not None and card in reviewed
        if own.graded:
            row = reviewed[card]
            row = {**row, 'meanings': {**row['meanings'], **row.get('materials', {})}}
            own.subject = next(iter(row['meanings']))
            own.clear()
            own.update({t: w * (w + (1-w) * min(1, secondary * 2 * scale)) for t,w in row['meanings'].items()})
            own.material_accents = {t for t,w in row['meanings'].items() if is_material(t) and w >= .85}
            own.update({'shape-'+t: w for t,w in row['shapes'].items()})
            own.update({'dominant-'+t: w for t,w in row['colors'].items()})
            own.update({t: 1 for t in main if group(t) == 3})
            own.details.difference_update(row['meanings'])
            own.details.update(row.get('details',{}))
        result[card] = own
    counts = Counter(t for marks in result.values() for t in marks if group(t) == 0)
    specificity = {t: (SHARED_ACTION_WEIGHT if t in ACTIONS else 1) *
                   min(1, math.log((len(result) + 32) / (n + 1)) / math.log(8)) for t, n in counts.items()}
    for marks in result.values():
        marks.specificity = specificity
    return result


def similarity(x, y):
    def overlap(a, b):
        union = sum(max(a.get(t,0),b.get(t,0)) for t in a.keys()|b.keys())
        confidence = min(max(a.values(),default=0), max(b.values(),default=0))
        specificity = getattr(x, 'specificity', {})
        return confidence * sum(specificity.get(t, 1) * min(a[t],b[t]) for t in a.keys()&b.keys()) / union if union else 0
    def match(g):
        a = {t:v for t,v in x.items() if group(t)==g and not is_material(t) and (g!=2 or t.startswith('dominant-'))}
        b = {t:v for t,v in y.items() if group(t)==g and not is_material(t) and (g!=2 or t.startswith('dominant-'))}
        return overlap(a, b)
    meaning = match(0)
    if getattr(x, 'graded', False) or getattr(y, 'graded', False):
        anchor = max((getattr(x,'specificity',{}).get(t,1) * min(x[t],y[t])
                      for t in x.keys() & y.keys() if group(t)==0 and not is_material(t)), default=0)
        meaning += (1-meaning) * .45 * anchor * anchor
    if any(t.startswith('subject-') and w == 1 and y.get(t) == 1 for t, w in x.items()):
        meaning = max(meaning, .70)
    graded = getattr(x,'graded',False) and getattr(y,'graded',False)
    if graded:
        def named_object(subject, related):
            return related.get(subject.subject, 0) * (SHARED_ACTION_WEIGHT if subject.subject in ACTIONS else 1)
        named = max(named_object(x, y), named_object(y, x))
        meaning = max(meaning, .76 * named * named)
    shape = max((min(w,y.get(t,0)) for t,w in x.items() if t.startswith('shape-')),default=0) if graded else match(1)
    if meaning or shape:
        subject, silhouette = .8 * meaning, .12 * shape
        stronger = max(subject, silhouette)
        return stronger + (1 - stronger) * .05 * min(subject, silhouette)
    dx, dy = getattr(x, 'details', set()), getattr(y, 'details', set())
    if dx.intersection(dy) or any(y.get(t, 0) > 0 for t in dx) or any(x.get(t, 0) > 0 for t in dy):
        return 0  # Default detail attention is zero, but a visible detail precludes a colour reading.

    def accents(features):
        marks = {t.removeprefix('material-accent-') for t, w in features.items() if w == 1 and t.startswith('material-accent-') and is_material(t)}
        return marks | getattr(features, 'material_accents', set()) | {MATERIAL_SUBJECTS[t] for t, w in features.items() if w == 1 and t in MATERIAL_SUBJECTS}

    material = MATERIAL_WEIGHT if accents(x).intersection(accents(y)) else 0
    color = (sum(min(w,y.get(t,0)) for t,w in x.items() if t.startswith('dominant-'))
             if graded else match(2))
    return max(.05 * color, material)


def control_report(data, names):
    def cid(n):return f'orig_{n:04}'
    queries = [706,575,421,402,435,523,106,427,134]
    rankings = {cid(q):sorted(((k,similarity(data[cid(q)],v)) for k,v in data.items() if k!=cid(q)),key=lambda z:(-z[1],z[0])) for q in queries}
    checks = []
    def rank(a,b,limit):
        ranked=rankings[cid(a)]; position=next(i+1 for i,(k,_) in enumerate(ranked) if k==cid(b))
        score=similarity(data[cid(a)],data[cid(b)])
        tied_rank=1+sum(s>score+1e-12 for _,s in ranked)
        checks.append(dict(kind='rank',source=cid(a),target=cid(b),rank=position,tied_rank=tied_rank,limit=limit,passed=position<=limit,score=score))
    def closer(a,b,c,allow_equal=False):
        good=similarity(data[cid(a)],data[cid(b)]);bad=similarity(data[cid(a)],data[cid(c)])
        checks.append(dict(kind='comparison',source=cid(a),target=cid(b),distractor=cid(c),score=good,distractor_score=bad,passed=good>=bad if allow_equal else good>bad))
    rank(706,628,3);closer(706,628,339)
    rank(575,628,5);rank(575,279,5)
    rank(421,27,5);rank(402,27,5)
    closer(435,27,117,True);closer(435,27,395,True)
    for q in (523,106):
        closer(q,15,268);closer(q,15,628)
    rank(427,134,3);rank(134,427,3)
    for q in (427,134):
        closer(q,134 if q==427 else 427,120)
        pos=next(i+1 for i,(k,_) in enumerate(rankings[cid(q)]) if k==cid(120))
        checks.append(dict(kind='far',source=cid(q),target=cid(120),rank=pos,limit=10,passed=pos>10))
    return dict(checks=checks,top10={c:[dict(card=k,name=names[k][0],score=round(s,8)) for k,s in v[:10]] for c,v in rankings.items()})


def validate(root, tags, details, manual, associations):
    errors=[]
    manifest=json.loads((root/'cards.json').read_text('utf-8'))
    entries=[c for s in manifest['sets'] for c in s['cards']] + [dict(id=k, file=k+'.webp') for k in manifest.get('archived', [])]
    expected={c['id'] for c in entries}
    if len(expected)!=len(entries):errors.append('Duplicate card IDs in manifest')
    for card in entries:
        if not (root/card['file']).is_file():errors.append(f"Missing image: {card['file']}")
    vocab=set(re.findall(r'^\| `([^`]+)` \|', (root/'vocabulary.md').read_text('utf-8'),re.M))
    for name,data in [('tags',tags),('details',details),('details_manual',manual),('associations',associations)]:
        if set(data)!=expected:errors.append(f'{name}: key coverage differs from images')
        for card,values in data.items():
            keys=values if name=='tags' else [d['tag'] for d in values]
            if len(keys)!=len(set(keys)):errors.append(f'{name}/{card}: duplicate tags')
            for t in keys:
                if t not in vocab:errors.append(f'{name}/{card}: unknown tag {t}')
                if not re.fullmatch(r'[a-z]+(?:-[a-z]+)*',t):errors.append(f'{name}/{card}: invalid kebab-case {t}')
            if name!='tags':
                for d in values:
                    if set(d)!={'tag','weight','label'} or not d['label'].strip() or not isinstance(d['weight'],(float,int)) or isinstance(d['weight'],bool) or not math.isfinite(d['weight']) or not 0<d['weight']<=1:
                        errors.append(f'{name}/{card}: invalid weighted entry {d}')
                    if name=='associations' and (group(d['tag'])!=0 or d['tag'] in tags.get(card, []) or d['weight'] not in (.3,.5,.8,.9)):
                        errors.append(f'{name}/{card}: duplicate, nonsemantic, or invalid association weight')
    for card,values in tags.items():
        groups=[[t for t in values if group(t)==g] for g in range(3)]
        if not 6<=len(groups[0])<=14 or not 1<=len(groups[1])<=2 or not 1<=len(groups[2])<=2:errors.append(f'{card}: group counts {[len(g) for g in groups]}')
        if not ACTIONS.intersection(values) or not PROPERTIES.intersection(values):errors.append(f'{card}: missing action/property')
        if UNTRUSTED.intersection(values):errors.append(f'{card}: unreliable shape')
        if set(values)&{d['tag'] for d in details.get(card,[])}:errors.append(f'{card}: detail shadows main tag')
        for d in manual.get(card,[]):
            if d not in details.get(card,[]):errors.append(f'{card}: manual detail not merged')
    return errors


def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--root',type=Path,default=ROOT);p.add_argument('--report',type=Path);p.add_argument('--structure-only',action='store_true');a=p.parse_args()
    def read(f):return json.loads((a.root/f).read_text('utf-8'))
    tags,details,manual,assoc=(read(f) for f in ('tags.json','details.json','details_manual.json','associations.json'))
    errors=validate(a.root,tags,details,manual,assoc)
    reviewed = read('weights.json')
    for card, row in reviewed.items():
        if card not in tags or set(row)-{'details','depictedParts','materials','colorCues'} != {'meanings','colors','shapes'}:
            errors.append(f'{card}: unknown card or feature group')
            continue
        colors, meanings = row['colors'], row['meanings']
        cues = row.get('colorCues', {})
        for cue in cues:
            parts = cue.split('-')
            pair = len(parts) == 3 and parts[0] == 'pair' and parts[1] < parts[2] and set(parts[1:]) <= colors.keys()
            if not (cue in colors or cue in {'striped','spotted','checked'} or pair):
                errors.append(f'{card}: invalid colour cue {cue}')
        if not cues or any(not is_material(t) for t in row.get('materials', {})):
            errors.append(f'{card}: missing colour cues or invalid material')
        if not 1 <= len(colors) <= 3 or set(colors)-COLORS or abs(sum(colors.values())-1) > 1e-8:
            errors.append(f'{card}: invalid palette')
        if not row['shapes'] or not meanings or max(meanings.values()) != 1 or list(meanings.values()) != sorted(meanings.values(), reverse=True):
            errors.append(f'{card}: missing shape or unordered meanings')
        if any(not math.isfinite(w) or not 0 < w <= 1 for kind,marks in row.items() if kind != 'depictedParts' for w in marks.values()):
            errors.append(f'{card}: invalid weight')
        for tag, part in row.get('depictedParts', {}).items():
            if tag not in meanings and tag not in row.get('materials', {}) or not isinstance(part, str) or not part.strip() or len(part) > 80:
                errors.append(f'{card}: invalid depicted part for {tag}')
        if any(t in meanings or group(t) != 0 or w > .15 for t,w in row.get('details',{}).items()):
            errors.append(f'{card}: details must have distinct keys and small weights')
    report=control_report(features(tags,details,assoc,reviewed=reviewed),read('names.json')) if not errors else {'checks': [], 'top10': {}}
    report['structural_errors']=errors
    report['scoring']={'method':'CardTags.Similarity(a,b)', 'attention':[.8,.15,.05], 'secondary_meanings':.35, 'association_scale':.5, 'details_attention':0, 'shared_action_weight':SHARED_ACTION_WEIGHT, 'candidate_scope':f'all {len(tags)} cards except the query', 'tie_break':'card ID ascending; tied_rank also reported'}
    report['stats']={'cards':len(tags),'tag_assignments':sum(map(len,tags.values())),'unique_main_tags':len(set(t for v in tags.values() for t in v)), 'group_assignments':{str(g):sum(group(t)==g for v in tags.values() for t in v) for g in range(3)}}
    report['stats']['reviewed_cards'] = len(reviewed)
    if a.report:a.report.parent.mkdir(parents=True,exist_ok=True);a.report.write_text(json.dumps(report,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    print(json.dumps(report['stats'],ensure_ascii=False))
    for e in errors:print('ERROR',e)
    if not a.structure_only:
        for c in report['checks']:print('PASS' if c['passed'] else 'FAIL',json.dumps(c,ensure_ascii=False))
        for card,top in report['top10'].items():print(card,' '.join(f"{r['card']}:{r['score']:.4f}" for r in top))
    print(f"Structure: {len(errors)} errors; controls: {sum(c['passed'] for c in report['checks'])}/{len(report['checks'])}")
    return 1 if errors or (not a.structure_only and any(not c['passed'] for c in report['checks'])) else 0

if __name__=='__main__':raise SystemExit(main())
