using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;

namespace ClaudeBridge
{
    /// <summary>
    /// The world outside the map: factions, world objects and their buttons (settle, abandon, attack, form caravan...),
    /// caravans (list, form, move/enter/attack/trade), trading (visitors, orbital ships, settlements), comms console,
    /// quests (accept, decline, rewards) and transport pod loading.
    /// </summary>
    public static partial class Tools
    {
        static IEnumerable<Tool> WorldTools()
        {
            yield return new Tool
            {
                Name = "list_factions",
                Description = "Known factions: name, kind, goodwill and relation (hostile/neutral/ally), leader, and whether they are hidden.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    Util.Map();
                    return Find.FactionManager.AllFactionsVisible.Where(f => !f.IsPlayer).Select(f => new Dictionary<string, object>
                    {
                        { "name", f.Name }, { "kind", f.def.defName }, { "goodwill", f.PlayerGoodwill }, { "relation", f.PlayerRelationKind.ToString() },
                        { "leader", f.leader?.LabelShort }
                    }).ToList();
                }
            };

            yield return new Tool
            {
                Name = "list_world_objects",
                Description = "World map objects: settlements, caravans, quest sites, other map parents. id, kind, label, faction, tile, distance in tiles " +
                              "from the current map, and inspect text. kind filters (settlement, caravan, site, all). Sorted by distance.",
                InputSchema = Schema.Of(
                    Schema.Enum("kind", "Filter (default all)", false, "all", "settlement", "caravan", "site"),
                    Schema.Int("max_distance", "Only objects within this many tiles"), Schema.Int("limit", "Max results (default 40)")),
                Handler = ListWorldObjects
            };

            yield return new Tool
            {
                Name = "world_object_gizmos",
                Description = "The buttons a world object offers when selected on the world map (your settlement: form caravan, abandon; a caravan: settle, " +
                              "split, camp...). Use use_world_gizmo to press one.",
                InputSchema = Schema.Of(Schema.Int("id", "World object id from list_world_objects", true)),
                Handler = a =>
                {
                    WorldObject o = WorldObjectArg(a.ReqInt("id"));
                    var gz = WorldGizmos(o);
                    return new Dictionary<string, object>
                    {
                        { "object", Clean(o.LabelCap) + " (" + o.ID + ")" },
                        { "inspect", Clean(o.GetInspectString()) },
                        { "gizmos", gz.Select((g, i) => DescribeGizmo(g, i)).ToList() }
                    };
                }
            };

            yield return new Tool
            {
                Name = "use_world_gizmo",
                Description = "Press a world object's button (see world_object_gizmos). Buttons that ask for a world target take target_tile or " +
                              "target_object_id. Menus and windows it opens are returned like use_gizmo. Irreversible ones (abandon, settle) need confirm=true.",
                InputSchema = Schema.Of(
                    Schema.Int("id", "World object id", true),
                    Schema.Str("label", "Button label or unique part"), Schema.Int("index", "Button index"),
                    Schema.Int("target_tile", "World tile id target"), Schema.Int("target_object_id", "World object target"),
                    Schema.Bool("confirm", "Required for abandon/settle")),
                Handler = UseWorldGizmo
            };

            yield return new Tool
            {
                Name = "list_caravans",
                Description = "Your caravans: id, tile, pawns, goods (top items), mass used/capacity, days of food, moving and destination, resting.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    Util.Map();
                    return Find.WorldObjects.Caravans.Where(c => c.Faction == Faction.OfPlayer).Select(c =>
                    {
                        var d = new Dictionary<string, object>
                        {
                            { "id", c.ID }, { "label", Clean(c.LabelCap) }, { "tile", (int)c.Tile },
                            { "pawns", c.PawnsListForReading.Select(p => p.LabelShort + (p.Downed ? " (downed)" : "")).ToList() },
                            { "goods", c.Goods.GroupBy(t => t.def.defName).Select(g => g.Key + " x" + g.Sum(t => t.stackCount)).Take(20).ToList() },
                            { "mass", Math.Round(c.MassUsage) + "/" + Math.Round(c.MassCapacity) }, { "moving", c.pather.Moving },
                            { "resting", c.NightResting }
                        };
                        try
                        {
                            // A ValueTuple in 1.7, a Pair in older versions: read the first field by name.
                            object v = c.GetType().GetProperty("DaysWorthOfFood")?.GetValue(c);
                            object first = v?.GetType().GetField("Item1")?.GetValue(v) ?? v?.GetType().GetProperty("First")?.GetValue(v);
                            if (first is float f) d["food_days"] = Math.Round(f, 1);
                        }
                        catch { }
                        if (c.pather.Moving) d["destination_tile"] = (int)c.pather.Destination;
                        if (c.ImmobilizedByMass) d["WARNING"] = "Over mass capacity: cannot move";
                        return (object)d;
                    }).ToList();
                }
            };

            yield return new Tool
            {
                Name = "caravan_move",
                Description = "Send a caravan somewhere: to a world object (target_object_id) with one of the arrival options it offers (Enter, Attack, " +
                              "Trade, Visit... list them by leaving option out), or to an empty tile (target_tile). stop=true halts it.",
                InputSchema = Schema.Of(
                    Schema.Int("caravan_id", "Caravan id", true),
                    Schema.Int("target_object_id", "World object to go to"), Schema.Int("target_tile", "Tile to go to"),
                    Schema.Str("option", "Arrival option label (with target_object_id)"), Schema.Bool("stop", "Stop moving")),
                Handler = CaravanMove
            };

