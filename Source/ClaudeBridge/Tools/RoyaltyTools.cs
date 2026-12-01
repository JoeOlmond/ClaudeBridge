using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace ClaudeBridge
{
    public static partial class Tools
    {
        static IEnumerable<Tool> RoyaltyTools()
        {
            yield return new Tool
            {
                Name = "check_royal_rooms",
                Description = "Royalty: check a throne room and/or bedroom against a royal title's room requirements (impressiveness, size, " +
                              "throne, braziers, drapes, columns, royal bed...). Give title (RoyalTitleDef: Knight, Praetor, Baron, Count, Duke...) " +
                              "or a pawn with a title, and a cell inside each room (defaults: the pawn's assigned throne and bed). " +
                              "Call with no arguments to list titles.",
                InputSchema = Schema.Of(
                    Schema.Str("title", "RoyalTitleDef defName or label"),
                    Schema.Str("pawn", "Colonist whose title/throne/bed to use"),
                    Schema.Int("throne_x", "A cell inside the throne room"), Schema.Int("throne_z", "A cell inside the throne room"),
                    Schema.Int("bed_x", "A cell inside the bedroom"), Schema.Int("bed_z", "A cell inside the bedroom")),
                Handler = CheckRoyalRooms
            };
        }

        static object CheckRoyalRooms(Args a)
        {
            Map map = Util.Map();
            if (!ModsConfig.RoyaltyActive) throw new ToolException("The Royalty DLC is not active");

            Pawn pawn = a.Has("pawn") ? Util.FindColonist(a.Str("pawn")) : null;
            RoyalTitleDef title = a.Has("title") ? Util.Def<RoyalTitleDef>(a.Str("title")) : pawn?.royalty?.MostSeniorTitle?.def;

            if (title == null)
            {
                return new Dictionary<string, object>
                {
                    { "note", "Pass title=<defName> (or a pawn who holds a title). Titles with room requirements:" },
                    { "titles", DefDatabase<RoyalTitleDef>.AllDefs
                        .Where(t => (t.throneRoomRequirements?.Count ?? 0) + (t.bedroomRequirements?.Count ?? 0) > 0)
                        .OrderBy(t => t.seniority)
                        .Select(t => t.defName + " (" + t.label + ")").ToList() }
                };
            }

            Room throneRoom = a.Has("throne_x") && a.Has("throne_z")
                ? Util.ReadCell(a, "throne_x", "throne_z").GetRoom(map)
                : pawn?.ownership?.AssignedThrone?.GetRoom();
            Room bedroom = a.Has("bed_x") && a.Has("bed_z")
                ? Util.ReadCell(a, "bed_x", "bed_z").GetRoom(map)
                : pawn?.ownership?.OwnedBed?.GetRoom();

            var result = new Dictionary<string, object> { { "title", title.defName } };
            if (throneRoom != null)
            {
                result["throne_room"] = Tools.RoomStats(throneRoom);
                result["throne_room_requirements"] = CheckRequirements(title.throneRoomRequirements, throneRoom, pawn);
            }
            if (bedroom != null)
            {
                result["bedroom"] = Tools.RoomStats(bedroom);
                result["bedroom_requirements"] = CheckRequirements(title.bedroomRequirements, bedroom, pawn);
            }
            if (throneRoom == null && bedroom == null)
                result["note"] = "No rooms given: pass throne_x/throne_z and/or bed_x/bed_z (cells inside the rooms).";
            return result;
        }

        static List<object> CheckRequirements(List<RoomRequirement> reqs, Room room, Pawn pawn)
        {
            var list = new List<object>();
            if (reqs == null) return list;
            foreach (RoomRequirement r in reqs)
            {
                bool met;
                try { met = r.Met(room, pawn); } catch { met = false; }
                string label;
                try { label = r.Label(room); } catch { label = r.GetType().Name; }
                list.Add((met ? "OK   " : "MISSING ") + label);
            }
            return list;
        }
    }
}
