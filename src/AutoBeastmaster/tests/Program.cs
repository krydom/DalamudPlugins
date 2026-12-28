using System.Numerics;
using AutoBeastmaster.Core;

int checks = 0;
void Ok(bool ok, string what)
{
    if (!ok)
        throw new Exception(what);
    checks++;
}
World Base(int level = 1, uint zone = 148) => new()
{
    Owner = 33,
    Job = 43,
    Level = level,
    Effective = level,
    Hp = 100,
    Gil = 2000000,
    EmptySlots = 20,
    Loading = false,
    Pet = false,
    ActiveHorn = 1,
    HornPets = [1, 0, 0],
    GcdRemaining = 0,
    Flying = false,
    CanFly = true,
    Casting = false,
    Low = 0,
    High = 0,
    CanTrade = 0,
    Combo = 0,
    Selected = 0,
    Zone = zone,
    Now = 100000,
    BookReady = true,
    Known = 2,
    Position = new(0, 0, 0),
    Crystals = Catalog.Camps.Select(a => a.Zone).Union(Catalog.Book.Select(b => b.Zone)).Where(z => z != 0)
        .Select(z => new Crystal(z, z + 100, 200)).ToArray()
};
Runner New(World w, Mode mode = Mode.Together, ulong mask = Catalog.All, Options? options = null)
    => new(mode, options ?? new()
    {
        Ride = false,
        Horn = false
    }, w, mask, _ => { });
Mob MobAt(uint name, int level = 1, ulong id = 10, bool free = true, ushort fate = 0) =>
    new(id, name, "test", level, new(1, 0, 1), 1, 100, 100, free, !free, !free, true, fate, true, true, false);

Catalog.Validate();
Ok(Catalog.Book.Count(b => b.Sites.Length != 0) == 40, "40 wild");
Ok(Catalog.Book.Count(b => b.Fates.Length > 0) == 2, "special FATE");
Ok(Catalog.Book.Count(b => b.Jar != 0) == 16, "jars");
Ok(Catalog.Book.Select(b => b.Bit).Aggregate((a, b) => a | b) == Catalog.All, "bitmask");
Ok(Catalog.Book.Where(b => b.Jar == 0).All(b => b.Sites.Length > 0), "all sources");
foreach (var b in Catalog.Book)
{
    Ok((b.Id == 1 || b.Sites.Length > 0 || b.Duties.Length > 0) && b.Sites.All(s => s.Valid), b.Title);
    Ok(b.Jar == 0 || b.Jar == 49805 || (b.Crystal is 51734 or 51735 && b.Cost > 0), b.Name);
    foreach (var id in b.NameIds)
        Ok(id != 0, "empty mob id");
}
foreach (int level in Enumerable.Range(1, 49))
{
    var routes = Catalog.Routes[level].ToArray();
    Ok(routes.Select(c => c.Zone).Distinct().Count() >= 2, "backup " + level);
    Ok(routes.All(c => c.Valid && c.NameId != 541), "level points " + level);
    var w = Base(level, routes[0].Zone);
    var r = New(w, Mode.Level);
    var mv = r.Decide(w);
    Ok(mv.Verb == Verb.Move && mv.Project, "grind destination " + level + " " + mv);
    w = w with
    {
        Position = mv.Point,
        Enemies = [MobAt(routes[0].NameId, level) with { Position = mv.Point }]
    };
    var shot = r.Decide(w);
    Ok(shot.Verb == Verb.Skill && shot.Id == Skill.Smash, "engage " + level);
}
foreach (var b in Catalog.Book.Where(b => b.Sites.Length > 0))
{
    var w = Base(b.Level, b.Zone) with
    {
        Enemies = [MobAt(b.NameIds.First(), b.Level)]
    };
    var r = New(w, Mode.Collect, b.Bit);
    var opener = r.Decide(w);
    Ok(opener.Verb == Verb.Skill && opener.Id == Skill.Smash, "same-level opener " + b.Title + opener.Status);
    r.Accepted(w, opener);
    var low = w.Enemies[0] with
    {
        Hp = 7,
        Free = false,
        Fighting = true,
        Aggro = true,
        Marked = false
    };
    w = w with
    {
        Now = w.Now + 3000,
        Combat = true,
        Enemies = [low]
    };
    var mark = r.Decide(w);
    Ok(mark.Id == Skill.Capture && mark.Extras == null, "low mark " + b.Id);
    r.Accepted(w, mark);
    Ok(r.Decide(w with { Now = w.Now + 500 }).Verb == Verb.Wait, "await own mark " + b.Id);
    w = w with
    {
        Now = w.Now + 3000,
        Enemies = [low with { Marked = true }]
    };
    Ok(r.Decide(w).Id == Skill.Smash, "finish " + b.Id);
    w = w with
    {
        Combat = false,
        Enemies = [],
        Known = w.Known | b.Bit
    };
    var end = r.Decide(w);
    Ok(end.Verb == Verb.Stop && r.Added == 1, "capture confirmed " + b.Id);
    if (b.Level > 1)
    {
        w = w with
        {
            Known = 2,
            Level = b.Level - 1,
            Effective = b.Level - 1,
            Enemies = [low with { Free = true, Aggro = false }]
        };
        Ok(New(w, Mode.Collect, b.Bit).Decide(w).Verb == Verb.Stop, "cannot get higher level " + b.Id);
    }
}
foreach (var b in Catalog.Book)
{
    foreach (var d in b.Duties)
    {
        var w = Base(50, d.Zone) with
        {
            Duty = true,
            Enemies = [MobAt(d.NameId, 50)]
        };
        var r = New(w, Mode.Duty, b.Bit);
        Ok(r.Decide(w).Verb == Verb.Wait, "don't pull bosses");
        w = w with
        {
            Enemies = [MobAt(d.NameId, 50, free: false)]
        };
        Ok(r.Decide(w).Id == Skill.Capture, "duty " + d.Place + " " + d.Target);
        w = w with
        {
            Enemies = [w.Enemies[0] with { Marked = true, Hp = 80 }]
        };
        Ok(r.Decide(w).Verb == Verb.Wait, "own mark kept");
        w = w with
        {
            Known = w.Known | b.Bit
        };
        Ok(r.Decide(w).Verb == Verb.Stop, "duty known");
    }
    foreach (var f in b.Fates)
    {
        var w = Base(50, b.Zone) with
        {
            Inside = f,
            Events = [new(f, "boss", b.Level, 50, 40, 30, Vector3.Zero, 50, true, false)],
            Enemies = [MobAt(b.NameIds[0], b.Level, free: false, fate: f)]
        };
        Ok(New(w, Mode.Collect, b.Bit).Decide(w).Id == Skill.Capture, "FATE " + f);
    }
}
Console.WriteLine($"Routes / species / duty / level: {checks} checks");
{
    var w = Base(50, 148) with
    {
        Known = 0,
        OwnedJars = Catalog.All
    };
    var r = New(w, Mode.Jars);
    var used = new HashSet<uint>();
    foreach (var b in Catalog.Book.Where(b => b.Jar != 0))
    {
        var a = r.Decide(w);
        Ok(a.Verb == Verb.Item && a.Id == b.Jar && used.Add(a.Id), "jar " + a);
        r.Accepted(w, a);
        w = w with
        {
            Now = w.Now + 2000
        };
        Ok(r.Decide(w).Verb == Verb.Wait, "jar requires proof");
        w.Known |= b.Bit;
    }
    Ok(r.Decide(w).Verb == Verb.Stop && used.Count == 16, "jar run done");
    w = Base(50) with
    {
        OwnedJars = Catalog.All
    };
    Ok(New(w, Mode.Collect, 1UL << 18).Decide(w).Verb == Verb.Stop, "no implicit spending");
    var rr = New(w, Mode.Jars, 1UL << 18);
    var a2 = rr.Decide(w);
    rr.Accepted(w, a2);
    Ok(rr.Decide(w with
    {
        Now = w.Now + 9500
    }).Verb == Verb.Stop, "unconfirmed item never used twice");
}
// Middle La Noscea at Lv.10. An eligible event wins before selecting a
// wild target, but it must not interrupt an existing fight.
{
    var point = Catalog.Routes[10].First(c => c.Zone == 134).World;
    var sprite = MobAt(56, 10) with { Name = "水元精", Position = point };
    var sprout = MobAt(405, 7, 11) with { Name = "小蔓德拉", Position = point };
    var w = Base(10, 134) with { Known = Catalog.All, Position = point, Enemies = [sprite, sprout] };
    var log = new List<string>();
    Runner Run() => new(Mode.Together, new Options { Ride = false, Horn = false }, w, Catalog.All, log.Add);
    var r = Run();
    var start = r.Decide(w);
    Ok(start.Id == Skill.Smash && start.Target == sprite.Id &&
        log.Any(s => s.Contains("未读到本图")) && log.Any(s => s.Contains("野外练级 · 水元精")), "ordinary grind during gap");
    var e = new Event(666, "active", 6, 10, 36, 0, point + new Vector3(60, 0, 0), 20, false, true);
    var active = w with { Events = [e] };
    Ok(r.Decide(active).Target == sprite.Id, "no interruption of selected enemy");
    var next = Run();
    var filtered = w with
    {
        Enemies = [sprout],
        Events = [e with { Id = 201, Level = 5 }, e with { Id = 202, Level = 11 }, e with { Id = 203, Normal = false },
            e with { Id = 204, Left = 35 }, e with { Id = 205, Boss = true }, e with { Id = 206, Progress = 100 }]
    };
    var grind = next.Decide(filtered);
    Ok(grind.Id == Skill.Smash && grind.Target == sprout.Id && log.Any(s => s.Contains("野外练级 · 小蔓德拉")),
        "known nearby species at minimum grind level");
    var reason = log.Single(s => s.Contains("无符合条件的场次"));
    Ok(new[] { "Lv.6～10", "非练级类型", "剩余时间不足", "首领进度为零", "已完成" }.All(reason.Contains),
        "explain filtered FATEs");
    var gap = filtered with { Enemies = [] };
    next.Decide(gap);
    next.Decide(gap);
    Ok(log.Count(s => s == reason) == 1, "deduplicate reason while traveling");
    Ok(next.Decide(active).Key == "e666", "appropriate FATE outranks new wild target");
    Ok(next.Decide(active with { Events = [e with { Left = 3 }] }).Key == "e666", "keep active FATE near end");
    next.Decide(gap);
    Ok(log.Count(s => s == reason) == 2, "explain next gap after an event");
    Ok(Run().Decide(active with { Events = [e with { Boss = true, Progress = 1, Level = 10 }] }).Key == "e666",
        "same-level active boss is eligible");
    Run().Decide(active with { Combat = true, Enemies = [sprite with { Aggro = true, Fighting = true, Free = false }] });
    Ok(log.Any(s => s.Contains("还击 · 水元精")), "retaliation logged separately");
}
{
    var w = Base(32) with
    {
        Events = [new(666, "normal", 30, 31, 500, 0, new(80, 0, 80), 30, false, true)]
    };
    var r = New(w, Mode.Level);
    Ok(r.Decide(w).Key == "e666", "FATE before mobs");
    w = w with
    {
        Inside = 666,
        Position = new(80, 0, 80)
    };
    Ok(r.Decide(w).Verb == Verb.Sync, "level sync");
    w = w with
    {
        Synced = 666,
        Effective = 31,
        Enemies = [MobAt(36, 30, fate: 666) with { Position = w.Position }]
    };
    Ok(r.Decide(w).Verb == Verb.Skill, "hit fate mob");
    w = w with
    {
        Events = [],
        Inside = 0,
        Enemies = []
    };
    Ok(r.Decide(w).Verb is Verb.Move or Verb.Teleport, "resume grind");
}
{
    var w = Base() with
    {
        Enemies = [MobAt(37)]
    };
    var r = New(w, Mode.Collect, 4);
    var c = r.Decide(w);
    r.Accepted(w, c);
    w = w with
    {
        Now = w.Now + 5000,
        Enemies = []
    };
    Ok(r.Decide(w).Verb == Verb.Wait, "no assumed kill");
    w = w with
    {
        Now = w.Now + 3000,
        Enemies = [MobAt(37, id: 15)]
    };
    var retry = r.Decide(w);
    Ok(retry.Target == 15 && r.Added == 0, "retry unconfirmed target");
    Ok(retry.Id == Skill.Capture, "target lost before marking, protect the next specimen");
    Ok(New(w with
    {
        BookReady = false
    }, Mode.Collect).Decide(w with
    {
        BookReady = false
    }).Verb == Verb.Wait, "unready");
    var c1 = New(w, Mode.Collect, 4);
    Ok(c1.Decide(w with
    {
        Enemies = [MobAt(37) with { Free = false, Fighting = true }]
    }).Verb != Verb.Skill, "other claim");
    Ok(New(w, Mode.Collect, 4).Decide(w with
    {
        Enemies = [MobAt(37, 2)]
    }).Verb != Verb.Skill, "overlevel enemy");
    Ok(New(w, Mode.Collect, 4).Decide(w with
    {
        Enemies = [MobAt(37, fate: 112)]
    }).Verb != Verb.Skill, "foreign FATE");
    Ok(New(w, Mode.Collect, 4).Decide(w with
    {
        Zone = 135,
        Crystals = []
    }).Verb == Verb.Stop, "no attunement");
    Ok(New(w, Mode.Collect, 4).Decide(w with
    {
        Zone = 135,
        Gil = 3050
    }).Verb == Verb.Stop, "gil reserve");
    var travel = New(w, Mode.Collect, 4);
    var t = travel.Decide(w with
    {
        Zone = 135
    });
    Ok(t.Verb == Verb.Teleport && t.Target == 148, "teleport");
    travel.Accepted(w, t);
    Ok(travel.Decide(w with
    {
        Now = w.Now + 5000,
        Zone = 135
    }).Verb == Verb.Wait, "no re-teleport while pending");
    Ok(travel.Decide(w with
    {
        Now = w.Now + 5100,
        Zone = 138
    }).Verb == Verb.Stop, "mismatched teleport");
    Ok(New(w, Mode.Collect, 4).Decide(w with
    {
        Pet = true
    }).Verb == Verb.Recall, "recall before capture");
    Ok(New(w, Mode.Collect, 4).Decide(w with
    {
        Mounted = true
    }).Verb == Verb.Land, "land before combat");
    Ok(New(w, Mode.Collect, 4).Decide(w with
    {
        Hp = 40
    }).Verb == Verb.Wait, "regenerate");
    Ok(New(w, Mode.Collect, 4).Decide(w with
    {
        Hp = 40,
        Combat = true,
        Enemies = [MobAt(90, free: false)]
    }).Verb == Verb.Skill, "defend before rest");
    foreach (var invalid in new[] { w with { Job = 1 }, w with { Owner = 9 }, w with { Dead = true }, w with { Blocked = true }, w with { Duty = true }, w with { Hp = 0 }, w with { EmptySlots = 0 } })
        Ok(New(w).Decide(invalid).Verb == Verb.Stop, "hard stop");
    Ok(New(w).Decide(w with
    {
        Busy = true
    }).Verb == Verb.Wait, "pause for dialogue");
}
Ok(Skill.Combo(1, Skill.Smash) == Skill.Smash && Skill.Combo(2, Skill.Smash) == Skill.Bite &&
    Skill.Combo(11, Skill.Bite) == Skill.Smash && Skill.Combo(12, Skill.Bite) == Skill.Split, "combo by level");

