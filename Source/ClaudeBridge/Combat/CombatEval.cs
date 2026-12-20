using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace ClaudeBridge
{
    /// <summary>One fighter (enemy or ours) reduced to the numbers the combat AI reasons with.
    /// Everything comes from what a player could read in the inspect pane: weapon stats, armor, health, speed.</summary>
    public class Fighter
    {
        public Thing thing;
        public Pawn pawn;                 // null for turrets
        public string label;
        public IntVec3 pos;
        public bool isAnimal, isMech, isTurret, isHuman;
        public Verb rangedVerb;
        public float range;               // max ranged range (0 = melee only)
        public float minRange;
        public float rangedDps;           // raw damage per second before hit chance and armor
        public float rangedPen;           // armor penetration of the ranged attack (0..2)
        public StatDef rangedArmorStat;   // which armor resists it
        public float meleeDps;
        public float meleePen = 0.15f;
        public float accuracy = 0.96f;    // per-cell accuracy (ShootingAccuracyPawn / Turret)
        public float ehp;                 // effective hit points left
        public float armorSharp, armorBlunt;
        public float speed;               // cells per second
        public float bodySize = 1f;
        public bool fleeing, sieging, staging, explosive;
        public float danger;              // how much damage per second this one is worth stopping (filled in by CombatAI)
        public float plannedDamage;       // focus-fire bookkeeping, reset every round
        public IntVec3 dest;              // where it is walking to (its own cell if standing)

        /// <summary>Where this fighter will probably be after `seconds`, walking straight toward its path destination.</summary>
        public IntVec3 PredictPos(float seconds)
        {
            if (!dest.IsValid || dest == pos || speed <= 0.1f) return pos;
            float dist = pos.DistanceTo(dest);
            float step = speed * seconds;
            if (step >= dist) return dest;
            Vector3 a = pos.ToVector3Shifted(), b = dest.ToVector3Shifted();
            return (a + (b - a) * (step / dist)).ToIntVec3();
        }

        public bool IsRanged => rangedVerb != null && range > 1.5f && rangedDps > 0.01f;
        public float ArmorVs(StatDef s) => s == StatDefOf.ArmorRating_Blunt ? armorBlunt : armorSharp;
    }

    public static class CombatEval
    {
        static StatDef meleeDpsStat;
        static StatDef MeleeDpsStat => meleeDpsStat ?? (meleeDpsStat = DefDatabase<StatDef>.GetNamedSilentFail("MeleeDPS"));

        public static Fighter Read(Thing t)
        {
            var f = new Fighter { thing = t, label = Tools.Clean(t.LabelShort), pos = t.Position, dest = t.Position };
            f.pawn = t as Pawn;
            if (f.pawn != null)
            {
                Pawn p = f.pawn;
                f.isAnimal = p.RaceProps.Animal;
                f.isMech = p.RaceProps.IsMechanoid;
                f.isHuman = p.RaceProps.Humanlike;
                f.bodySize = p.BodySize;
                try { f.accuracy = p.GetStatValue(StatDefOf.ShootingAccuracyPawn); } catch { }
                try { f.speed = p.GetStatValue(StatDefOf.MoveSpeed); } catch { f.speed = 4.6f; }
                try { f.meleeDps = MeleeDpsStat != null ? p.GetStatValue(MeleeDpsStat) : 2f; } catch { f.meleeDps = 2f; }
                f.meleePen = MeleePen(p);
                f.armorSharp = Armor(p, StatDefOf.ArmorRating_Sharp);
                f.armorBlunt = Armor(p, StatDefOf.ArmorRating_Blunt);
                f.ehp = EffectiveHp(p);
                f.fleeing = IsFleeing(p);
                var lj = p.GetLord()?.LordJob;
                f.sieging = lj is LordJob_Siege;
                f.staging = lj is LordJob_StageThenAttack;
                try { f.dest = p.pather != null && p.pather.Moving ? p.pather.Destination.Cell : p.Position; } catch { f.dest = p.Position; }
            }
            else
            {
                f.isTurret = true;
                f.speed = 0f;
                f.ehp = t.HitPoints;
                try { f.accuracy = t.GetStatValue(StatDefOf.ShootingAccuracyTurret); } catch { }
            }

            f.rangedVerb = RangedVerb(t);
            if (f.rangedVerb != null) ReadRanged(f);
            return f;
        }

        public static Verb RangedVerb(Thing t)
        {
            if (t is Pawn p)
            {
                Verb v = p.equipment?.PrimaryEq?.PrimaryVerb;
                if (v != null && !v.verbProps.IsMeleeAttack) return v;
                var all = p.verbTracker?.AllVerbs;
                if (all != null)
                    foreach (Verb x in all)
                        if (x != null && !x.verbProps.IsMeleeAttack && x.verbProps.range > 1.5f) return x;
                return null;
            }
            if (t is Building_TurretGun tg) return tg.AttackVerb;
            return null;
        }

        static void ReadRanged(Fighter f)
        {
            Verb v = f.rangedVerb;
            VerbProperties vp = v.verbProps;
            Thing weapon = v.EquipmentSource;
            f.range = vp.range;
            f.minRange = vp.minRange;
            ProjectileProperties proj = vp.defaultProjectile?.projectile;
            float dmg = 0f, pen = 0f;
            if (proj != null)
            {
                try { dmg = proj.GetDamageAmount(weapon); } catch { dmg = 10f; }
                try { pen = proj.GetArmorPenetration(weapon); } catch { pen = 0.15f; }
                f.rangedArmorStat = proj.damageDef?.armorCategory?.armorRatingStat ?? StatDefOf.ArmorRating_Sharp;
                f.explosive = proj.explosionRadius > 0.5f;
                if (f.explosive) dmg *= 1f + Mathf.Min(proj.explosionRadius, 4f) * 0.5f; // splash hits more than one
            }
            else
            {
                dmg = 8f;
                f.rangedArmorStat = StatDefOf.ArmorRating_Sharp;
            }
            int burst = Math.Max(1, vp.burstShotCount);
            float cooldown = vp.defaultCooldownTime;
            if (weapon != null) { try { cooldown = weapon.GetStatValue(StatDefOf.RangedWeapon_Cooldown); } catch { } }
            float cycle = Mathf.Max(0.3f, vp.warmupTime + cooldown + (burst - 1) * vp.ticksBetweenBurstShots / 60f);
            f.rangedDps = dmg * burst / cycle;
            f.rangedPen = pen;
        }

        static float MeleePen(Pawn p)
        {
            // Rough: a melee weapon's sharp tools penetrate more than fists; animals bite.
            Thing w = p.equipment?.Primary;
            if (w != null && w.def.IsMeleeWeapon) return 0.3f;
            if (p.RaceProps.Animal) return Mathf.Clamp(0.1f + p.BodySize * 0.1f, 0.1f, 0.45f);
            if (p.RaceProps.IsMechanoid) return 0.35f;
            return 0.12f;
        }

        public static bool IsFleeing(Pawn p)
        {
            if (p.MentalStateDef == MentalStateDefOf.PanicFlee) return true;
            Job j = p.CurJob;
            if (j != null && (j.def == JobDefOf.Flee || j.def == JobDefOf.FleeAndCower || j.exitMapOnArrival)) return true;
            return false;
        }

        /// <summary>Hit points a fighter can still take before it stops fighting, scaled by health, body size and pain.</summary>
        public static float EffectiveHp(Pawn p)
        {
            float scale = p.RaceProps.baseHealthScale * (p.ageTracker?.CurLifeStage?.healthScaleFactor ?? 1f);
            float hp = 45f * scale * Mathf.Max(0.05f, p.health.summaryHealth.SummaryHealthPercent);
            if (p.RaceProps.IsFlesh)
            {
                float pain = p.health.hediffSet.PainTotal;
                hp *= Mathf.Clamp01(1f - pain * 0.9f) * 0.8f + 0.2f;
                float bleed = p.health.hediffSet.BleedRateTotal;
                if (bleed > 0.1f) hp *= Mathf.Clamp(1f - bleed * 0.25f, 0.4f, 1f);
            }
            else hp *= 1.6f; // mechs don't go down from pain or blood loss
            return Mathf.Max(1f, hp);
        }

        /// <summary>Coverage-weighted armor rating over the body's outer parts, the same idea as the gear tab's "overall armor".</summary>
        public static float Armor(Pawn p, StatDef stat)
        {
            float natural = 0f;
            try { natural = p.GetStatValue(stat); } catch { }
            var body = p.RaceProps?.body;
            if (body == null) return natural;
            float total = 0f, cov = 0f;
            var worn = p.apparel?.WornApparel;
            foreach (BodyPartRecord part in body.AllParts)
            {
                if (part.depth != BodyPartDepth.Outside) continue;
                float c = part.coverageAbs;
                if (c <= 0f) continue;
                float a = natural;
                if (worn != null)
                    foreach (Apparel ap in worn)
                        if (ap.def.apparel != null && ap.def.apparel.CoversBodyPart(part)) a += ap.GetStatValue(stat);
                total += Mathf.Clamp(a, 0f, 2f) * c;
                cov += c;
            }
            return cov > 0f ? total / cov : natural;
        }

        /// <summary>Expected fraction of damage that gets through armor (RimWorld: armor minus penetration, then a roll for
        /// deflect / halve / full). Mean of that roll is about 1 - 0.75 * effective armor.</summary>
        public static float ArmorMult(float armor, float pen)
        {
            float a = Mathf.Max(0f, armor - pen);
            if (a <= 1f) return Mathf.Clamp(1f - 0.75f * a, 0.05f, 1f);
            return Mathf.Clamp(0.25f - (a - 1f) * 0.25f, 0.05f, 0.25f);
        }

        /// <summary>Hit chance of `shooter` firing from `from` at a target standing at `to` (cover at `to` counted).
        /// Mirrors ShotReport: shooter accuracy per cell, weapon accuracy at that range, weather, cover, target size.</summary>
        public static float HitChance(Fighter shooter, IntVec3 from, IntVec3 to, float targetSize, Map map, bool withCover = true)
        {
            if (shooter.rangedVerb == null) return 0f;
            float dist = from.DistanceTo(to);
            if (dist > shooter.range || dist < shooter.minRange) return 0f;
            float h = Mathf.Max(Mathf.Pow(shooter.accuracy, dist), 0.0201f);
            try { h *= shooter.rangedVerb.verbProps.GetHitChanceFactor(shooter.rangedVerb.EquipmentSource, dist); } catch { }
            try { h *= map.weatherManager.CurWeatherAccuracyMultiplier; } catch { }
            h *= Mathf.Clamp(0.55f + 0.45f * targetSize, 0.6f, 1.4f);
            if (withCover) h *= 1f - Cover(to, from, map);
            return Mathf.Clamp(h, 0f, 1f);
        }

        public static float Cover(IntVec3 target, IntVec3 shooterLoc, Map map)
        {
            if (target.AdjacentTo8WayOrInside(shooterLoc)) return 0f;
            try { return CoverUtility.CalculateOverallBlockChance(new LocalTargetInfo(target), shooterLoc, map); }
            catch { return 0f; }
        }

        public static bool Los(IntVec3 a, IntVec3 b, Map map) => GenSight.LineOfSight(a, b, map, true);

        /// <summary>Can `shooter` actually fire from `from` at whatever stands on `target`? Uses the game's own shot-line search
        /// (range, minimum range, leaning out around corners, blocking walls), the same check a drafted pawn makes before it shoots.
        /// Plain line of sight disagreed with it near walls: pawns were parked "in cover" behind walls they could not shoot past.</summary>
        public static bool CanShoot(Fighter shooter, IntVec3 from, IntVec3 target, Map map)
        {
            if (shooter.rangedVerb == null) return false;
            float d = from.DistanceTo(target);
            if (d > shooter.range || d < shooter.minRange) return false;
            // The shot-line search is the most expensive call in cell scoring; within one round the answer for the same
            // shooter, cell and target does not change, so it is remembered until the next round (ClearCache).
            var key = (shooter.thing.thingIDNumber, map.cellIndices.CellToIndex(from), map.cellIndices.CellToIndex(target));
            if (shootCache.TryGetValue(key, out bool known)) { cacheHits++; return known; }
            bool ok;
            try { ok = shooter.rangedVerb.TryFindShootLineFromTo(from, new LocalTargetInfo(target), out ShootLine _); }
            catch { ok = Los(from, target, map); }
            shootCache[key] = ok;
            cacheMisses++;
            return ok;
        }

        static readonly Dictionary<(int, int, int), bool> shootCache = new Dictionary<(int, int, int), bool>();
        public static int cacheHits, cacheMisses;
        public static void ClearCache() { shootCache.Clear(); cacheHits = 0; cacheMisses = 0; }

        /// <summary>Expected damage per second `a` (shooting from `from`) deals to `b` standing at `to`.</summary>
        public static float RangedDamageRate(Fighter a, IntVec3 from, Fighter b, IntVec3 to, Map map)
        {
            if (!a.IsRanged) return 0f;
            float hit = HitChance(a, from, to, b.bodySize, map);
            if (hit <= 0f) return 0f;
            return a.rangedDps * hit * ArmorMult(b.ArmorVs(a.rangedArmorStat ?? StatDefOf.ArmorRating_Sharp), a.rangedPen);
        }

        public static float MeleeDamageRate(Fighter a, Fighter b)
        {
            if (a.pawn == null) return 0f;
            return a.meleeDps * ArmorMult(b.armorSharp * 0.6f + b.armorBlunt * 0.4f, a.meleePen);
        }

        /// <summary>A fighter's typical output against an average target, used for the force ratio.</summary>
        public static float NominalDps(Fighter f, float targetArmor)
        {
            float best = 0f;
            if (f.IsRanged)
            {
                float d = Mathf.Min(f.range * 0.7f, 22f);
                float h = Mathf.Max(Mathf.Pow(f.accuracy, d), 0.0201f);
                try { h *= f.rangedVerb.verbProps.GetHitChanceFactor(f.rangedVerb.EquipmentSource, d); } catch { }
                h *= 0.75f; // typical cover
                best = f.rangedDps * h * ArmorMult(targetArmor, f.rangedPen);
            }
            if (f.pawn != null)
            {
                // Melee needs to close the distance; fast fighters (animals) pay little for it.
                float reach = Mathf.Clamp(f.speed / 6f, 0.35f, 1f);
                best = Mathf.Max(best, f.meleeDps * ArmorMult(targetArmor, f.meleePen) * reach);
            }
            return best;
        }
    }
}