            yield return new Tool
            {
                Name = "form_caravan",
                Description = "Form a caravan from the current map like the Form Caravan window: pawns (comma names; colonists, prisoners by id, animals by id), " +
                              "items as 'defName:count,...' taken from stockpiles. The pawns gather, pack and leave from the map edge (exit_x/exit_z, or the " +
                              "nearest edge). destination_tile is optional (the caravan then sets off toward it).",
                InputSchema = Schema.Of(
                    Schema.Str("pawns", "Comma list of colonist names or pawn ids", true),
                    Schema.Str("items", "defName:count, comma separated"),
                    Schema.Int("exit_x", "Exit cell x"), Schema.Int("exit_z", "Exit cell z"),
                    Schema.Int("destination_tile", "World tile to head for")),
                Handler = FormCaravan
            };

            // ------------------------------------------------------------- trading

            yield return new Tool
            {
                Name = "trade_open",
                Description = "Start a trade. thing_id = a visiting trader pawn: the negotiator WALKS there (as a player's right-click does) and the trade opens on arrival; ship=<index> for an orbital trader " +
                              "(needs a powered comms console), or settlement_id + caravan_id when a caravan is at a settlement. negotiator = colonist " +
                              "(best Social). Then trade_list, trade_set, trade_execute (or trade_cancel).",
                InputSchema = Schema.Of(
                    Schema.Str("negotiator", "Colonist name", true),
                    Schema.Int("thing_id", "Trader pawn id"), Schema.Int("ship", "Orbital trader index (list_world_objects shows none; use get_game_state/list_ships)"),
                    Schema.Int("settlement_id", "Settlement world object id"), Schema.Int("caravan_id", "Your caravan at that settlement"),
                    Schema.Bool("instant", "Visiting trader only: open the trade without the walk (debug mode only)")),
                Handler = TradeOpen
            };

            yield return new Tool
            {
                Name = "list_ships",
                Description = "Orbital trade ships passing the current map (index, name, trader kind). Trade with trade_open ship=<index>.",
                InputSchema = Schema.Of(),
                Handler = a => Util.Map().passingShipManager.passingShips.Select((s, i) => (object)new Dictionary<string, object>
                {
                    { "index", i }, { "name", s.FullTitle }, { "trader", (s as TradeShip)?.TraderKind?.defName }
                }).ToList()
            };

            yield return new Tool
            {
                Name = "trade_list",
                Description = "Goods in the open trade: label, def, colony count, trader count, buy/sell price, and what is set to transfer. filter = text.",
                InputSchema = Schema.Of(Schema.Str("filter", "Text filter on label/def"), Schema.Int("limit", "Max rows (default 60)")),
                Handler = TradeList
            };

            yield return new Tool
            {
                Name = "trade_set",
                Description = "Set how many of an item to buy or sell in the open trade (item = label/def, exact or unique part, or index from trade_list). " +
                              "buy=N or sell=N; 0 clears.",
                InputSchema = Schema.Of(Schema.Str("item", "Item label or defName"), Schema.Int("index", "Row index from trade_list (for identical labels)"),
                    Schema.Int("buy", "Buy this many"), Schema.Int("sell", "Sell this many")),
                Handler = TradeSet
            };

            yield return new Tool
            {
                Name = "trade_execute",
                Description = "Accept the trade (like the Accept button). Fails if you cannot pay. Closes the session.",
                InputSchema = Schema.Of(),
                Handler = a =>
                {
                    if (!TradeSession.Active) throw new ToolException("No trade open (trade_open).");
                    // The trade window checks this before Accept; TryExecute alone would cap the price at what the colony has.
                    var deal = TradeSession.deal;
                    if (!deal.AllTradeables.Any(t => !t.IsCurrency && t.CountToTransfer != 0))
                        throw new ToolException("Nothing is set to trade, so nothing was done and the trade stays open. Use trade_set buy=/sell= first, or trade_cancel to close it.");
                    deal.UpdateCurrencyCount();
                    var cur = deal.CurrencyTradeable;
                    if (cur != null && !TradeSession.giftMode)
                    {
                        if (cur.CountPostDealFor(Transactor.Colony) < 0)
                            throw new ToolException("The colony cannot afford this: it needs " + (-cur.CountToTransfer) + " silver in reach of the trade (" +
                                cur.CountHeldBy(Transactor.Colony) + " available). Sell more or buy less (trade_set).");
                        if (!deal.DoesTraderHaveEnoughSilver())
                            throw new ToolException("The trader does not have enough silver to pay for what you sell (" + cur.CountHeldBy(Transactor.Trader) + "). Sell less.");
                    }
                    var summary = TradeSummary();
                    bool ok = deal.TryExecute(out bool traded);
                    if (!ok) throw new ToolException("The trader refused: you cannot pay (check silver), or the deal is invalid. Adjust with trade_set.");
                    TradeSession.Close();
                    CloseTradeWindows();
                    summary["traded"] = traded;
                    return summary;
                }
            };

            yield return new Tool
            {
                Name = "trade_cancel",
                Description = "Cancel the open trade session without trading.",
                InputSchema = Schema.Of(),
                Handler = a => { if (TradeSession.Active) { TradeSession.deal.Reset(); TradeSession.Close(); } CloseTradeWindows(); return "Trade closed."; }
            };

            // ------------------------------------------------------------- comms & quests

