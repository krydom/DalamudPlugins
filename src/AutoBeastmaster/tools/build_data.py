"""Regenerate the independent data pack offline. See NOTICE.md for input filenames."""
import json, sys, math, collections, pathlib
base=pathlib.Path(__file__).resolve().parents[1]
work=pathlib.Path(sys.argv[1]) if len(sys.argv)>1 else base/'dev'
def read(n): return (work/n).read_text(encoding='utf-8-sig')
def write(n,rows):
    (base/'Data'/n).write_text('[\n'+',\n'.join('  '+json.dumps(r, ensure_ascii=False,separators=(',',':')) for r in rows)+'\n]\n',encoding='utf-8',newline='\n')
maps={4:148,5:152,6:153,7:154,15:134,16:135,17:137,18:138,19:139,20:140,21:141,22:145,23:146,24:147,25:156,30:180,53:155}
names={int(i):n for i,n in (l.split('\t',1) for l in read('names.tsv').splitlines() if '\t' in l)}
species={int(l.split()[1]):l.split()[2] for l in read('extra.txt').splitlines() if l.startswith('B ')}
locations=collections.defaultdict(list)
for n,m in json.loads(read('monsters.json')).items():
    for p in m.get('positions',[]):
        if p['map'] in maps and not p.get('fate') and 0<int(n) and int(n)!=541 and 0<p['level']<=50 and 0<p['hp']<13000 and names.get(int(n)) and 1<p['x']<42 and 1<p['y']<42:
            locations[maps[p['map']]].append((p['x'],p['y'],p['level'],int(n)))
# Average combat value of a patch is estimated around an actual spawn. Retain
# separated alternatives so a cleared camp, cliff or missing attunement isn't fatal.
camps=[]
for level in range(1,50):
    zones=[]
    for z,pts in locations.items():
        good=[p for p in pts if max(1,level-3)<=p[2]<=level]
        if len(good)<3:continue
        ranked=[]
        for x,y,lv,i in good:
            nearby=[t for t in good if math.hypot(t[0]-x,t[1]-y)<2.4]
            harm=sum(1 for a,b,k,n in pts if k>level+1 and math.hypot(a-x,b-y)<1.6)
            score=sum(1-0.18*(level-t[2]) for t in nearby)-1.8*harm+(lv-level)*0.24
            if score>0:ranked.append((round(score,2),x,y,i))
        chosen=[]
        for q in sorted(ranked, reverse=True):
            if all(math.hypot(q[1]-p[1],q[2]-p[2])>1.15 for p in chosen): chosen.append(q)
            if len(chosen)>=4:break
        if chosen: zones.append((chosen[0][0],z,chosen))
    assert zones,level
    for _,z,chosen in sorted(zones, reverse=True)[:5]:
        for _,x,y,i in chosen:camps.append(dict(Level=level,Zone=z,X=x,Y=y,NameId=i))
write('Camps.json',camps)
# Field rows sourced from MobGrinder. Thin duplicate spawn records within the
# same scan radius, preferring low level samples, preserving the original sites.
wild={r['number']:r for r in json.loads(read('mob.json'))['entries']}
jars=[1,15,17,18,28,35,37,38,43,44,45,46,47,48,49,50]
prices=[0,10,20,20,15,10,20,30,35,35,35,35,35,35,40,40]
duties={
 17:[(1038,554,'铜铃铜山')],18:[(1245,1188,'日影地修炼所')],
 37:[(1303,1585,'樵鸣洞')],38:[(1303,1590,'樵鸣洞'),(368,2162,'死化奇美拉讨伐战')],
 43:[(369,2161,'海德拉讨伐战'),(151,3227,'暗之世界')],44:[(363,2578,'无限城市街古迹')],
 45:[(363,2556,'无限城市街古迹')],46:[(160,2261,'天狼星灯塔')],47:[(1062,3038,'披雪大冰壁')],
 48:[(387,3014,'沙斯塔夏溶洞（困难）')],49:[(355,2609,'巴哈姆特入侵之章 1')],50:[(174,727,'古代人迷宫')]}
fates={38:(147,49,[647],1446),50:(155,50,[505,506],655)}
book=[]
for i in range(1,51):
    row=wild.get(i)
    r=dict(Id=i,Name=species[i],Zone=0,Level=1,NameIds=[],Sites=[],Fates=[],Duties=[])
    if row:
        z=row['territoryId']
        ids=row['nameIds']
        points=[(p['x'],p['y']) for p in row['points']]
        if i in (17,46):
            for ln in read('spawn.csv').splitlines()[1:]:
                _,nid,zone,point,_=ln.split(',')
                if int(nid) in ids and int(zone)==z:
                    x,y,_=map(float,point.split(';'))
                    if x!=21.48:points.append((x,y))
        # Retain the original approximate sites where the data has no precise spawns.
        ordered=[(x,y) for x,y,l,n in sorted(locations[z],key=lambda q:q[2]) if n in ids and row['minLevel']<=l<=row['maxLevel']]+points
        sites=[]
        for a,b in ordered:
            if all(math.hypot(a-p['X'],b-p['Y'])>0.88 for p in sites):sites.append(dict(X=a,Y=b))
        assert sites and all(names.get(k) for k in ids)
        # Anchor the first site, then patrol neighboring points together.
        remaining=sites[1:]
        sites=sites[:1]
        while remaining:
            at=sites[-1]
            nxt=min(remaining,key=lambda p: math.hypot(p["X"]-at["X"],p["Y"]-at["Y"]))
            remaining.remove(nxt)
            sites.append(nxt)
        r.update(Zone=z,Level=row['minLevel'],NameIds=ids,Target=' / '.join(dict.fromkeys(names[k] for k in ids)),Sites=sites)
    elif i in fates:
        z,lv,fs,nid=fates[i];r.update(Zone=z,Level=lv,NameIds=[nid],Target=names[nid],Fates=fs)
    elif i!=1:r['Level']={18:20,37:38}.get(i,50)
    if i in jars:
        j=jars.index(i)
        r.update(Jar=49805+j,Cost=prices[j],Crystal=0 if i==1 else 51734 if j<=7 else 51735,Quest=71026 if i==1 else 71030 if j<6 else 71032 if j<=7 else 71034)
    for zone,nid,label in duties.get(i,[]):r['Duties'].append(dict(Zone=zone,NameId=nid,Place=label,Target=names[nid]))
    book.append(r)
write('Bestiary.json',book)
print(len(book),'species,',len(camps),'level points,',sum(len(r['Sites']) for r in book),'field sites')
print([(l,[z for z in dict.fromkeys(p["Zone"] for p in camps if p['Level']==l)]) for l in range(1,50) if l%5==0 or len(set(p['Zone'] for p in camps if p['Level']==l))<2])