{
    var w = Base();
    var a = new Order(Verb.Move, "path", Point: new(5, 2, 4), Project: true, Key: "x");
    var api = new PathStub();
    var nav = new Navigator(api);
    Ok(nav.Move(w, a) == NavState.Moving && !api.Running, "start cancellable query");
    var delayed = api.PendingPath;
    var token = api.Token;
    nav.Stop();
    delayed.SetResult([new(5, 1, 4)]);
    Ok(token.IsCancellationRequested && !api.Running && api.Stops == 0, "late path ignored");
    nav.Move(w, a);
    api.PendingPath.SetResult([new(5, 1, 4)]);
    nav.Move(w, a);
    Ok(api.Running && api.End == new Vector3(5, 1, 4), "follow query");
    nav.Stop();
    Ok(!api.Running && api.Stops == 1, "cancel own path");
    nav.Move(w, a);
    api.PendingPath.SetResult([new(5, 1, 4)]);
    nav.Move(w, a);
    api.End = new(90, 3, 41);
    Ok(nav.Move(w, a) == NavState.Halt && api.Stops == 1 && api.Running, "external path never cancelled");
    api.Running = false;
    api.Ready = false;
    Ok(nav.Move(w, a) == NavState.Moving && nav.Move(w with
    {
        Now = w.Now + 90010
    }, a) == NavState.Halt, "map loading timeout");
    api.Ready = true;
    api.Fault = true;
    nav.Move(w, a);
    nav.Move(w with
    {
        Now = w.Now + 900
    }, a);
    Ok(nav.Move(w with
    {
        Now = w.Now + 1900
    }, a) == NavState.RetryOther, "unreachable mesh bounded retries");
    api.Fault = false;
    nav.Stop();
    nav.Move(w, a);
    token = api.Token;
    Ok(nav.Move(w with
    {
        Now = w.Now + 27000
    }, a) == NavState.Moving && token.IsCancellationRequested, "query timeout cancellation");
}
{
    var w = Base(50, 148);
    var r = New(w, Mode.Collect, 4, new()
    {
        Patrols = 1
    });
    w = w with
    {
        Position = Catalog.Entry(2).Sites[0].World
    };
    Ok(r.Decide(w).Verb == Verb.Wait, "empty site");
    r.Decide(w with
    {
        Now = w.Now + 21000
    });
    var result = r.Decide(w with
    {
        Now = w.Now + 21500
    });
    Ok(result.Verb == Verb.Stop && result.Status.Contains("仍缺"), "no false completion");
    w = Base(50, 147);
    r = New(w, Mode.Collect, 1UL << 38);
    Ok(r.Decide(w).Verb == Verb.Wait, "no special on map");
    r.Decide(w with
    {
        Now = w.Now + 9000
    });
    Ok(r.Decide(w with
    {
        Now = w.Now + 10000
    }).Verb == Verb.Stop, "no special stop");
    var w2 = Base(20, 148);
    var rr = New(w2, Mode.Level);
    Ok(rr.Decide(w2 with
    {
        Now = w2.Now + 950000
    }).Verb == Verb.Stop, "watchdog");
    rr.Resume(w2.Now + 950000);
    Ok(rr.Decide(w2 with
    {
        Now = w2.Now + 951000
    }).Verb != Verb.Stop, "resume clock");
    r = New(w2);
    Ok(r.Decide(w2 with
    {
        Loading = true
    }).Verb == Verb.Wait && r.Decide(w2 with
    {
        Loading = true,
        Now = w2.Now + 92000
    }).Verb == Verb.Stop, "loading timeout");
}
{
    var pay = Base(50) with
    {
        CanTrade = Catalog.All,
        Low = 300,
        High = 300,
        Position = Exchange.Position
    };
    var mask = Exchange.Eligible(pay, Catalog.All);
    Ok(BitOperations.PopCount(mask) == 9 && Exchange.Total(mask, 51734) == 70 && Exchange.Total(mask, 51735) == 220, "special-only budget");
    Ok(BitOperations.PopCount(Exchange.Eligible(pay, Catalog.All, true)) == 12, "optional hunts are separately authorized");
    Ok(Exchange.Eligible(pay with
    {
        CanTrade = 0
    }, Catalog.All) == 0, "quest gating");
    Ok(Exchange.Eligible(pay with
    {
        OwnedJars = mask
    }, Catalog.All) == 0, "never buy duplicates");
    Ok(!Exchange.Funded(pay with
    {
        Low = 69
    }, mask) && !Exchange.Funded(pay with
    {
        High = 219
    }, mask), "balance check");
    var b = Catalog.Entry(18);
    var price = new Offer(b.Jar, 1, b.Crystal, (uint)b.Cost, false);
    Ok(Exchange.Row(b, [price]) == 0 && Exchange.Row(b, [price, price]) < 0, "unique offer");
    foreach (var bad in new[] { price with { Item = 3 }, price with { Count = 2 }, price with { Currency = 1 }, price with { Amount = 0 }, price with { Extra = true } })
        Ok(Exchange.Row(b, [bad]) < 0, "reject incorrect offer");
    var p = new Purchase(b.Id, b.Jar, b.Crystal, b.Cost, 4, 130);
    Ok(p.CanConfirm(4, 1, 10, 10, price) && !p.CanConfirm(5, 1, 10, 10, price) && !p.CanConfirm(4, 2, 10, 10, price) &&
       !p.CanConfirm(4, 1, 10, 11, price) && !p.CanConfirm(4, 1, 0, 0, price), "confirm dialog identity");
    Ok(p.Received(110, 1) && !p.Received(110, 0) && !p.Received(130, 1) && !p.Received(110, 2), "receipt");
    var no = New(pay, Mode.Collect, b.Bit);
    Ok(no.Decide(pay).Verb == Verb.Stop, "normal start never exchanges");
    var runner = new Runner(Mode.Exchange, new(), pay, mask, _ => { }, mask);
    for (int n = 0; n < 9; n++)
    {
        var a = runner.Decide(pay);
        Ok(a.Verb == Verb.Exchange, "buy " + a);
        var beast = Catalog.Entry((int)a.Target);
        pay.OwnedJars |= beast.Bit;
        if (beast.Crystal == 51734)
            pay.Low -= beast.Cost;
        else
            pay.High -= beast.Cost;
        runner.Accepted(pay, a);
        pay = pay with
        {
            Now = pay.Now + 2200
        };
        var use = runner.Decide(pay);
        Ok(use.Verb == Verb.Item && use.Id == a.Id, "use receipt only");
        runner.Accepted(pay, use);
        pay.Known |= beast.Bit;
        pay.OwnedJars &= ~beast.Bit;
        pay = pay with
        {
            Now = pay.Now + 2500
        };
    }
    Ok(runner.Decide(pay).Verb == Verb.Stop && pay.Low == 230 && pay.High == 80, "exchange plan end");
}
{
    var w = Base(20, Catalog.Routes[20].First().Zone) with
    {
        Now = 800000
    };
    var r = New(w, Mode.Level, options: new()
    {
        Scout = true,
        Ride = false,
        Horn = false
    });
    var a = r.Decide(w with
    {
        Now = 850000
    });
    Ok(a.Verb == Verb.Teleport && a.Target != w.Zone, "adaptive FATE scouting");
    var limited = New(w, Mode.Level, options: new()
    {
        Scout = true,
        Ride = false,
        MaxTransfers = 3
    });
    Ok(limited.Decide(w with
    {
        Now = 850000
    }).Verb != Verb.Teleport, "keep travel in reserve");
}
// Priorities are tested separately from the native status/LoS checks.
{
    var enemy = MobAt(88888, 4, free: false);
    var w = Base(48) with
    {
        Combat = true, Pet = true, Combo = Skill.Smash,
        Enemies = [enemy], Gauge = new(140, 110, 0, true, Skill.BeastMode, Skill.HostileRelease, 1, 1)
    };
    var r = New(w, Mode.Level);
    var a = r.Decide(w);
    Ok(a.Id == Skill.Bite && a.Extras is { Length: > 1 }, "ordinary melee combo and supplements");
    Ok(Skill.Select(a, false, 0, _ => true) == Skill.Bite, "ready combo has priority");
    Ok(Skill.Select(a, false, 0, id => id != Skill.Bite) == Skill.Smash, "unavailable combo falls back");
    Ok(Skill.Select(a, true, 1.6f, _ => true) == Skill.Trick, "pet opens affinity");
    Ok(Skill.Select(a, true, 1.6f, id => id != Skill.Trick) == Skill.Avalanche, "pet cooling does not block player TP");
    Ok(Skill.Select(a, true, .3f, _ => true) == 0, "no late weave");
    Ok(Skill.Select(a, true, 1, _ => false) == 0, "no requests for unavailable skills");
    Ok(Skill.Select(a with { Id = Skill.Capture }, true, 2, _ => true) == 0, "capture excludes burst");
    Ok(Skill.Select(a with { Id = Skill.Capture }, false, 0, id => id != Skill.Capture) == 0, "no lethal fallback for mark");
    Ok(r.Decide(w with { Combo = Skill.Bite }).Id == Skill.Split, "client combo advances");
    Ok(New(w, Mode.Level, options: new() { SmartRotation = false }).Decide(w).Extras == null, "basic only switch");
    Ok(Skill.NextAxe(3, 0, 200) == 0 && Skill.NextAxe(50, 1, 99) == 0, "axes cost TP and require level");
    Ok(Skill.NextAxe(4, 0, 100) == Skill.Avalanche && Skill.NextAxe(4, 2, 100) == Skill.Avalanche, "level four");
    Ok(Skill.NextAxe(8, 2, 100) == Skill.Mistral && Skill.NextAxe(14, 3, 100) == Skill.Spin &&
        Skill.NextAxe(16, 4, 100) == Skill.Gale && Skill.NextAxe(16, 1, 100) == Skill.Avalanche, "clockwise axes");
    Ok(Skill.NextAxe(50, 5, 250) == Skill.Calamity && Skill.NextAxe(50, 6, 250) == Skill.Risen, "cap transformations");
    Ok(Skill.Button(Skill.Calamity) == Skill.Gale && Skill.Button(Skill.Risen) == Skill.Spin &&
        Skill.Button(Skill.HostileRelease) == Skill.Release && Skill.Button(Skill.SoulCrush) == Skill.BeastMode, "adjusted buttons");
    Ok(Skill.OnSelf(Skill.Borrow) && Skill.OnSelf(Skill.Release) && !Skill.OnSelf(Skill.Trick) &&
        !Skill.OnSelf(Skill.HostileRelease) && !Skill.OnSelf(Skill.SoulCrush), "native target mode");
    uint[] Choices(World state) => Skill.Supplements(state, enemy, true).ToArray();
    foreach (int n in Enumerable.Range(1, 50))
    {
        var choices = Choices(w with { Effective = n });
        Ok(choices.All(id => Skill.Book[id].Level <= n) && choices.Distinct().Count() == choices.Length,
            $"effective level controls all supplements {n}");
    }
    Ok(Choices(w with { Effective = 6 }).Contains(Skill.Parting) &&
        !Skill.Supplements(w with { Effective = 6 }, enemy, false).Contains(Skill.Parting), "explicit pet dismissal only");
    Ok(Choices(w with { Gauge = w.Gauge with { Affinity = 3 } })[0] == Skill.Spin, "follow pet with matching axe");
    Ok(Choices(w).Contains(Skill.Borrow) && Choices(w).Contains(Skill.HostileRelease), "attuned commands");
    Ok(!Choices(w with { Gauge = w.Gauge with { Attuned = false } }).Any(id => id is Skill.Borrow or Skill.HostileRelease),
        "no commands without attunement");
    var buffs = Choices(w with { Gauge = w.Gauge with { TP = 0, PetTP = 0, Borrowed = Skill.Beastskin } });
    Ok(buffs.Contains(Skill.Rally) && buffs.Contains(Skill.Cheer) && buffs.Contains(Skill.Beastskin) &&
        !buffs.Contains(Skill.Borrow), "hearts and borrowed action");
    Ok(!Choices(w with { Pet = false }).Any(id => id is Skill.Trick or Skill.Cheer or Skill.Borrow or Skill.HostileRelease),
        "absent pet");
    Ok(Choices(w with { Enemies = [enemy, MobAt(777, id: 40)] }).All(id => id is Skill.Avalanche or Skill.Borrow),
        "avoid splash on idle neighbor");
    Ok(!Choices(w with { Duty = true }).Any() && !Choices(w with { Mounted = true }).Any() &&
        !Choices(w with { Combat = false }).Any(), "no extra actions outside open combat");
    Ok(!Skill.Supplements(w, enemy with { Marked = true }, true).Any(), "marked target stays safe");
    Ok(!Choices(w with { Gauge = w.Gauge with { Borrowed = 44898 } }).Contains(44898u), "never borrowed dash");
    var b = Catalog.Entry(2);
    var neighbor = w with { Zone = b.Zone, Enemies = [enemy, enemy with { NameId = b.NameIds.First(), Id = 42 }] };
    var protect = New(neighbor, Mode.Together, b.Bit).Decide(neighbor);
    Ok(protect.Extras is { Length: > 0 } && !protect.Extras.Contains(Skill.Trick) &&
        !protect.Extras.Contains(Skill.HostileRelease), "protect adjacent wanted species even before marking");
    var hunted = w with { Zone = b.Zone, Enemies = [enemy with { NameId = b.NameIds.First() }] };
    var catchRun = New(hunted, Mode.Collect, b.Bit);
    var first = catchRun.Decide(hunted);
    Ok(first.Id == Skill.Capture && first.Extras == null, "no burst before capture even with full gauges");
    catchRun.Accepted(hunted, first);
    var weak = hunted with { Now = hunted.Now + 3000, Enemies = [hunted.Enemies[0] with { Hp = 4, Marked = true }] };
    var refresh = catchRun.Decide(weak);
    Ok(refresh.Id == Skill.Capture && refresh.Extras == null, "safe low mark");
    catchRun.Accepted(weak, refresh);
    var finish = catchRun.Decide(weak with { Now = weak.Now + 3000 });
    Ok(finish.Id == Skill.Bite && finish.Extras == null, "single-target finisher even if pet TP full");
}
// The same-level crab should get a real opener. At 40% suppress all
// supplements, at 20% mark, then require our own status before the finisher.
{
    var crab = Catalog.Entry(9);
    var mob = MobAt(crab.NameIds[0], 10, free: false);
    var w = Base(10, crab.Zone) with
    {
        Combat = true, Enemies = [mob], Combo = Skill.Smash,
        Gauge = new(150, 200, 0, false, 0, 0, 0, 0)
    };
    World At(uint hp, int ms, bool marked = false) => w with
    {
        Now = w.Now + ms, Enemies = [mob with { Hp = hp, Marked = marked }]
    };
    var r = New(w, Mode.Together, crab.Bit);
    var high = r.Decide(w);
    Ok(high.Id == Skill.Bite && high.Extras?.Contains(Skill.Avalanche) == true, "normal rotation on full HP crab");
    r.Accepted(w, high);
    Ok(r.Decide(At(41, 2500)).Extras?.Length > 0, "weave above 40%");
    foreach (uint hp in new uint[] { 40, 30, 21 })
    {
        var combo = r.Decide(At(hp, 3000 + (int)(40 - hp) * 100));
        Ok(combo.Id == Skill.Bite && combo.Extras == null && Skill.Select(combo, true, 2, _ => true) == 0,
            "only combo at " + hp);
    }
    var low = At(20, 5000);
    var mark = r.Decide(low);
    Ok(mark.Id == Skill.Capture && mark.Extras == null, "mark at 20%");
    r.Accepted(low, mark);
    Ok(r.Decide(At(1, 5600)).Verb == Verb.Wait, "sent does not imply own status");
    Ok(r.Decide(At(1, 6000, true) with { BookReady = false }).Verb == Verb.Wait, "missing book during combat");
    var finish = r.Decide(At(1, 6500, true));
    Ok(finish.Id == Skill.Bite && finish.Extras == null, "finish on own mark with no burst");
    Ok(r.Decide(At(1, 7700)).Id == Skill.Capture, "lost mark cannot enable lethal finisher");
    var retry = New(w, Mode.Collect, crab.Bit);
    for (int i = 0; i < 3; ++i)
    {
        var frame = At(1, i * 2600);
        var attempt = retry.Decide(frame);
        Ok(attempt.Id == Skill.Capture && attempt.Extras == null, "missing status retry " + i);
        retry.Accepted(frame, attempt);
        Ok(retry.Decide(At(1, i * 2600 + 500)).Verb == Verb.Wait, "allow status latency " + i);
    }
    Ok(retry.Decide(At(1, 7900)).Verb == Verb.Stop, "unconfirmed marks bounded without killing");
    Ok(New(w, Mode.Level).Decide(low).Id == Skill.Bite, "level only never marks missing entry");
    Ok(New(w, Mode.Together).Decide(low with { Known = w.Known | crab.Bit }).Extras?.Length > 0,
        "known entry retains ordinary rotation at low HP");
    Ok(New(w, Mode.Collect, crab.Bit, new() { CaptureHp = 25 }).Decide(At(25, 0)).Id == Skill.Capture,
        "custom capture threshold");
    Ok(New(w, Mode.Together, crab.Bit, new() { SmartRotation = false }).Decide(w).Extras == null,
        "smart rotation switch applies to captures");
    Ok(New(w, Mode.Collect, crab.Bit).Decide(w with { Level = 50, Effective = 10 }).Id == Skill.Bite,
        "effective level controls overkill protection");
    Ok(New(w, Mode.Collect, crab.Bit).Decide(w with { Level = 13, Effective = 13 }).Id == Skill.Bite,
        "three levels below starts normally");
    var fragile = w with { Level = 14, Effective = 14 };
    var cautious = New(fragile, Mode.Collect, crab.Bit);
    var first = cautious.Decide(fragile);
    Ok(first.Id == Skill.Capture, "four levels below gets one early mark");
    cautious.Accepted(fragile, first);
    var next = cautious.Decide(fragile with { Now = w.Now + 2500, Enemies = [mob with { Marked = true, Hp = 74 }] });
    Ok(next.Id == Skill.Bite && next.Extras == null, "no repeated high HP marks or burst after protection");
    var close = At(18, 0) with { Enemies = [mob with { Hp = 18, Reach = false }] };
    var brief = New(close, Mode.Collect, crab.Bit).Decide(close);
    Ok(brief.Id == Skill.Capture && brief.Extras == null && Skill.Select(brief, false, 0, id => id != Skill.Capture) == 0,
        "brief capture reach fluctuation cannot fall back to lethal attack");
}
// A bat can die to the first combo after an early full-health mark. Retain
// the exact death through the action lock, then protect only that species.
{
    var bat = Catalog.Entry(19);
    var mob = MobAt(bat.NameIds[0], 7);
    var w = Base(12, bat.Zone) with { Enemies = [mob] };
    var r = New(w, Mode.Collect, bat.Bit);
    var first = r.Decide(w);
    Ok(first.Id == Skill.Capture, "bat pre-marked at full HP");
    r.Accepted(w, first);
    var tagged = mob with { Marked = true, Free = false, Fighting = true, Aggro = true, Hp = 74 };
    var swing = w with { Now = w.Now + 2500, Combat = true, Enemies = [tagged], Combo = Skill.Bite };
    var hit = r.Decide(swing);
    Ok(hit.Id == Skill.Split, "ordinary combo after initial bat mark");
    r.Accepted(swing, hit);
    Ok(r.WatchedTarget == mob.Id, "observe exactly the pre-marked target");
    var died = w with { Now = swing.Now + 150, Enemies = [], DefeatedTarget = mob.Id };
    Ok(r.Decide(died).Verb == Verb.Wait, "corpse visible for one tick during action lock");
    var gone = w with { Now = swing.Now + 750, Enemies = [] };
    Ok(r.Decide(gone).Verb == Verb.Wait, "allow delayed bestiary update");
    var nextBat = mob with { Id = 500 };
    var next = w with { Now = gone.Now + 2800, Enemies = [nextBat] };
    var retry = r.Decide(next);
    Ok(r.CaptureOnly == bat.Bit && retry.Id == Skill.Capture, "pre-marked bat killed above threshold is remembered");
    r.Accepted(next, retry);
    var saved = r.CaptureOnly;
    int elapsed = 0;
    World BatAt(uint hp, int ms, bool marked = true) => next with
    {
        Now = next.Now + ms, Combat = true, Combo = Skill.Smash, Gauge = new(250, 250, 2, true, 0, 0, 0, 0),
        Enemies = [tagged with { Id = nextBat.Id, Hp = hp, Marked = marked }]
    };
    foreach (uint hp in new uint[] { 85, 64, 40, 25, 20, 9, 2, 1 })
    {
        var frame = BatAt(hp, elapsed += 2500);
        var pressure = r.Decide(frame);
        Ok(pressure.Id == Skill.Capture && pressure.Extras == null &&
            Skill.Select(pressure, false, 0, id => id != Skill.Capture) == 0, "only nonlethal hits at " + hp);
        r.Accepted(frame, pressure);
    }
    Ok(r.Decide(BatAt(1, elapsed + 500, false)).Verb == Verb.Wait, "no finisher without own mark at 1 HP");
    var ready = BatAt(1, elapsed + 2600);
    var finish = r.Decide(ready);
    Ok(finish.Id == Skill.Bite && finish.Extras == null, "single-target finisher at 1 HP after refresh");
    r.Accepted(ready, finish);
    Ok(r.WatchedTarget == 0, "intentional finisher is never a premature kill");
    var unlocked = next with { Now = ready.Now + 1000, Enemies = [], Known = w.Known | bat.Bit };
    Ok(r.Decide(unlocked).Verb == Verb.Stop && r.CaptureOnly == 0, "clear protection when the book confirms");
    var restart = new Runner(Mode.Together, new(), next, Catalog.All, _ => { }, captureOnly: saved);
    Ok(restart.Decide(BatAt(75, 500)).Id == Skill.Capture, "same character restart retains protection");
    var other = new Runner(Mode.Together, new(), next, Catalog.All, _ => { }, captureOnly: saved);
    var dodo = Catalog.Entry(6);
    Ok(other.Decide(BatAt(75, 500) with { Enemies = [tagged with { NameId = dodo.NameIds[0] }] }).Id == Skill.Bite,
        "other species unchanged");
    var leveling = new Runner(Mode.Level, new(), next, Catalog.All, _ => { }, captureOnly: saved);
    Ok(leveling.Decide(BatAt(80, 500)).Id == Skill.Bite, "leveling only ignores capture memory");
}
// No corpse snapshot. A recent XP gain or level-up after the mob disappears
// can corroborate a kill. Unrelated IDs and missing frames alone cannot.
{
    var b = Catalog.Entry(9);
    var mob = MobAt(b.NameIds[0], 10);
    var w = Base(10, b.Zone) with { Enemies = [mob] };
    var absent = w with { Now = w.Now + 750, Enemies = [] };
    ulong Learned(World after, uint action = Skill.Smash)
    {
        var r = New(w, Mode.Collect, b.Bit);
        r.Accepted(w, r.Decide(w) with { Id = action });
        r.Decide(after);
        r.Decide(after with { Now = after.Now + 2800, Enemies = [mob with { Id = 433 }] });
        return r.CaptureOnly;
    }
    Ok(Learned(absent with { Exp = 32 }) == b.Bit, "XP confirms a one-shot before first mark");
    Ok(Learned(absent with { Level = 11, Effective = 11 }, Skill.Bite) == b.Bit, "level-up confirms early kill");
    Ok(Learned(absent) == 0 && Learned(absent with { DefeatedTarget = mob.Id + 1 }) == 0, "not just disappearance");
    Ok(Learned(absent with { Known = w.Known | b.Bit, DefeatedTarget = mob.Id }) == 0, "successful catch needs no protection");
    Ok(Learned(absent with { Now = w.Now + 6000, Exp = 20 }) == 0, "stale XP is not evidence");
    Ok(Learned(absent with { DefeatedTarget = mob.Id }, Skill.Avalanche) == 0, "burst does not imply combo is lethal");
    var r = New(w, Mode.Collect, b.Bit);
    r.Accepted(w, r.Decide(w));
    r.Decide(absent with { Exp = 30 });
    var back = w with { Now = w.Now + 1300, Exp = 30, Combat = true,
        Enemies = [mob with { Aggro = true, Fighting = true, Free = false, Hp = 35 }] };
    Ok(r.Decide(back).Id == Skill.Smash && r.CaptureOnly == 0, "living target reappears after an unrelated reward");
    r.Decide(absent with { Exp = 30, Now = back.Now + 1000 });
    r.Decide(absent with { Exp = 30, Now = back.Now + 4000 });
    Ok(r.CaptureOnly == 0, "unrelated XP cannot be reused on later disappearance");
    var delayed = New(w, Mode.Collect, b.Bit);
    delayed.Accepted(w, delayed.Decide(w));
    delayed.Decide(absent with { Combat = true });
    delayed.Decide(absent with { Combat = true, Now = w.Now + 1500 });
    delayed.Decide(absent with { Exp = 32, Now = w.Now + 2000 });
    delayed.Decide(absent with { Exp = 32, Now = w.Now + 5000 });
    Ok(delayed.CaptureOnly == b.Bit, "wait for delayed combat flag and XP");
}
// Recalling the companion and applying a ranged mark can precede hate by
// several frames. Never send the return horn or lose the target in this gap.
{
    var w = Base(12) with { Pet = true, Enemies = [MobAt(37)] };
    var r = new Runner(Mode.Collect, new Options(), w, 4, _ => { }, captureOnly: 4);
    var recall = r.Decide(w);
    Ok(recall.Verb == Verb.Recall, "recall before continuous pressure");
    r.Accepted(w, recall);
    var alone = w with { Now = w.Now + 1200, Pet = false, ActiveHorn = 0 };
    r.Accepted(alone, r.Decide(alone));
    var marked = MobAt(37, free: false) with { Marked = true, Hp = 47, Aggro = false };
    var transient = alone with { Now = alone.Now + 690, Enemies = [marked] };
    Ok(r.Decide(transient).Verb == Verb.Wait, "no premature horn while hate is delayed");
    var fighting = transient with { Combat = true, Now = alone.Now + 2500, Enemies = [marked with { Aggro = true }] };
    Ok(r.Decide(fighting).Id == Skill.Capture, "return to nonlethal action after hate updates");
    var after = alone with { Now = fighting.Now + 5000, Known = 6, Enemies = [] };
    Ok(r.Decide(after).Verb == Verb.Summon && r.CaptureOnly == 0, "restore the companion after actual unlock");
}
// A proper low mark followed by a normal failed capture roll is not an overkill.
{
    var b = Catalog.Entry(9);
    var mob = MobAt(b.NameIds[0], 10, free: false) with { Hp = 15 };
    var w = Base(10, b.Zone) with { Combat = true, Enemies = [mob] };
    var r = New(w, Mode.Collect, b.Bit);
    r.Accepted(w, r.Decide(w));
    var tagged = w with { Now = w.Now + 2500, Enemies = [mob with { Marked = true }] };
    var finisher = r.Decide(tagged);
    Ok(finisher.Id == Skill.Smash, "ordinary finish after low mark");
    r.Accepted(tagged, finisher);
    var lost = tagged with { Now = tagged.Now + 500, Exp = 40, Combat = false, Enemies = [], DefeatedTarget = mob.Id };
    r.Decide(lost);
    r.Decide(lost with { Now = lost.Now + 3000 });
    Ok(r.CaptureOnly == 0, "normal capture roll failure keeps ordinary strategy");
}
// Small range/LoS fluctuations must not turn each GCD into several new paths.
{
    var enemy = MobAt(501, 9, free: false) with { Position = new(3.1f, 0, 0) };
    var w = Base(9) with { Combat = true, Enemies = [enemy] };
    var run = New(w, Mode.Level);
    var first = run.Decide(w);
    run.Accepted(w, first);
    World At(int ms, bool hit, float gcd = 0) => w with
    {
        Now = w.Now + ms, Combo = Skill.Smash, GcdRemaining = gcd,
        Enemies = [enemy with { Melee = hit }]
    };
    for (int i = 500; i <= 2000; i += 250)
    {
        var held = run.Decide(At(i, false, (2500 - i) / 1000f));
        Ok(held.Verb == Verb.Skill && held.Id == Skill.Bite && held.Target == enemy.Id, "keep combo during cooldown " + i);
    }
    Ok(run.Decide(At(2330, true)).Id == Skill.Bite, "strike as range returns");
    Ok(run.Decide(At(2450, false)).Verb == Verb.Skill && run.Decide(At(2710, true)).Id == Skill.Bite,
        "brief range miss does not interrupt");
    run.Decide(At(3000, false));
    Ok(run.Decide(At(3940, false)).Verb == Verb.Move, "persistent blocked view permits approach");
    Ok(run.Decide(At(4100, true)).Verb == Verb.Skill, "resume right away on contact");
    run.Decide(At(4300, false));
    Ok(run.Decide(At(5600, false)).Verb == Verb.Skill, "no second short query within cooldown");
    Ok(run.Decide(At(6500, false)).Verb == Verb.Move, "persistent miss retried after cooldown");
    run.Decide(At(6650, true));
    Ok(run.Decide(At(6800, false) with { Enemies = [enemy with { Melee = false, Position = new(14, 0, 0) }] }).Verb == Verb.Move,
        "real separation overrides close-range grace");
    Ok(run.Decide(At(7000, false) with { Enemies = [] }).Verb == Verb.Wait &&
        run.Decide(At(7300, true)).Id == Skill.Bite, "one missing snapshot retains combat target");
}
// A capture has its own reach, and a rejected mark must never enable a lethal fallback.
{
    var w = Base(10) with { Enemies = [MobAt(37)] };
    var run = New(w, Mode.Collect, 4);
    run.Accepted(w, run.Decide(w));
    var marked = MobAt(37, free: false) with { Marked = true, Hp = 55, Position = new(9, 0, 0), Melee = false };
    w = w with { Now = w.Now + 1300, Combat = true, Enemies = [marked with { Reach = false }] };
    Ok(run.Decide(w).Verb == Verb.Move, "one early mark then close for basic attacks");
    w = w with { Now = w.Now + 1400, Enemies = [marked with { Hp = 9, Reach = true }] };
    var refresh = run.Decide(w);
    Ok(refresh.Id == Skill.Capture, "low HP refresh");
    run.Accepted(w, refresh);
    Ok(run.Decide(w with { Now = w.Now + 500 }).Verb == Verb.Move, "approach distant marked enemy for finish");
}
// A successful automatic recall must be paired with the original species even
// on the last kill, while collecting only, or after a battlehorn slot edit.
foreach (byte slot in new byte[] { 1, 2, 3 })
{
    var w = Base(25) with { Pet = true, ActiveHorn = slot, HornPets = [1, 3, 4], Enemies = [MobAt(37)] };
    byte pet = w.HornPet(slot);
    var r = New(w, Mode.Collect, 4);
    var recall = r.Decide(w);
    Ok(recall.Verb == Verb.Recall && recall.Id == Skill.HornAction(slot), "remember active horn " + slot);
    r.Accepted(w, recall);
    w = w with { Now = w.Now + 1200, Pet = false, ActiveHorn = 0 };
    var mark = r.Decide(w);
    Ok(mark.Id == Skill.Capture, "no early summon during capture");
    r.Accepted(w, mark);
    var remaining = w with { Combat = true, Now = w.Now + 3000, Known = 6, Enemies = [MobAt(84, free: false)] };
    Ok(r.Decide(remaining).Id == Skill.Smash, "extra aggro before horn");
    var end = remaining with { Now = remaining.Now + 2400, Combat = false, Enemies = [] };
    var summon = r.Decide(end);
    Ok(summon.Verb == Verb.Summon && summon.Id == recall.Id && summon.Target == pet, "return before stop " + slot);
    r.Failed(end, summon, "cooldown");
    Ok(r.Decide(end with { Now = end.Now + 200 }).Verb == Verb.Wait, "no horn spam");
    var after = end with { Now = end.Now + 1000, HornPets = [4, 1, 3] };
    int newSlot = slot % 3 + 1;
    var moved = r.Decide(after);
    Ok(moved.Verb == Verb.Summon && moved.Id == Skill.HornAction(newSlot) && moved.Target == pet, "follow reassigned beast");
    r.Accepted(after, moved);
    Ok(r.Decide(after with { Now = after.Now + 1800, ActiveHorn = (byte)newSlot, Pet = true }).Verb == Verb.Stop,
        "confirmed pet and final entry finish the run");
}
{
    var w = Base(8) with { Pet = true, Enemies = [MobAt(37)] };
    var r = New(w, Mode.Collect, 4);
    r.Accepted(w, r.Decide(w));
    var bare = w with { Now = w.Now + 1500, Pet = false, ActiveHorn = 0 };
    r.Accepted(bare, r.Decide(bare));
    var after = bare with { Now = bare.Now + 2500, Enemies = [] };
    Ok(r.Decide(after).Verb == Verb.Wait, "respect delayed book update");
    after = after with { Now = after.Now + 3000, Enemies = [MobAt(37, id: 28)] };
    var horn = r.Decide(after);
    Ok(horn.Verb == Verb.Summon && horn.Id == Skill.Horn, "restore even on failed catch before next hunt");
    r.Accepted(after, horn);
    var restored = after with { Now = after.Now + 2000, Pet = true, ActiveHorn = 1 };
    Ok(r.Decide(restored).Verb == Verb.Wait, "avoid immediate same-tick recall after summon");
    Ok(r.Decide(restored with { Now = restored.Now + 1400 }).Verb == Verb.Recall, "next capture keeps protection");
    var rejected = New(w, Mode.Collect, 4);
    rejected.Failed(w, rejected.Decide(w), "unavailable");
    var finished = bare with { Known = 6, Enemies = [] };
    Ok(rejected.Decide(finished).Verb == Verb.Stop, "no unsolicited summon on failed recall");
    var manual = New(w, Mode.Collect, 4);
    manual.Accepted(w, manual.Decide(w));
    Ok(manual.Decide(finished with { Pet = true, ActiveHorn = 2, HornPets = [1, 3, 4] }).Verb == Verb.Stop,
        "leave manual companion in place");
    var removed = New(w, Mode.Collect, 4);
    removed.Accepted(w, removed.Decide(w));
    var empty = finished with { HornPets = [3, 0, 0] };
    Ok(removed.Decide(empty).Verb == Verb.Wait &&
        removed.Decide(empty with { Now = empty.Now + 1600 }).Verb == Verb.Stop, "never blow a repurposed horn");
    var retry = New(w, Mode.Collect, 4);
    retry.Accepted(w, retry.Decide(w));
    for (int n = 0; n < 3; ++n)
    {
        var frame = finished with { Now = finished.Now + n * 2000 };
        var order = retry.Decide(frame);
        Ok(order.Verb == Verb.Summon, "retry unconfirmed return " + n);
        retry.Accepted(frame, order);
    }
    Ok(retry.Decide(finished with { Now = finished.Now + 6000 }).Verb == Verb.Stop, "unconfirmed summon retries bounded");
    Ok(New(w, Mode.Collect, 4, new() { RecallPet = false }).Decide(w).Id == Skill.Capture,
        "respect disabled auto recall");
    Ok(New(w, Mode.Collect, 4).Decide(w with { ActiveHorn = 0 }).Verb != Verb.Recall,
        "avoid recalling unidentified companion");
}
// A horn cooldown interrupted by another fight cannot expire while we defend.
{
    var w = Base(8) with { Pet = true, Enemies = [MobAt(37)] };
    var output = new List<string>();
    var run = new Runner(Mode.Together, new Options(), w, 4, output.Add);
    var recall = run.Decide(w);
    run.Accepted(w, recall);
    var marked = w with { Pet = false, ActiveHorn = 0, Now = w.Now + 1400 };
    run.Accepted(marked, run.Decide(marked));
    var finished = marked with { Known = 6, Enemies = [], Now = w.Now + 5000 };
    var summon = run.Decide(finished);
    Ok(summon.Verb == Verb.Summon, "combined mode restores before next route");
    run.Failed(finished, summon, "cooldown");
    var aggro = finished with { Now = finished.Now + 1600, Combat = true, Enemies = [MobAt(321, free: false)] };
    Ok(run.Decide(aggro).Verb == Verb.Skill, "defend instead of retrying horn");
    var safe = finished with { Now = finished.Now + 15500 };
    var again = run.Decide(safe);
    Ok(again.Verb == Verb.Summon && again.Id == Skill.Horn, "post-combat restoration time window");
    run.Accepted(safe, again);
    Ok(!output.Any(t => t.Contains("已确认 库西")), "no premature pet confirmation");
    run.Decide(safe with { Now = safe.Now + 1900, Pet = true, ActiveHorn = 1 });
    Ok(output.Any(t => t.Contains("已确认 库西")), "observe actual pet before logging success");
}
// Reproduce vnavmesh RetryOnStuck, delayed replies, circling and left/right recovery.
{
    var w = Base();
    var a = new Order(Verb.Move, "test", Point: new(0, 0, 25), Key: "m11", Target: 11);
    var api = new PathStub();
    int jumps = 0;
    var nav = new Navigator(api, _ => { ++jumps; return true; });
    NavState Tick(int dt) => nav.Move(w with { Now = w.Now + dt }, a);
    void Follow(int dt)
    {
        api.PendingPath.SetResult([api.Goal]);
        Ok(Tick(dt) == NavState.Moving && api.Running, "route accepted " + dt);
    }
    Tick(0);
    Follow(100);
    api.Running = false;
    api.Pending = true;
    Ok(Tick(600) == NavState.Moving && api.Stops == 0, "own automatic retry is not a conflict");
    api.Pending = false;
    api.Running = true;
    Ok(Tick(820) == NavState.Moving && api.Stops == 0, "same endpoint retained");
    Tick(3000);
    Ok(jumps == 1 && api.Running, "one jump while following own path");
    Tick(4700);
    Ok(jumps == 1 && api.Stops == 1 && api.Goal.X < -2 && api.Goal.Z < 0, "left detour after failed jump");
    Follow(4800);
    var offset = api.Goal;
    w = w with { Position = offset };
    Tick(5350);
    Ok(api.Stops == 2 && api.Goal == a.Point, "return to original target after detour");
    Follow(5450);
    Tick(8400);
    Ok(api.Goal.X > offset.X + 2 && api.Stops == 3 && jumps == 1, "opposite detour");
    Follow(8500);
    Ok(Tick(11400) == NavState.RetryOther && !api.Running && api.Stops == 4, "bounded escape attempts");
    w = Base();
    Tick(12000);
    Follow(12100);
    api.Pending = true;
    api.Running = false;
    Tick(12600);
    nav.Stop();
    Ok(nav.Settling, "stop while simple move recomputes");
    api.Pending = false;
    api.Running = true;
    nav.PollStop(w.Now + 12800, w.Zone);
    Ok(!nav.Settling && !api.Running && api.Stops == 5, "late vnav retry stopped after user stop");
    Tick(13000);
    Follow(13100);
    api.Pending = true;
    api.Running = false;
    nav.Stop();
    api.Pending = false;
    api.End = new(35, 0, 90);
    api.Running = true;
    nav.PollStop(w.Now + 13300, w.Zone);
    Ok(api.Running && api.Stops == 5, "other destination survives late-stop guard");
    api.Running = false;
    Tick(14000);
    Follow(14100);
    api.Running = false;
    api.Pending = true;
    nav.Stop();
    api.Pending = false;
    api.Running = true;
    nav.PollStop(w.Now + 14200, w.Zone + 1);
    Ok(api.Running && !nav.Settling, "never cancel transfer destination");
    api.Running = false;
    w = w with { Combat = true };
    Tick(15000);
    Follow(15100);
    for (int n = 1; n <= 9; ++n)
    {
        w = w with { Position = new(n % 2 == 0 ? -2 : 2, 0, 0) };
        Tick(15100 + n * 1000);
    }
    Ok(!api.Running && jumps == 1 && api.Goal != a.Point, "oscillation despite motion, no combat jumping");
    var pending = api.Token;
    nav.Stop();
    Ok(pending.IsCancellationRequested, "stop during escape cancels token");
    w = Base() with { Mounted = true };
    Tick(26000);
    Follow(26100);
    Tick(29200);
    Ok(jumps == 1 && !api.Running && api.Goal != a.Point, "mounted detour without takeoff");
    api.PendingPath.SetResult([new(0, 40, 0), api.Goal]);
    Tick(29400);
    Ok(!api.Running && api.Goal.X > 2, "reject vertical cliff and try opposite side");
    nav.Stop();
    w = Base();
    Tick(31000);
    var moving = api.Token;
    var update = a with { Point = new(0, 0, 44) };
    nav.Move(w with { Now = w.Now + 33200 }, update);
    Ok(!moving.IsCancellationRequested && api.Goal == a.Point, "moving target leaves pending approach intact");
    api.PendingPath.SetResult([a.Point]);
    nav.Move(w with { Now = w.Now + 33400 }, update);
    int queries = api.Queries;
    for (int n = 1; n <= 12; ++n)
        nav.Move(w with { Now = w.Now + 33400 + n * 1000, Position = new(0, 0, 1.8f * n) },
            update with { Point = new(n % 2 == 0 ? 10 : -10, 0, 44) });
    Ok(api.Queries == queries && api.Running && jumps == 1, "keep healthy path despite large target oscillation");
    api.Running = false;
    nav.Move(w with { Now = w.Now + 46200, Position = a.Point }, update);
    Ok(api.Queries == queries + 1 && api.Goal == update.Point && jumps == 1, "follow latest target only at previous endpoint");
    nav.Stop();
    var max = Base(50);
    var merchant = New(max, Mode.Exchange);
    merchant.Failed(max, new(Verb.Move, "vendor", Key: "merchant"), "blocked");
    Ok(merchant.Decide(max).Verb == Verb.Stop, "failed level 50 vendor path does not select a leveling camp");
    var r = New(w, Mode.Level);
    for (int n = 0; n < 3; ++n)
        r.Failed(w, a, "blocked");
    Ok(r.Decide(w).Verb == Verb.Stop, "repeated failures at same obstacle stop");
}
// Short pursuit from the foot of a bridge. The mob wanders between 30 and 45
// units away. The pathfinder also retries every half-second once wedged.
{
    var e = new Event(123, "Bridge", 8, 12, 210, 10, new(33, 15, 0), 48, false, true);
    var w = Base(8, 134) with { Inside = e.Id, Events = [e], Pet = true };
    var enemy = MobAt(1010, 8, fate: e.Id) with { Melee = false, Reach = false, Position = e.Position };
    var r = New(w, Mode.Level, options: new() { Ride = true, Fly = true, Horn = false });
    var api = new PathStub();
    int foot = 0, rides = 0, air = 0;
    var nav = new Navigator(api, frame => { if (frame.Mounted) ++air; else ++foot; return true; },
        mount: _ => { ++rides; return true; });
    Order Step(int ms, float x)
    {
        var frame = w with { Now = 100000 + ms, Enemies = [enemy with { Position = new(x, 15, 0) }] };
        var order = r.Decide(frame);
        if (order.Verb == Verb.Wait)
            Ok(nav.WaitingForMount(frame), "cast does not reset escape");
        else
            Ok(order.Verb == Verb.Move && nav.Move(frame, order) == NavState.Moving, "stable pursuit " + ms);
        return order;
    }
    Step(0, 33);
    api.PendingPath.SetResult([api.Goal]);
    Step(160, 33);
    for (int n = 1; n <= 6; ++n)
    {
        api.Running = false;
        api.Pending = true;
        Step(n * 500, 44);
        api.Running = true;
        api.Pending = false;
        Step(n * 500 + 160, n % 2 == 0 ? 44 : 31);
    }
    Ok(api.Queries == 1 && foot == 1 && air == 0 && rides == 0 && api.Running, "stale retries still allow foot jump");
    Step(4800, 31);
    Ok(!api.Running && rides == 0 && api.Stops == 1, "stop to mount only when jump failed");
    Step(5150, 31);
    Step(5700, 36);
    Ok(rides == 1, "single mount request under 42 units");
    w = w with { Casting = true };
    Step(6300, 39);
    w = w with { Casting = false, Busy = true };
    Step(6690, 37);
    w = w with { Busy = false, Mounted = true };
    Step(6950, 34);
    Step(7120, 34);
    Step(7290, 33);
    Ok(air == 2 && api.Queries == 1 && !api.Running, "press twice without submitting a premature flight route");
    w = w with { Flying = true, Position = new(0, 4, 0) };
    var goal = Step(7450, 32);
    Ok(api.AirRoute && api.Queries == 2 && api.Goal.X == goal.Point.X && api.Goal.Y > 15,
        "confirmed short-range takeoff replans once using latest position");
    api.PendingPath.SetResult([api.Goal]);
    Step(7620, 32);
    w = w with { Position = new(8, 10, 0) };
    Step(9460, 42);
    Ok(api.Running && api.Queries == 2 && rides == 1 && air == 2, "no replan once airborne and moving");
    nav.Stop();
}
// If the jump worked there must be no mount, sidestep or repath. Normal path
// completion needs a grace interval, not an immediate detour.
{
    var w = Base();
    var a = new Order(Verb.Move, "walk", Point: new(25, 0, 0), Key: "x", RescueMount: true, RescueFly: true);
    var api = new PathStub();
    int jumps = 0, mounts = 0;
    var nav = new Navigator(api, _ => { ++jumps; return true; }, mount: _ => { ++mounts; return true; });
    void Tick(int t, float x) => nav.Move(w with { Now = w.Now + t, Position = new(x, 0, 0) }, a);
    Tick(0, 0);
    api.PendingPath.SetResult([api.Goal]);
    Tick(100, 0);
    Tick(2700, .1f);
    Ok(jumps == 0 && mounts == 0, "no premature jump on short stall");
    Tick(3100, .1f);
    Tick(3700, 2);
    Tick(5000, 5);
    Tick(7250, 18);
    api.Running = false;
    Tick(9010, 25);
    Tick(9320, 25);
    Ok(jumps == 1 && mounts == 0 && api.Queries == 1 && api.Stops == 0, "resume same route and allow normal arrival");
    nav.Stop();
}
// Normal long journeys must keep the flight intent if the enemy walks inside
// the old threshold during the mount cast. Even downhill, take off first.
{
    var b = Catalog.Book.First(b => b.Id == 2);
    var mob = MobAt(b.NameIds.First(), b.Level) with { Position = new(50, -7, 0), Reach = false, Melee = false };
    var w = Base(b.Level, b.Zone) with { Enemies = [mob] };
    var r = New(w, Mode.Collect, b.Bit, new() { Ride = true, Fly = true });
    var ride = r.Decide(w);
    Ok(ride.Verb == Verb.Mount, "mount for ordinary long journey");
    r.Accepted(w, ride);
    w = w with { Mounted = true, Now = w.Now + 2700, Enemies = [mob with { Position = new(35, -7, 0) }] };
    var a = r.Decide(w);
    Ok(a.Verb == Verb.Move && a.Fly, "preserve flight after mounting");
    int jumps = 0;
    var api = new PathStub();
    var nav = new Navigator(api, _ => { ++jumps; return true; });
    nav.Move(w, a);
    nav.Move(w with { Now = w.Now + 180 }, a);
    Ok(jumps == 1 && api.Queries == 0, "takeoff before path, even downhill");
    nav.Move(w with { Now = w.Now + 350, Flying = true }, a);
    Ok(jumps == 1 && api.AirRoute && api.Queries == 1, "automatic takeoff needs no second jump");
    nav.Stop();
    var cliff = w with { Enemies = [mob with { Position = new(1, 14, 0) }] };
    Ok(r.Decide(cliff).Verb == Verb.Move, "do not dismount far below enemy at same XZ");
}
foreach (bool canFly in new[] { false, true })
{
    var w = Base() with { Mounted = true, CanFly = canFly };
    var a = new Order(Verb.Move, "short", Point: new(15, 0, 0), Key: "same", RescueFly: true);
    int jumps = 0;
    var api = new PathStub();
    var nav = new Navigator(api, _ => { ++jumps; return true; });
    void Tick(int ms) => nav.Move(w with { Now = w.Now + ms }, a);
    Tick(0);
    api.PendingPath.SetResult([api.Goal]);
    Tick(100);
    Tick(2100);
    Ok(api.Running && jumps == 0, "no spontaneous short route launch " + canFly);
    Tick(3000);
    if (!canFly)
        Ok(jumps == 1 && api.Running && api.Queries == 1, "ground mount jumps with forward movement");
    for (int ms = 3200; ms <= 5650; ms += 200)
        Tick(ms);
    Ok(jumps == (canFly ? 3 : 1) && api.Queries == 2 && !api.AirRoute, "bounded jump and ground fallback " + canFly);
    nav.Stop();
    Tick(6000);
    api.PendingPath.SetResult([api.Goal]);
    Tick(6200);
    Tick(9300);
    nav.Stop();
    Ok(!nav.WaitingForMount(w with { Busy = true, Now = w.Now + 9400 }) && !api.Running, "manual stop ends pending takeoff");
}
{
    var w = Base() with { CanFly = false };
    var a = new Order(Verb.Move, "ground", Point: new(20, 0, 0), Key: "ground", RescueFly: true, RescueMount: true);
    int mounts = 0, jumps = 0;
    var api = new PathStub();
    var nav = new Navigator(api, frame =>
    {
        if (frame.Mounted) Ok(api.Running, "new ground mount moves while jumping");
        ++jumps;
        return true;
    }, mount: _ => { ++mounts; return true; });
    void Tick(int ms) => nav.Move(w with { Now = w.Now + ms }, a);
    Tick(0);
    api.PendingPath.SetResult([api.Goal]);
    Tick(100);
    Tick(3000);
    Tick(4700);
    Tick(5000);
    w = w with { Mounted = true };
    Tick(7000);
    Tick(7800);
    api.PendingPath.SetResult([api.Goal]);
    Tick(8000);
    Ok(jumps == 2 && mounts == 1 && api.Running && !api.AirRoute, "mounted fallback in no-fly area");
    nav.Stop();
}
// Flying through the edge of a FATE over a ravine is not arrival.
{
    var e = new Event(123, "Bridge", 8, 12, 200, 10, new(0, 12, 0), 45, false, true);
    var rim = Base(8, 134) with { Position = new(34, 27, 0), Mounted = true, Flying = true,
        Events = [e], Inside = e.Id, AirGround = null };
    var r = New(rim, Mode.Level);
    var approach = r.Decide(rim);
    Ok(approach.Verb == Verb.Move && approach.Fly && approach.Point == e.Position, "FATE rim: continue toward center");
    var w = rim with { Position = new(5, 19, 0), Now = rim.Now + 3000 };
    var a = r.Decide(w);
    Ok(a.Verb == Verb.Land && a.Point == e.Position && a.Key == approach.Key, "FATE landing anchored to encounter");
    var api = new PathStub();
    var nav = new Navigator(api);
    int sent = 0;
    var land = new Landing(w, a, nav, api, _ => { ++sent; return true; }, _ => { });
    World At(int dt) => w with { Now = w.Now + dt };
    // Bridge center has riverbed below; one side has a narrow ledge.
    api.Surface = p => new Vector3(p.X, p.X < 1.5f || p.X >= 4.9f ? 1 : 12, p.Z);
    Ok(land.Tick(w) == NavState.Moving && sent == 0, "brake before checking ground");
    Ok(land.Tick(At(400)) == NavState.Moving && sent == 0 && api.AirRoute &&
        api.Goal.Y == 13.2f && api.Goal.Z > 2 && api.Goal.X < 4, "skip lower floor and cliff, choose supported surface");
    api.PendingPath.SetResult([api.Goal]);
    land.Tick(At(600));
    Ok(api.Running && sent == 0, "follow validated landing path");
    land.Tick(At(800) with { Position = api.Goal + Vector3.UnitY * 8 });
    Ok(api.Running && sent == 0, "XZ alone is insufficient to dismount");
    var first = api.Goal;
    w = w with { Position = first };
    land.Tick(At(1200));
    Ok(!api.Running && sent == 0, "stop before dismount");
    land.Tick(At(1600));
    Ok(sent == 0 && Site.Distance(first, api.Goal) > 2.5f, "no client approval => new spot");
    api.PendingPath.SetResult([api.Goal]);
    land.Tick(At(1800));
    w = w with { Position = api.Goal, AirGround = api.Goal - Vector3.UnitY * 1.2f };
    land.Tick(At(2200));
    land.Tick(At(2600));
    land.Tick(At(2850));
    Ok(sent == 1 && !api.Running, "one request on approved ground, then wait for state");
    var outside = At(2950) with { Position = new(10, 13, 0) };
    Ok(land.Applies(outside, r.Decide(outside)), "landing persists beyond initial arrival radius");
    Ok(land.Applies(At(3000) with { Busy = true }, Order.Wait("mount transition")), "preserve across busy");
    Ok(!land.Applies(At(3100) with { Zone = 135 }, a) && !land.Applies(At(3100), a with { Key = "other" }), "discard stale landing");
    var grounded = At(3400) with { Flying = false, AirGround = null };
    land.Tick(grounded);
    Ok(sent == 2 && !api.Running, "on ground still mounted, complete dismount");
    var foot = grounded with { Mounted = false, Enemies = [MobAt(202, 8, fate: e.Id) with { Position = grounded.Position }] };
    Ok(!land.Applies(foot, a) && r.Decide(foot).Verb == Verb.Skill, "continue combat after landing");
    api.Fault = true;
    var blocked = new Landing(w, a, nav, api, _ => throw new Exception("wrong layer"), _ => { });
    w = w with { Position = new(0, 2, 0), AirGround = new(0, 1, 0) };
    blocked.Tick(w);
    Ok(blocked.Tick(At(450)) == NavState.RetryOther, "cannot land under bridge, skip FATE");
    r.Failed(w, a with { Verb = Verb.Move }, blocked.Detail);
    var after = r.Decide(At(750));
    Ok(after.Verb != Verb.Stop && after.Key != a.Key, "FATE excluded, leveling continues");
}
// Acknowledged and rejected requests both require a bounded fallback.
foreach (bool accepted in new[] { false, true })
{
    var w = Base(8) with { Mounted = true, Flying = true, Position = new(1, 2, 0), AirGround = new(1, 1, 0) };
    var a = new Order(Verb.Land, "land", Point: new(6, 1, 0), Key: "camp");
    var api = new PathStub();
    var nav = new Navigator(api);
    int requests = 0;
    var land = new Landing(w, a, nav, api, _ => { ++requests; return accepted; }, _ => { });
    NavState Tick(int dt) => land.Tick(w with { Now = w.Now + dt });
    Tick(0);
    Tick(450);
    Tick(1700);
    Tick(3000);
    Ok(requests == 2 && api.AirRoute && api.Goal.X == 6, "stale request reroute " + accepted);
    var token = api.Token;
    api.PendingPath.SetResult([api.Goal + Vector3.UnitY * 13]);
    Tick(3300);
    Ok(!api.Running, "reject high endpoint " + accepted);
    Tick(3500);
    Tick(3950);
    Ok(api.Goal.X != 6 && api.Token != token && requests == 2, "failed path switches without retrying original " + accepted);
    w = w with { AirGround = null };
    var active = api.Token;
    nav.Stop();
    api.PendingPath.SetResult([api.Goal]);
    Ok(active.IsCancellationRequested && !api.Running, "manual stop cancels landing path " + accepted);
    var noMove = new Landing(w, a, nav, api, _ => false, _ => { }, false);
    noMove.Tick(w);
    Ok(noMove.Tick(w with { Now = w.Now + 400 }) == NavState.Halt && api.Token == active, "jar mode never auto-flies");
    api.Running = true;
    api.End = new(0, 3, 20);
    Ok(Tick(4450) == NavState.Halt && api.Running, "yield to foreign path during landing");
}
{
    var w = Base(8) with { Mounted = true, Flying = true, Position = new(0, 16, 0) };
    var a = new Order(Verb.Land, "land", Point: new(0, 1, 0), Key: "e42");
    var api = new PathStub();
    var nav = new Navigator(api);
    var land = new Landing(w, a, nav, api, _ => throw new Exception("not landable"), _ => { });
    Ok(new Landing(w, a, nav, api, _ => false, _ => { }).Tick(w with { AirProbeMissing = true }) == NavState.Halt,
        "missing capability does not exhaust targets");
    var spots = new HashSet<Vector3>();
    var state = NavState.Moving;
    for (int dt = 0; dt < 25000 && state == NavState.Moving; dt += 200)
    {
        state = land.Tick(w with { Now = w.Now + dt });
        if (api.AirRoute && api.PendingPath.TrySetResult([api.Goal]))
            spots.Add(api.Goal);
        if (api.Running)
            w = w with { Position = api.Goal };
    }
    Ok(state == NavState.RetryOther && spots.Count == 5 && !api.Running, "bounded distinct attempts, no blind action");
}
{
    var w = Base() with { Mounted = true, Flying = true, Position = new(0, 2, 0), AirGround = new(0, 1, 0) };
    var api = new PathStub();
    var nav = new Navigator(api);
    var land = new Landing(w, new(Verb.Land, "travel", Point: w.Position, Project: true), nav, api, _ => true, _ => { });
    land.Tick(w);
    land.Tick(w with { Now = w.Now + 500 });
    land.Tick(w with { Now = w.Now + 3000 });
    Ok(api.AirRoute && Site.Distance(w.Position, api.Goal) > 2, "do not choose same XZ and height after acknowledged dismount fails");
    var token = api.Token;
    Ok(land.Tick(w with { Now = w.Now + 27000 }) == NavState.Halt && token.IsCancellationRequested,
        "unanchored transfer timeout cannot advance a camp");
}
{
    var b = Catalog.Book.First(x => x.Id == 2);
    var w = Base(b.Level, b.Zone) with { Mounted = true, Flying = true, Position = new(0, 10, 0),
        Enemies = [MobAt(b.NameIds.First(), b.Level)] };
    var r = New(w, Mode.Collect, b.Bit);
    var a = r.Decide(w);
    Ok(a.Verb == Verb.Land && a.Target == w.Enemies[0].Id && a.Point == w.Enemies[0].Position, "landing preserves capture target");
    var api = new PathStub { Surface = p => p + Vector3.UnitX * 5 };
    var nav = new Navigator(api);
    var land = new Landing(w, a, nav, api, _ => false, _ => { });
    land.Tick(w);
    Ok(land.Tick(w with { Now = w.Now + 400 }) == NavState.RetryOther && !api.AirRoute, "reject remote cliff snap");
    r.Failed(w, a with { Verb = Verb.Move }, land.Detail);
    Ok(r.Decide(w with { Now = w.Now + 600 }).Target != a.Target, "unlandable capture temporarily skipped");
    w = w with { Flying = false };
    int sent = 0;
    var ground = new Landing(w, a, nav, api, _ => { ++sent; return true; }, _ => { });
    ground.Tick(w);
    Ok(sent == 1 && !api.AirRoute, "ordinary ground dismount needs no air probe");
}
// Simulated run with fresh state on every observation. The harness supplies
// a level on each grind kill, each actual territory change, the nine special
// jars and the server's independent bestiary bit after a marked kill.
{
    var w = Base();
    w.OwnedJars = Catalog.Book.Where(b => b.Id != 1 && b.Sites.Length == 0).Aggregate(0UL, (s, b) => s | b.Bit);
    var log = new List<string>();
    var run = new Runner(Mode.Together, new()
    {
        UseJars = true,
        Ride = true,
        Gear = true,
        Horn = true
    }, w, Catalog.All, log.Add);
    int kills = 0, marks = 0, items = 0, steps = 0;
    var seenLevels = new HashSet<int>();
    string final = "";
    while (++steps < 2200)
    {
        seenLevels.Add(w.Level);
        var a = run.Decide(w);
        if (a.Verb == Verb.Stop)
        {
            final = a.Status;
            break;
        }
        if (a.Verb is not (Verb.Move or Verb.Wait))
            run.Accepted(w, a);
        w = w with
        {
            Now = w.Now + 3000
        };
        switch (a.Verb)
        {
            case Verb.Item:
                ++items;
                w.Known |= 1UL << (int)a.Target;
                break;
            case Verb.Land:
                w.Mounted = false;
                w.Flying = false;
                break;
            case Verb.Mount:
                w.Mounted = true;
                break;
            case Verb.Summon:
                w.Pet = true;
                break;
            case Verb.Recall:
                w.Pet = false;
                break;
            case Verb.Teleport:
                w = w with
                {
                    Zone = (uint)a.Target,
                    Position = Vector3.Zero,
                    Enemies = [],
                    Mounted = false,
                    Flying = false
                };
                break;
            case Verb.Move:
                w = w with
                {
                    Position = a.Point
                };
                if (a.Key.StartsWith('b'))
                {
                    var b = Catalog.Entry(run.Focus);
                    w.Enemies = [MobAt(b.NameIds[0], b.Level, (ulong)steps + 100) with { Position = a.Point }];
                }
                else if (a.Key.StartsWith('c'))
                    w.Enemies = [MobAt(999999, w.Level, (ulong)steps + 100) with { Position = a.Point }];
                break;
            case Verb.Skill:
                var enemy = w.Enemies.Single(m => m.Id == a.Target);
                if (a.Id == Skill.Capture)
                {
                    ++marks;
                    w = w with
                    {
                        Combat = true,
                        Enemies = [enemy with { Marked = true, Free = false, Aggro = true, Fighting = true, Hp = 5 }]
                    };
                }
                else if (Catalog.Wild.ContainsKey((w.Zone, enemy.NameId)) && enemy.Hp > 20)
                {
                    // Two ordinary hits take a fresh target through both damage phases.
                    w = w with
                    {
                        Combat = true,
                        Enemies = [enemy with { Free = false, Aggro = true, Fighting = true, Hp = enemy.Hp > 40 ? 38u : 15u }]
                    };
                }
                else
                {
                    if (enemy.Marked)
                        w.Known |= Catalog.Wild[(w.Zone, enemy.NameId)].Bit;
                    else
                    {
                        Ok(w.Level < 50, "no grinding after cap");
                        w = w with
                        {
                            Level = w.Level + 1,
                            Effective = w.Effective + 1
                        };
                    }
                    ++kills;
                    w = w with
                    {
                        Combat = false,
                        Enemies = []
                    };
                }
                break;
        }
    }
    Console.WriteLine($"Simulation: {steps} ticks, {kills} kills, {marks} marks, {items} items, {run.Transfers} transfers. {final}");
    if (w.Level != 50 || w.Count != 50)
        Console.WriteLine(string.Join("\n", log.TakeLast(18)));
    Ok(seenLevels.Count == 50 && w.Level == 50 && w.Count == 50 && run.Added == 49 && items == 9 && final.Contains("50/50"), "full run");
}
Console.WriteLine($"All {checks} checks passed.");

sealed class PathStub : IPathApi
{
    public bool Ready { get; set; } = true;
    public bool Allowed => true;
    public bool Running
    {
        get; set;
    }
    public bool Pending { get; set; }
    public IReadOnlyList<Vector3> Waypoints => End is { } tip ? [tip] : [];
    public Vector3 Goal;
    public bool Fault;
    public int Stops, Queries;
    public Vector3? End
    {
        get; set;
    }
    public CancellationToken Token;
    public TaskCompletionSource<List<Vector3>> PendingPath = new();
    public bool AirRoute;
    public Func<Vector3, Vector3?> Surface = p => new(p.X, 1, p.Z);
    public Vector3? Floor(Vector3 p, float r) => Fault ? null : Surface(p);
    public Vector3? Near(Vector3 p, float r, float h) => Fault ? null : p;
    public Task<List<Vector3>> Find(Vector3 a, Vector3 b, bool fly, CancellationToken token)
    {
        ++Queries;
        AirRoute = fly;
        Token = token;
        Goal = b;
        PendingPath = new();
        return PendingPath.Task;
    }
    public void Follow(List<Vector3> path, bool fly)
    {
        Running = true;
        End = path[^1];
    }
    public void Stop()
    {
        Running = false;
        ++Stops;
    }
}