            yield return new Tool
            {
                Name = "comms_console",
                Description = "Use a comms console (thing_id) with a negotiator: without call, lists who you can call (factions, orbital ships); with call = label, " +
                              "the negotiator walks to the console and opens the conversation (the faction dialog then appears in get_open_dialogs).",
                InputSchema = Schema.Of(
                    Schema.Int("thing_id", "Comms console id", true), Schema.Str("negotiator", "Colonist name", true),
                    Schema.Str("call", "Label of the target to call")),
                Handler = CommsConsole
            };

            yield return new Tool
            {
                Name = "list_quests",
                Description = "Quests: id, name, state (offered, ongoing, ended), time left to accept, description, and reward choices. include_ended adds history.",
                InputSchema = Schema.Of(Schema.Bool("include_ended", "Include finished quests")),
                Handler = a =>
                {
                    Util.Map();
                    return Find.QuestManager.QuestsListForReading.Where(q => !q.hidden && (a.Bool("include_ended") || !q.Historical))
                        .Select(q => (object)DescribeQuest(q)).ToList();
                }
            };

            yield return new Tool
            {
                Name = "quest_action",
                Description = "Act on a quest by id: accept (pawn = accepting colonist, REQUIRED when the reward is royal honor/favor or a title; list_quests shows needs_pawn), decline (offered quests only), or choose_reward (choice index from list_quests).",
                InputSchema = Schema.Of(
                    Schema.Int("id", "Quest id", true), Schema.Enum("action", "What to do", true, "accept", "decline", "choose_reward"),
                    Schema.Str("pawn", "Accepting colonist"), Schema.Int("choice", "Reward choice index (from list_quests reward_choices)"), Schema.Int("index", "Same as choice")),
                Handler = QuestAction
            };

