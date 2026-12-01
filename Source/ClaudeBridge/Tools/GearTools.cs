using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace ClaudeBridge
{
    /// <summary>
    /// Player-level controls that had no tool yet: a temperature control's target (coolers, heaters, vents with a
    /// thermostat) and the gear tab's drop button for a pawn's weapon or apparel.
    /// </summary>
    public static partial class Tools
    {
        static IEnumerable<Tool> GearTools()
        {
            yield return new Tool
            {
                Name = "set_temperature",
                Description = "Set the target temperature of a cooler, heater or other thermostat building (thing_id), like the +/- buttons. " +
                              "Freezer: about -5C to -10C (meat and meals keep frozen; check the room temp with inspect_cell later and that power lasts the night). " +
                              "Living rooms: 21C. Without target_c it reports the current target and room temperature.",
                InputSchema = Schema.Of(
                    Schema.Int("thing_id", "Cooler/heater id (find_things kind=buildings def=Cooler)", true),
                    Schema.Num("target_c", "Target temperature in Celsius (-50 to 50)")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    Thing t = Util.FindThingById(map, a.ReqInt("thing_id"));
                    var tc = t.TryGetComp<CompTempControl>() ?? throw new ToolException(t.LabelCap + " has no thermostat.");
                    if (t.Faction != Faction.OfPlayer) throw new ToolException(t.LabelCap + " does not belong to the colony.");
                    if (a.Has("target_c"))
                    {
                        float v = a.Float("target_c");
                        if (v < -50f || v > 50f) throw new ToolException("target_c must be between -50 and 50");
                        tc.TargetTemperature = v;
                    }
                    var power = t.TryGetComp<CompPowerTrader>();
                    Room room = (t.def.hasInteractionCell ? t.InteractionCell : t.Position).GetRoom(map);
                    return new Dictionary<string, object>
                    {
                        { "thing", t.LabelCap + " (" + t.thingIDNumber + ") at " + Util.Cell(t.Position) },
                        { "target_c", Math.Round(tc.TargetTemperature, 1) },
                        { "room_temp_c", Math.Round(t.Position.GetTemperature(map), 1) },
                        { "powered", power == null ? (object)"no power needed" : power.PowerOn },
                        { "grid_excess_w", power?.PowerNet == null ? null : (object)Math.Round(power.PowerNet.CurrentEnergyGainRate() / CompPower.WattsToWattDaysPerTick) },
                        { "note", room != null && room.PsychologicallyOutdoors ? "This side of the building is outdoors: it cannot cool or heat a room from here." : null }
                    };
                }
            };

            yield return new Tool
            {
                Name = "drop_gear",
                Description = "The gear tab's drop button: a colonist drops their weapon (what=weapon) or takes off one piece of apparel (what=<apparel label or defName>). " +
                              "Given as an ordered job, so the pawn does it at once. Use when a weapon or garment hurts mood (e.g. 'wielding a poor club', " +
                              "a precept against a garment) or to hand gear to someone else (then give_order equip/wear).",
                InputSchema = Schema.Of(
                    Schema.Str("pawn", "Colonist name or id", true),
                    Schema.Str("what", "weapon, or an apparel label/defName", true)),
                Handler = a =>
                {
                    Pawn p = Util.FindColonist(a.ReqStr("pawn"));
                    string what = a.ReqStr("what");
                    if (p.Downed) throw new ToolException(p.LabelShort + " is downed.");
                    if (string.Equals(what, "weapon", StringComparison.OrdinalIgnoreCase))
                    {
                        ThingWithComps eq = p.equipment?.Primary ?? throw new ToolException(p.LabelShort + " is not holding a weapon.");
                        p.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.DropEquipment, eq), JobTag.Misc);
                        return p.LabelShort + " will drop " + eq.LabelCap + ".";
                    }
                    var worn = p.apparel?.WornApparel ?? new List<Apparel>();
                    // what=apparel alone is ambiguous: list the worn pieces so the caller can pick one (Spiritfold #46).
                    if (string.Equals(what, "apparel", StringComparison.OrdinalIgnoreCase))
                    {
                        if (worn.Count == 1) what = worn[0].def.defName;
                        else throw new ToolException("Name the piece: what=<label or defName>. " + p.LabelShort + " wears: " + string.Join(", ", worn.Select(x => Clean(x.LabelCap) + " [" + x.def.defName + "]")));
                    }
                    Apparel ap = worn.FirstOrDefault(x => string.Equals(x.def.defName, what, StringComparison.OrdinalIgnoreCase))
                              ?? worn.FirstOrDefault(x => x.LabelNoCount.IndexOf(what, StringComparison.OrdinalIgnoreCase) >= 0)
                              ?? throw new ToolException(p.LabelShort + " wears no '" + what + "'. Worn: " + string.Join(", ", worn.Select(x => x.LabelCap)));
                    if (p.apparel.IsLocked(ap)) throw new ToolException(ap.LabelCap + " is locked (e.g. a slave collar or quest gear) and cannot be removed.");
                    p.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.RemoveApparel, ap), JobTag.Misc);
                    return p.LabelShort + " will take off " + ap.LabelCap + ".";
                }
            };
        }
    }
}
