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
    var mark = r.Decide(w);
    Ok(mark.Verb == Verb.Skill && mark.Id == Skill.Capture, "mark " + b.Title + mark.Status);
    r.Accepted(w, mark);
    var low = w.Enemies[0] with
    {
        Hp = 7,
        Free = false,
        Fighting = true,
        Aggro = true,
        Marked = true
    };
    w = w with
    {
        Now = w.Now + 3000,
        Combat = true,
        Enemies = [low]
    };
    var refresh = r.Decide(w);
    Ok(refresh.Id == Skill.Capture, "low mark " + b.Id);
    r.Accepted(w, refresh);
    w = w with
    {
        Now = w.Now + 3000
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
    Ok(r.Decide(w).Target == 15 && r.Added == 0, "retry unconfirmed target");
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
    public bool Pending => false;
    public bool Fault;
    public int Stops;
    public Vector3? End
    {
        get; set;
    }
    public CancellationToken Token;
    public TaskCompletionSource<List<Vector3>> PendingPath = new();
    public Vector3? Floor(Vector3 p, float r) => Fault ? null : new(p.X, 1, p.Z);
    public Vector3? Near(Vector3 p, float r, float h) => Fault ? null : p;
    public Task<List<Vector3>> Find(Vector3 a, Vector3 b, bool fly, CancellationToken token)
    {
        Token = token;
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