            yield return new Tool
            {
                Name = "load_transporter",
                Description = "Queue items and pawns to load into a transport pod group or shuttle (thing_id of one pod): items 'defName:count,...', pawns = comma " +
                              "names/ids. Colonists then carry them in. Launch with use_gizmo (Launch) and a target_tile. cancel=true unloads the queue.",
                InputSchema = Schema.Of(
                    Schema.Int("thing_id", "Transporter id", true), Schema.Str("items", "defName:count list"), Schema.Str("pawns", "Comma names/ids"),
                    Schema.Bool("cancel", "Cancel loading")),
                Handler = LoadTransporter
            };
        }

        // =================================================================== helpers

        static WorldObject WorldObjectArg(int id)
        {
            Util.Map();
            WorldObject o = Find.WorldObjects.AllWorldObjects.FirstOrDefault(x => x.ID == id);
            if (o == null) throw new ToolException("No world object with id " + id + " (list_world_objects).");
            return o;
        }

        static object ListWorldObjects(Args a)
        {
            Map map = Util.Map();
            string kind = a.Str("kind", "all").ToLowerInvariant();
            int max = a.Int("max_distance", int.MaxValue);
            int limit = Math.Max(1, Math.Min(200, a.Int("limit", 40)));
            var home = map.Tile;
            var res = new List<Dictionary<string, object>>();
            foreach (WorldObject o in Find.WorldObjects.AllWorldObjects)
            {
                if (kind == "settlement" && !(o is Settlement)) continue;
                if (kind == "caravan" && !(o is Caravan)) continue;
                if (kind == "site" && !(o is Site)) continue;
                float dist;
                try { dist = Find.WorldGrid.ApproxDistanceInTiles(home, o.Tile); } catch { dist = -1; }
                if (dist > max) continue;
                var d = new Dictionary<string, object>
                {
                    { "id", o.ID }, { "kind", o.def.defName }, { "label", Clean(o.LabelCap) }, { "faction", o.Faction?.Name },
                    { "tile", (int)o.Tile }, { "distance_tiles", Math.Round(dist, 1) }
                };
                if (o.Faction != null && !o.Faction.IsPlayer) d["relation"] = o.Faction.PlayerRelationKind.ToString();
                if (o is MapParent mp && mp.HasMap) d["has_map"] = true;
                res.Add(d);
            }
            return res.OrderBy(d => (double)d["distance_tiles"]).Take(limit).ToList();
        }

        static List<Gizmo> WorldGizmos(WorldObject o)
        {
            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.Select(o, false);
            var list = new List<Gizmo>();
            foreach (Gizmo g in o.GetGizmos())
            {
                if (g == null) continue;
                bool vis; try { vis = g.Visible; } catch { vis = true; }
                if (!vis || (IsDevGizmo(g) && !Policy.DevMode)) continue;
                list.Add(g);
            }
            return list;
        }

        static string CompleteWorldTargeting(GlobalTargetInfo target)
        {
            var wt = Find.WorldTargeter;
            var act = ReadMember(wt, "action") as Func<GlobalTargetInfo, bool>;
            if (act == null) { wt.StopTargeting(); throw new ToolException("World targeting started but the bridge cannot complete it."); }
            object before = act;
            bool ok = act(target);
            if (!ok) { if (wt.IsTargeting) wt.StopTargeting(); throw new ToolException("The game rejected that world target (see get_messages)."); }
            if (wt.IsTargeting && ReferenceEquals(ReadMember(wt, "action"), before)) wt.StopTargeting();
            return "targeted tile " + (int)target.Tile;
        }

        static GlobalTargetInfo? WorldTargetArg(Args a)
        {
            if (a.Has("target_object_id")) return new GlobalTargetInfo(WorldObjectArg(a.Int("target_object_id")));
            if (a.Has("target_tile"))
            {
                int t = a.Int("target_tile");
                if (t < 0 || t >= Find.WorldGrid.TilesCount) throw new ToolException("target_tile must be 0.." + (Find.WorldGrid.TilesCount - 1));
                return new GlobalTargetInfo(new PlanetTile(t));
            }
            return null;
        }

        static object UseWorldGizmo(Args a)
        {
            WorldObject o = WorldObjectArg(a.ReqInt("id"));
            var gz = WorldGizmos(o);
            Gizmo g = PickByLabel(gz, GizmoLabel, a, "button");
            string lab = GizmoLabel(g);
            if (g.Disabled) throw new ToolException("'" + lab + "' is disabled: " + Clean(g.disabledReason));
            string low = lab.ToLowerInvariant();
            if ((low.Contains("abandon") || low.Contains("settle") || low.Contains("banish")) && !a.Bool("confirm"))
                throw new ToolException("'" + lab + "' cannot be undone. Pass confirm=true if the user agreed.");
            var target = WorldTargetArg(a);
            var winsBefore = Find.WindowStack.Windows.ToList();
            FloatMenu fmBefore = Find.WindowStack.FloatMenu;
            if (Find.WorldTargeter.IsTargeting) Find.WorldTargeter.StopTargeting();
            g.ProcessInput(new UnityEngine.Event());
            var result = new Dictionary<string, object> { { "pressed", lab }, { "on", Clean(o.LabelCap) } };
            if (Find.WorldTargeter.IsTargeting)
            {
                if (target == null) { Find.WorldTargeter.StopTargeting(); throw new ToolException("'" + lab + "' needs a world target: target_tile or target_object_id."); }
                result["result"] = CompleteWorldTargeting(target.Value);
            }
            FloatMenu fm = Find.WindowStack.FloatMenu;
            if (fm != null && fm != fmBefore) result["float_menu"] = DescribeOptions(FloatMenuOptions(fm));
            var opened = Find.WindowStack.Windows.Where(w => !winsBefore.Contains(w) && !(w is FloatMenu)).Select(w => w.GetType().Name).ToList();
            if (opened.Count > 0) result["opened_windows"] = opened;
            return result;
        }

        static object CaravanMove(Args a)
        {
            if (!(WorldObjectArg(a.ReqInt("caravan_id")) is Caravan c) || c.Faction != Faction.OfPlayer) throw new ToolException("Not one of your caravans.");
            if (a.Bool("stop")) { c.pather.StopDead(); return Clean(c.LabelCap) + " stopped."; }
            if (a.Has("target_object_id"))
            {
                WorldObject o = WorldObjectArg(a.Int("target_object_id"));
                var opts = o.GetFloatMenuOptions(c).ToList();
                if (!a.Has("option"))
                    return new Dictionary<string, object> { { "target", Clean(o.LabelCap) }, { "options", DescribeOptions(opts) }, { "note", "Pass option=<label>" } };
                var args = new Args(new Dictionary<string, object> { { "label", a.Str("option") } });
                FloatMenuOption opt = PickOption(opts, args);
                RunOption(opt, null);
                return Clean(c.LabelCap) + ": " + Clean(opt.Label) + (c.pather.Moving ? " (moving to tile " + (int)c.pather.Destination + ")" : "");
            }
            if (a.Has("target_tile"))
            {
                int t = a.Int("target_tile");
                if (!c.pather.StartPath(new PlanetTile(t), null, true, true)) throw new ToolException("No path to tile " + t + " (impassable or unreachable).");
                return Clean(c.LabelCap) + " moving to tile " + t;
            }
            throw new ToolException("Pass target_object_id (+ option), target_tile, or stop=true.");
        }

        static List<TransferableOneWay> ItemTransferables(Map map, string items, Func<Thing, bool> filter = null)
        {
            var list = new List<TransferableOneWay>();
            if (string.IsNullOrWhiteSpace(items)) return list;
            foreach (string raw in items.Split(','))
            {
                string[] parts = raw.Trim().Split(':');
                if (parts.Length != 2 || !int.TryParse(parts[1], out int count) || count <= 0) throw new ToolException("Bad item '" + raw + "'. Use defName:count.");
                ThingDef def = Util.Def<ThingDef>(parts[0].Trim());
                var things = map.listerThings.ThingsOfDef(def).Where(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer) && !t.Position.Fogged(map) && (filter == null || filter(t))).ToList();
                int have = things.Sum(t => t.stackCount);
                if (have < count) throw new ToolException("Only " + have + " allowed " + def.defName + " on the map (asked " + count + ").");
                var tr = new TransferableOneWay();
                tr.things.AddRange(things);
                tr.AdjustTo(count);
                list.Add(tr);
            }
            return list;
        }

        static List<Pawn> PawnList(Map map, string names)
        {
            var res = new List<Pawn>();
            foreach (string raw in names.Split(','))
            {
                string n = raw.Trim();
                if (n.Length == 0) continue;
                Pawn p = int.TryParse(n, out int id) ? Util.FindThingById(map, id) as Pawn : Util.FindColonist(n);
                if (p == null) throw new ToolException("'" + n + "' is not a pawn");
                res.Add(p);
            }
            return res.Distinct().ToList();
        }

        static object FormCaravan(Args a)
        {
            Map map = Util.Map();
            var pawns = PawnList(map, a.ReqStr("pawns"));
            if (!pawns.Any(p => p.IsColonist && !p.Downed)) throw new ToolException("A caravan needs at least one able colonist.");
            foreach (Pawn p in pawns)
                if (!(p.Faction == Faction.OfPlayer || p.IsPrisonerOfColony)) throw new ToolException(p.LabelShort + " is not yours.");
            var downed = pawns.Where(p => p.Downed).ToList();
            var items = ItemTransferables(map, a.Str("items"));
            Pawn lead = pawns.First(p => p.IsColonist && !p.Downed);
            int destTile = a.Int("destination_tile", -1);

            if (!map.IsPlayerHome)
            {
                // Vanilla's "Reform caravan" on a camp / site / ambush map: no gathering job (it never starts on a temporary map);
                // the chosen goods go straight into the pawns' packs and everyone leaves at once. The map closes afterwards,
                // so anything not taken is lost: check_colony lists loot left here.
                var carriers = pawns.Where(p => !p.Downed).ToList();
                var packed = new List<string>();
                foreach (TransferableOneWay tr in items)
                {
                    int left = tr.CountToTransfer;
                    foreach (Thing th in tr.things.ToList())
                    {
                        if (left <= 0) break;
                        int take = Math.Min(left, th.stackCount);
                        Thing part = th.SplitOff(take);
                        Pawn carrier = CaravanInventoryUtility.FindPawnToMoveInventoryTo(part, carriers, null, null) ?? lead;
                        if (part.Spawned) part.DeSpawn();
                        if (!carrier.inventory.innerContainer.TryAdd(part)) { GenPlace.TryPlaceThing(part, lead.Position, map, ThingPlaceMode.Near); continue; }
                        left -= take;
                    }
                    packed.Add(tr.ThingDef.defName + " x" + (tr.CountToTransfer - left));
                }
                Caravan car = CaravanExitMapUtility.ExitMapAndCreateCaravan(pawns, Faction.OfPlayer, map.Tile, map.Tile,
                    destTile >= 0 ? new PlanetTile(destTile) : PlanetTile.Invalid, true);
                if (car != null && destTile >= 0) car.pather.StartPath(new PlanetTile(destTile), null, true);
                return new Dictionary<string, object>
                {
                    { "reformed", car?.LabelCap.ToString() }, { "caravan_id", car?.ID }, { "pawns", pawns.Select(p => p.LabelShort).ToList() },
                    { "packed", packed }, { "note", "Reformed at once (camp map). Mass and food: list_caravans." }
                };
            }
            IntVec3 exit;
            if (a.Has("exit_x") && a.Has("exit_z"))
            {
                exit = new IntVec3(a.Int("exit_x"), 0, a.Int("exit_z"));
                if (!exit.InBounds(map) || !exit.Standable(map)) throw new ToolException("Exit cell is not standable / in bounds.");
            }
            else if (!RCellFinder.TryFindRandomExitSpot(lead, out exit, TraverseMode.ByPawn)) throw new ToolException("No reachable map edge for " + lead.LabelShort + ".");
            int dest = destTile;
            CaravanFormingUtility.StartFormingCaravan(pawns.Where(p => !p.Downed).ToList(), downed, Faction.OfPlayer, items, lead.Position, exit,
                map.Tile, dest >= 0 ? new PlanetTile(dest) : PlanetTile.Invalid);
            return new Dictionary<string, object>
            {
                { "forming", pawns.Select(p => p.LabelShort).ToList() }, { "items", items.Select(t => t.ThingDef.defName + " x" + t.CountToTransfer).ToList() },
                { "exit", Util.Cell(exit) }, { "note", "The pawns gather the goods and walk off the map; then use list_caravans." }
            };
        }

        // ---- trading

        /// <summary>The trade window the game opened when the negotiator arrived (closing the session alone leaves it on screen).</summary>
        static void CloseTradeWindows()
        {
            foreach (Window w in Find.WindowStack.Windows.Where(w => w is Dialog_Trade).ToList()) w.Close(false);
        }

        static object TradeOpen(Args a)
        {
            Map map = Util.Map();
            if (TradeSession.Active) throw new ToolException("A trade is already open (trade_execute or trade_cancel first).");
            ITrader trader;
            Pawn neg;
            if (a.Has("settlement_id"))
            {
                if (!(WorldObjectArg(a.Int("settlement_id")) is Settlement s)) throw new ToolException("Not a settlement");
                if (!(WorldObjectArg(a.ReqInt("caravan_id")) is Caravan c) || c.Tile != s.Tile) throw new ToolException("Pass caravan_id of your caravan on the settlement's tile.");
                neg = c.PawnsListForReading.FirstOrDefault(p => string.Equals(p.LabelShort, a.ReqStr("negotiator"), StringComparison.OrdinalIgnoreCase));
                if (neg == null) throw new ToolException("The negotiator must be in the caravan: " + string.Join(", ", c.PawnsListForReading.Select(p => p.LabelShort)));
                trader = s;
            }
            else
            {
                neg = Util.FindColonist(a.ReqStr("negotiator"));
                if (a.Has("ship"))
                {
                    var ships = map.passingShipManager.passingShips;
                    int i = a.Int("ship");
                    if (i < 0 || i >= ships.Count || !(ships[i] is TradeShip ts)) throw new ToolException("No trade ship " + i + " (list_ships).");
                    if (!map.listerBuildings.allBuildingsColonist.OfType<Building_CommsConsole>().Any(cc => cc.CanUseCommsNow))
                        throw new ToolException("Orbital trade needs a powered comms console.");
                    trader = ts;
                }
                else if (a.Has("thing_id"))
                {
                    if (!(Util.FindThingById(map, a.Int("thing_id")) is Pawn tp) || tp.trader == null) throw new ToolException("That pawn is not a trader.");
                    trader = tp;
                    // Act like the player (0.13.4): the negotiator walks to the trader and the game opens the trade window on arrival.
                    // instant=true (debug mode only) keeps the old shortcut.
                    if (!a.Bool("instant"))
                    {
                        if (!tp.CanTradeNow) throw new ToolException(tp.LabelShort + " cannot trade now.");
                        if (neg.Downed || neg.WorkTagIsDisabled(WorkTags.Social)) throw new ToolException(neg.LabelShort + " cannot negotiate (downed or incapable of social).");
                        if (!neg.CanReach(tp, Verse.AI.PathEndMode.OnCell, Danger.Deadly)) throw new ToolException(neg.LabelShort + " cannot reach " + tp.LabelShort + ".");
                        neg.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.TradeWithPawn, tp), JobTag.Misc);
                        return new Dictionary<string, object>
                        {
                            { "walking", neg.LabelShort + " is walking to " + Clean(tp.LabelShort) + " to trade (" + Math.Round(neg.Position.DistanceTo(tp.Position)) + " cells)." },
                            { "next", "Let a little time pass (play_for hours=0.2, or unpause), then trade_list: the trade opens when they arrive. trade_execute / trade_cancel close the window." }
                        };
                    }
                    Policy.RequireDev("trade_open instant=true (trading without walking to the trader)");
                }
                else throw new ToolException("Pass thing_id (trader pawn), ship, or settlement_id + caravan_id.");
            }
            if (!trader.CanTradeNow) throw new ToolException(trader.TraderName + " cannot trade now.");
            if (neg.Downed || neg.WorkTagIsDisabled(WorkTags.Social)) throw new ToolException(neg.LabelShort + " cannot negotiate (downed or incapable of social).");
            TradeSession.SetupWith(trader, neg, false);
            return new Dictionary<string, object> { { "trading_with", trader.TraderName }, { "negotiator", neg.LabelShort }, { "goods", TradeSession.deal.TradeableCount } };
        }

        static object TradeList(Args a)
        {
            if (!TradeSession.Active) throw new ToolException("No trade open (trade_open).");
            string f = a.Str("filter");
            int limit = Math.Max(1, Math.Min(300, a.Int("limit", 60)));
            var rows = TradeSession.deal.AllTradeables.Where(t => string.IsNullOrEmpty(f) || (t.Label ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0
                                                                   || (t.ThingDef?.defName ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)
                .Take(limit).Select(t =>
                {
                    var d = new Dictionary<string, object>
                    {
                        { "index", TradeSession.deal.AllTradeables.IndexOf(t) }, { "label", Clean(t.Label) }, { "def", t.ThingDef?.defName },
                        { "colony_has", t.CountHeldBy(Transactor.Colony) }, { "trader_has", t.CountHeldBy(Transactor.Trader) }
                    };
                    try { d["buy_price"] = Math.Round(t.GetPriceFor(TradeAction.PlayerBuys), 1); } catch { }
                    try { d["sell_price"] = Math.Round(t.GetPriceFor(TradeAction.PlayerSells), 1); } catch { }
                    if (t.CountToTransfer != 0) d["set"] = t.ActionToDo + " " + Math.Abs(t.CountToTransfer);
                    if (t.IsCurrency) d["currency"] = true;
                    if (!t.TraderWillTrade) d["trader_wont_buy"] = true;
                    return (object)d;
                }).ToList();
            var s = TradeSummary();
            s["goods"] = rows;
            return s;
        }

        static Dictionary<string, object> TradeSummary()
        {
            try { TradeSession.deal.UpdateCurrencyCount(); } catch { }
            var cur = TradeSession.deal.CurrencyTradeable;
            var set = TradeSession.deal.AllTradeables.Where(t => !t.IsCurrency && t.CountToTransfer != 0)
                .Select(t => t.ActionToDo + " " + Math.Abs(t.CountToTransfer) + " " + Clean(t.Label)).ToList();
            return new Dictionary<string, object>
            {
                { "trader", TradeSession.trader?.TraderName }, { "deal", set },
                { "silver_change", cur == null ? 0 : cur.CountPostDealFor(Transactor.Colony) - cur.CountHeldBy(Transactor.Colony) }, { "silver_held", cur?.CountHeldBy(Transactor.Colony) },
                { "affordable", cur == null || cur.CountPostDealFor(Transactor.Colony) >= 0 }
            };
        }

        static object TradeSet(Args a)
        {
            if (!TradeSession.Active) throw new ToolException("No trade open (trade_open).");
            var allRows = TradeSession.deal.AllTradeables;
            if (a.Has("index"))
            {
                int ix = a.Int("index");
                if (ix < 0 || ix >= allRows.Count || allRows[ix].IsCurrency) throw new ToolException("No tradeable at index " + ix + " (trade_list shows indexes).");
                return TradeAdjust(allRows[ix], a);
            }
            string q = a.Str("item");
            if (string.IsNullOrEmpty(q)) throw new ToolException("Pass item or index.");
            // A number with no item of that name is the row index (trade_set item=15 used to look for an item called '15').
            if (int.TryParse(q.Trim(), out int qIndex) && !allRows.Any(t => string.Equals(Clean(t.Label), q, StringComparison.OrdinalIgnoreCase)))
            {
                if (qIndex < 0 || qIndex >= allRows.Count || allRows[qIndex].IsCurrency) throw new ToolException("No tradeable at index " + qIndex + " (trade_list shows indexes).");
                return TradeAdjust(allRows[qIndex], a);
            }
            var all = allRows.Where(t => !t.IsCurrency).ToList();
            var hits = all.Where(t => string.Equals(Clean(t.Label), q, StringComparison.OrdinalIgnoreCase) || string.Equals(t.ThingDef?.defName, q, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) hits = all.Where(t => Clean(t.Label).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (hits.Count == 0) throw new ToolException("No tradeable '" + q + "' (trade_list).");
            if (hits.Count > 1) throw new ToolException("'" + q + "' matches: " + string.Join(" | ", hits.Take(12).Select(t => allRows.IndexOf(t) + ": " + Clean(t.Label))) + ". Use index.");
            return TradeAdjust(hits[0], a);
        }

        static object TradeAdjust(Tradeable tr, Args a)
        {
            bool buy = a.Has("buy");
            int n = buy ? a.Int("buy") : a.Int("sell");
            if (!buy && !a.Has("sell")) throw new ToolException("Pass buy=N or sell=N.");
            if (n == 0) { tr.AdjustTo(0); return TradeSummary(); }
            TradeAction want = buy ? TradeAction.PlayerBuys : TradeAction.PlayerSells;
            foreach (int v in new[] { n, -n })
            {
                if (!tr.CanAdjustTo(v).Accepted) continue;
                tr.AdjustTo(v);
                if (tr.ActionToDo == want) return TradeSummary();
            }
            tr.AdjustTo(0);
            throw new ToolException("Cannot " + (buy ? "buy " : "sell ") + n + " " + Clean(tr.Label) + ": colony has " + tr.CountHeldBy(Transactor.Colony) +
                                    ", trader has " + tr.CountHeldBy(Transactor.Trader) + (tr.TraderWillTrade ? "" : " (trader does not deal in this)"));
        }

        static object CommsConsole(Args a)
        {
            Map map = Util.Map();
            if (!(Util.FindThingById(map, a.ReqInt("thing_id")) is Building_CommsConsole cc)) throw new ToolException("Not a comms console");
            if (!cc.CanUseCommsNow) throw new ToolException("The console cannot be used now (no power?)");
            Pawn neg = Util.FindColonist(a.ReqStr("negotiator"));
            var targets = cc.GetCommTargets(neg).ToList();
            var opts = targets.Select(t => t.CommFloatMenuOption(cc, neg)).Where(o => o != null).ToList();
            if (!a.Has("call")) return new Dictionary<string, object> { { "targets", DescribeOptions(opts) } };
            FloatMenuOption opt = PickOption(opts, new Args(new Dictionary<string, object> { { "label", a.Str("call") } }));
            RunOption(opt, null);
            return neg.LabelShort + ": " + Clean(opt.Label) + ". When they reach the console the conversation opens; use get_open_dialogs / choose_dialog_option.";
        }

        // ---- quests

        static Dictionary<string, object> DescribeQuest(Quest q)
        {
            string desc = Clean(q.description.ToString());
            var d = new Dictionary<string, object>
            {
                { "id", q.id }, { "name", q.name }, { "state", q.State.ToString() },
                { "description", desc.Length > 700 ? desc.Substring(0, 700) + "..." : desc }
            };
            if (q.State == QuestState.NotYetAccepted)
            {
                int t = q.TicksUntilExpiry;
                if (t > 0) d["accept_within_hours"] = Math.Round(t / (double)GenDate.TicksPerHour, 1);
            }
            var choice = q.PartsListForReading.OfType<QuestPart_Choice>().FirstOrDefault();
            if (choice != null)
                d["reward_choices"] = choice.choices.Select((c, i) => (object)(i + ": " + string.Join(", ", c.rewards.Select(RewardText)))).ToList();
            if (q.AccepterPawn != null) d["accepted_by"] = q.AccepterPawn.LabelShort;
            else if (q.State == QuestState.NotYetAccepted && QuestNeedsAccepter(q)) d["needs_pawn"] = "accept requires pawn=<colonist>: the reward (honor/favor) goes to them";
            return d;
        }

        static string RewardText(Reward r)
        {
            if (r is Reward_Items ri) return string.Join(", ", ri.items.Select(t => Clean(t.LabelCap)));
            // Other rewards (a defined thing, goodwill, favor, a pawn...): their fields say what they are; ToString() is the C# type name.
            try
            {
                var bits = new List<string>();
                object td = ReadMember(r, "thingDef");
                if (td is Def tdd) bits.Add(Clean(tdd.LabelCap) + (ReadMember(r, "count") is int c && c > 1 ? " x" + c : ""));
                if (ReadMember(r, "pawn") is Pawn rp) bits.Add(Clean(rp.LabelCap) + " (joins)");
                if (ReadMember(r, "faction") is Faction rf && ReadMember(r, "amount") is int amt) bits.Add(amt + " " + (r.GetType().Name.Contains("Favor") ? "royal favor" : "goodwill") + " with " + Clean(rf.Name));
                else if (ReadMember(r, "amount") is int amt2) bits.Add(amt2 + " " + r.GetType().Name.Replace("Reward_", ""));
                if (bits.Count == 0) bits.Add(r.GetType().Name.Replace("Reward_", "") + " (see the quest text)");
                return string.Join(", ", bits);
            }
            catch { }
            string s = Clean(r.ToString()).Replace("RimWorld.Reward_", "");
            return s.Length > 120 ? s.Substring(0, 120) : s;
        }

        // True if the quest's rewards or parts are tied to an accepting pawn (royal favor, titles, accepter-only parts).
        static bool QuestNeedsAccepter(Quest q)
        {
            try { var pi = typeof(Quest).GetProperty("RequiresAccepter"); if (pi != null && (bool)pi.GetValue(q, null)) return true; } catch { }
            try
            {
                var choice = q.PartsListForReading.OfType<QuestPart_Choice>().FirstOrDefault();
                if (choice != null)
                    foreach (var c in choice.choices)
                        foreach (var r in c.rewards)
                            if (r.GetType().Name.IndexOf("RoyalFavor", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                foreach (var part in q.PartsListForReading)
                    if (part.GetType().Name.IndexOf("RoyalFavor", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            catch { }
            return false;
        }

        static object QuestAction(Args a)
        {
            Util.Map();
            Quest q = Find.QuestManager.QuestsListForReading.FirstOrDefault(x => x.id == a.ReqInt("id"));
            if (q == null) throw new ToolException("No quest " + a.ReqInt("id") + " (list_quests).");
            switch (a.ReqStr("action").ToLowerInvariant())
            {
                case "accept":
                    if (q.State != QuestState.NotYetAccepted) throw new ToolException("Quest is " + q.State + ", not offered.");
                    Pawn accepter = a.Has("pawn") ? Util.FindColonist(a.Str("pawn")) : null;
                    if (accepter == null && QuestNeedsAccepter(q))
                        throw new ToolException("This quest needs an accepting colonist: its reward (royal honor/favor or a title) goes to whoever accepts. " +
                                                "Pass pawn=<colonist name> (pick the one who should receive the honor, usually the best Social pawn; see get_colonist). " +
                                                "Quest not accepted.");
                    if (accepter != null)
                    {
                        // Quest.CanAcceptQuest(Pawn) exists in newer versions; call it by reflection and surface the game's reason.
                        try
                        {
                            var m = typeof(Quest).GetMethod("CanAcceptQuest", new[] { typeof(Pawn) });
                            if (m != null && !(bool)m.Invoke(q, new object[] { accepter }))
                                throw new ToolException(accepter.LabelShort + " cannot accept this quest right now (wrong faction, dead, downed or not eligible). Try another colonist.");
                        }
                        catch (System.Reflection.TargetInvocationException) { }
                    }
                    q.Accept(accepter);
                    var accepted = DescribeQuest(q);
                    accepted["accepted_by"] = accepter != null ? accepter.LabelShort : "(nobody)";
                    accepted["note"] = "Rewards that go to the accepter are given on completion. Check list_quests include_ended=true afterwards and the accepter's title/favor.";
                    return accepted;
                case "decline":
                    if (q.State != QuestState.NotYetAccepted) throw new ToolException("Only offered quests can be declined (this one is " + q.State + ").");
                    q.End(QuestEndOutcome.Fail, false, false);
                    return "Declined " + q.name;
                case "choose_reward":
                {
                    var choice = q.PartsListForReading.OfType<QuestPart_Choice>().FirstOrDefault();
                    if (choice == null || choice.choices.Count == 0) throw new ToolException("This quest has no reward choice.");
                    int i = a.Has("choice") ? a.Int("choice") : a.Has("index") ? a.Int("index") : throw new ToolException("Give choice=<n> (the number before the colon in list_quests reward_choices).");
                    if (i < 0 || i >= choice.choices.Count) throw new ToolException("choice must be 0.." + (choice.choices.Count - 1));
                    choice.Choose(choice.choices[i]);
                    return DescribeQuest(q);
                }
                default: throw new ToolException("action must be accept, decline or choose_reward");
            }
        }

        // ---- transporters

        static object LoadTransporter(Args a)
        {
            Map map = Util.Map();
            Thing t = Util.FindThingById(map, a.ReqInt("thing_id"));
            CompTransporter tr = (t as ThingWithComps)?.GetComp<CompTransporter>();
            if (tr == null) throw new ToolException(t.LabelCap + " is not a transporter");
            if (a.Bool("cancel"))
            {
                // The game's CancelLoad ignores pods without a launch group; clear the queue directly as well.
                tr.CancelLoad();
                tr.leftToLoad?.Clear();
                return "Loading cancelled.";
            }
            // Haulers only load pods that belong to a launch group (the loading window assigns one); a pod without one loops forever.
            if (tr.groupID < 0)
            {
                int gid = Find.UniqueIDsManager.GetNextTransporterGroupID();
                tr.groupID = gid;
            }
            var added = new List<string>();
            foreach (TransferableOneWay x in ItemTransferables(map, a.Str("items")))
            {
                tr.AddToTheToLoadList(x, x.CountToTransfer);
                added.Add(x.ThingDef.defName + " x" + x.CountToTransfer);
            }
            if (!string.IsNullOrWhiteSpace(a.Str("pawns")))
                foreach (Pawn p in PawnList(map, a.Str("pawns")))
                {
                    var x = new TransferableOneWay();
                    x.things.Add(p);
                    tr.AddToTheToLoadList(x, 1);
                    added.Add(p.LabelShort);
                }
            if (added.Count == 0) throw new ToolException("Pass items and/or pawns (or cancel=true).");
            return new Dictionary<string, object>
            {
                { "queued", added }, { "mass", Math.Round(tr.MassUsage) + "/" + Math.Round(tr.MassCapacity) },
                { "note", "Haulers load it; check list_gizmos on the pod for Launch (needs target_tile on use_gizmo)." }
            };
        }
    }
}
