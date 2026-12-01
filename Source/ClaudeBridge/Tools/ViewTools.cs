using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace ClaudeBridge
{
    /// <summary>
    /// Pictures of map areas, returned to Claude as images. Default: a CPU drawing of the map data (no GPU read-back,
    /// which crashed RimWorld 1.7's Vulkan engine). Optional camera mode uses the engine's own file screenshot.
    /// Also camera control for the player.
    /// </summary>
    public static partial class Tools
    {
        static IEnumerable<Tool> ViewTools()
        {
            yield return new Tool
            {
                Name = "screenshot",
                Description = "Return a picture of a map area as an image. mode=map (default, always safe): a top-down drawing of the real map " +
                              "data, 1 cell = N pixels, in true material colours: terrain and floors, walls and furniture in their stuff colour " +
                              "(lighter strip = the side the furniture faces), doors, roofs (darker), zones, plants, items, pawns, blueprints, " +
                              "fog (player mode). Grid lines every 10 cells. mode=camera: the game's own rendered view via its file screenshot; " +
                              "on RimWorld 1.7's Vulkan engine GPU read-back crashed the game once, so camera mode needs allow_risky=true " +
                              "(save first). Max 160x160 cells.",
                InputSchema = Schema.Of(
                    Schema.Enum("mode", "map (default) or camera", false, "map", "camera"),
                    Schema.Int("x", "West edge (min x)"), Schema.Int("z", "South edge (min z)"),
                    Schema.Int("width", "Width in cells (default 40)"), Schema.Int("height", "Height in cells (default 30)"),
                    Schema.Int("max_pixels", "Longest side of the image in pixels (default 1024, max 2048)"),
                    Schema.Bool("grid", "Draw lines every 10 cells (default true)"),
                    Schema.Bool("allow_risky", "camera mode: accept the crash risk on the Vulkan engine"),
                    Schema.Bool("show_ui", "camera mode: keep the game UI visible (default false)")),
                RunsOnMainThread = false,
                Handler = Screenshot
            };

            yield return new Tool
            {
                Name = "focus_camera",
                Description = "Move the player's camera to a cell (and optionally zoom), e.g. to show the user something.",
                InputSchema = Schema.Of(Schema.Int("x", "x", true), Schema.Int("z", "z", true),
                                        Schema.Num("zoom", "View size: 11 (close) to 60 (far); default unchanged")),
                Handler = a =>
                {
                    Map map = Util.Map();
                    IntVec3 c = Util.ReadCell(a);
                    CameraJumper.TryJump(new GlobalTargetInfo(c, map));
                    if (a.Has("zoom")) CameraState.SetSize(Find.CameraDriver, Mathf.Clamp(a.Float("zoom"), 11f, 60f));
                    return "Camera at " + Util.Cell(c);
                }
            };
        }

        /// <summary>True when the game runs on the Waylith (Vulkan) engine of RimWorld 1.7 rather than Unity.</summary>
        static bool? waylith;
        static bool OnWaylith
        {
            get
            {
                if (waylith == null)
                    waylith = AppDomain.CurrentDomain.GetAssemblies().Any(x => x.GetName().Name.StartsWith("Waylith", StringComparison.OrdinalIgnoreCase));
                return waylith.Value;
            }
        }

        static object Screenshot(Args a)
        {
            string mode = a.Str("mode", "map");
            int maxPixels = Math.Max(128, Math.Min(2048, a.Int("max_pixels", 1024)));
            bool grid = a.Bool("grid", true);

            CellRect rect = default;
            MapPicture pic = null;
            MainThread.Invoke(() =>
            {
                Map map = Util.Map();
                int w = Math.Max(5, Math.Min(160, a.Int("width", 40)));
                int h = Math.Max(5, Math.Min(160, a.Int("height", 30)));
                IntVec3 center = ColonyCenter(map);
                int x0 = a.Has("x") ? a.Int("x") : center.x - w / 2;
                int z0 = a.Has("z") ? a.Int("z") : center.z - h / 2;
                rect = new CellRect(x0, z0, w, h).ClipInsideMap(map);
                if (mode != "camera") pic = MapPicture.Draw(map, rect, maxPixels, grid);
                return true;
            });

            if (mode != "camera")
            {
                return new ToolImage
                {
                    Png = Png.Encode(pic.Rgb, pic.Width, pic.Height),
                    Text = "Map drawing of x " + rect.minX + ".." + rect.maxX + " (left→right), z " + rect.minZ + ".." + rect.maxZ +
                           " (bottom→top), " + pic.Scale + " px per cell, " + pic.Width + "x" + pic.Height + " px." +
                           (grid ? " Bright lines mark x and z divisible by 10." : "") + " " + MapPicture.Legend
                };
            }

            if (OnWaylith && !a.Bool("allow_risky", false))
                throw new ToolException("Camera mode reads the rendered frame back from the GPU; on RimWorld 1.7's Vulkan engine this " +
                    "crashed the game (VK_ERROR_DEVICE_LOST). Use mode=map, or save the game and pass allow_risky=true.");

            var job = new CaptureJob { rect = rect, showUi = a.Bool("show_ui", false) };
            MainThread.Invoke(() =>
            {
                if (MainThread.Instance == null) throw new ToolException("Bridge main-thread object missing");
                MainThread.Instance.StartCoroutine(CaptureRoutine(job));
                return true;
            });
            if (!job.done.WaitOne(30000))
                throw new ToolException("Camera screenshot timed out. RimWorld may be minimized or not rendering.");
            if (job.error != null) throw new ToolException("Camera screenshot failed: " + job.error);
            return new ToolImage
            {
                Png = job.png,
                Text = "Camera view centred on x " + rect.minX + ".." + rect.maxX + ", z " + rect.minZ + ".." + rect.maxZ +
                       " (whole game window, the area fills the height or width)."
            };
        }

        class CaptureJob
        {
            public CellRect rect;
            public bool showUi;
            public byte[] png;
            public string error;
            public readonly ManualResetEvent done = new ManualResetEvent(false);
        }

        /// <summary>Camera mode: point the camera, hide the UI, and let the engine write its own screenshot file
        /// (UnityEngine.ScreenCapture.CaptureScreenshot, found by reflection). No ReadPixels.</summary>
        static IEnumerator CaptureRoutine(CaptureJob job)
        {
            CameraState saved = null;
            bool toggledUi = false;
            string path = Path.Combine(GenFilePaths.SaveDataFolderPath, "ClaudeBridgeShot.png");
            try
            {
                saved = CameraState.Save(Find.CameraDriver);
                float aspect = Screen.width / (float)Math.Max(1, Screen.height);
                float half = Math.Max(job.rect.Height / 2f + 1f, (job.rect.Width / 2f + 1f) / aspect);
                var center = new Vector3((job.rect.minX + job.rect.maxX + 1) / 2f, 0f, (job.rect.minZ + job.rect.maxZ + 1) / 2f);
                CameraState.Apply(Find.CameraDriver, center, Mathf.Max(half, 2f));
                if (!job.showUi) toggledUi = ScreenshotMode.SetActive(true);
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception e) { job.error = "setup: " + e.Message; }

            if (job.error == null)
            {
                for (int i = 0; i < 3; i++) yield return null;
                try
                {
                    Type sc = FindType("UnityEngine.ScreenCapture");
                    MethodInfo cap = sc?.GetMethod("CaptureScreenshot", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
                    if (cap == null) throw new Exception("ScreenCapture.CaptureScreenshot not available");
                    cap.Invoke(null, new object[] { path });
                }
                catch (Exception e) { job.error = "capture: " + (e.InnerException ?? e).Message; }

                long lastLen = -1;
                for (int i = 0; i < 600 && job.error == null; i++)
                {
                    yield return null;
                    long len = File.Exists(path) ? new FileInfo(path).Length : 0;
                    if (len > 0 && len == lastLen) break;
                    lastLen = len;
                }
            }

            try
            {
                if (toggledUi) ScreenshotMode.SetActive(false);
                if (saved != null) saved.Restore(Find.CameraDriver);
                if (job.error == null)
                {
                    if (!File.Exists(path)) job.error = "the engine wrote no screenshot file";
                    else job.png = File.ReadAllBytes(path);
                }
            }
            catch (Exception e) { job.error = job.error ?? "reading file: " + e.Message; }
            job.done.Set();
        }

        static Type FindType(string fullName)
        {
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = asm.GetType(fullName, false);
                if (t != null) return t;
            }
            return null;
        }

        /// <summary>CPU drawing of map data into an RGB buffer (top row = highest z). No GPU work at all.</summary>
        class MapPicture
        {
            public byte[] Rgb;
            public int Width, Height, Scale;
            CellRect rect;

            public const string Legend =
                "Legend: terrain and floors in their real colours (water blue, soil brown); darker = roofed; walls = solid cells in " +
                "their material colour; furniture = inset blocks with a light strip on the side they face; doors = cell with a dark " +
                "centre bar; trees = dark green discs, crops = green dots, wild berries/healroot = purple dots; items = small amber " +
                "squares; colonists = blue discs, hostiles = red, colony animals = orange, wild animals = tan; blueprints = cyan " +
                "outline, frames = cyan fill; stockpile zones = yellow tint, growing zones = green tint; fog = near-black.";

            static readonly Color32 Fog = new Color32(18, 18, 22, 255);

            public static MapPicture Draw(Map map, CellRect rect, int maxPixels, bool grid)
            {
                int s = Mathf.Clamp(maxPixels / Math.Max(rect.Width, rect.Height), 3, 32);
                var p = new MapPicture { rect = rect, Scale = s, Width = rect.Width * s, Height = rect.Height * s };
                p.Rgb = new byte[p.Width * p.Height * 3];
                bool seeAll = Policy.DevMode;

                // 1. terrain, roof shade, zone tint
                foreach (IntVec3 c in rect)
                {
                    Color32 col = TerrainColor(map.terrainGrid.TerrainAt(c));
                    RoofDef roof = map.roofGrid.RoofAt(c);
                    if (roof != null) col = Mul(col, roof.isThickRoof ? 0.6f : 0.82f);
                    Zone zone = map.zoneManager.ZoneAt(c);
                    if (zone is Zone_Stockpile) col = Mix(col, new Color32(230, 200, 60, 255), 0.25f);
                    else if (zone is Zone_Growing) col = Mix(col, new Color32(60, 200, 60, 255), 0.2f);
                    p.Fill(c.x, c.z, 1, 1, 0, col);
                }

                // 2. things, in layers: plants, buildings, items, blueprints, pawns
                var seen = new HashSet<int>();
                var buildings = new List<Thing>();
                var items = new List<Thing>();
                var pawns = new List<Pawn>();
                foreach (IntVec3 c in rect)
                    foreach (Thing t in map.thingGrid.ThingsListAtFast(c))
                    {
                        if (!seen.Add(t.thingIDNumber)) continue;
                        if (t is Plant plant) p.DrawPlant(plant);
                        else if (t is Pawn pawn) pawns.Add(pawn);
                        else if (t.def.category == ThingCategory.Building || t is Blueprint || t is Frame) buildings.Add(t);
                        else if (t.def.category == ThingCategory.Item) items.Add(t);
                    }
                // walls/rock before furniture, frames/blueprints last
                foreach (Thing t in buildings.OrderBy(t => t is Blueprint || t is Frame ? 2 : IsSolid(t) ? 0 : 1))
                    p.DrawBuilding(map, t);
                foreach (Thing t in items)
                {
                    int i = Math.Max(1, s * 3 / 10);
                    p.Fill(t.Position.x, t.Position.z, 1, 1, i, new Color32(235, 190, 70, 255));
                }
                foreach (Pawn pw in pawns) p.DrawPawn(pw);

                // 3. cell lines (when big enough), 10-cell grid
                if (s >= 8)
                    for (int x = 0; x < p.Width; x += s) p.VLine(x, 0.12f, new Color32(0, 0, 0, 255));
                if (s >= 8)
                    for (int y = 0; y < p.Height; y += s) p.HLine(y, 0.12f, new Color32(0, 0, 0, 255));
                if (grid)
                {
                    for (int cx = rect.minX; cx <= rect.maxX + 1; cx++)
                        if (cx % 10 == 0) p.VLine(Math.Min(p.Width - 1, (cx - rect.minX) * s), 0.45f, new Color32(255, 255, 255, 255));
                    for (int cz = rect.minZ; cz <= rect.maxZ + 1; cz++)
                        if (cz % 10 == 0) p.HLine(Math.Max(0, Math.Min(p.Height - 1, (rect.maxZ + 1 - cz) * s)), 0.45f, new Color32(255, 255, 255, 255));
                }

                // 4. fog of war hides everything under it in player mode
                if (!seeAll)
                    foreach (IntVec3 c in rect)
                        if (c.Fogged(map)) p.Fill(c.x, c.z, 1, 1, 0, Fog);
                return p;
            }

            static bool IsSolid(Thing t) =>
                t.def.passability == Traversability.Impassable && t.def.fillPercent >= 0.99f && t.def.size.x == 1 && t.def.size.z == 1;

            void DrawBuilding(Map map, Thing t)
            {
                int s = Scale;
                CellRect occ = t.OccupiedRect();
                Color32 col = ToC32(SafeColor(t));
                if (t is Blueprint || t is Frame)
                {
                    var cyan = new Color32(90, 200, 255, 255);
                    if (t is Frame) FillRect(occ, Math.Max(1, s / 6), Mix(col, cyan, 0.6f), 1f);
                    OutlineRect(occ, Math.Max(1, s / 6), cyan, Math.Max(1, s / 8));
                    return;
                }
                if (t.def.building != null && t.def.building.isNaturalRock)
                {
                    FillRect(occ, 0, Mul(col, 0.7f), 1f);
                    return;
                }
                if (t is Building_Door)
                {
                    FillRect(occ, 0, Mul(col, 0.9f), 1f);
                    bool eastWest = WallAt(map, t.Position + IntVec3.East) || WallAt(map, t.Position + IntVec3.West);
                    int bar = Math.Max(1, s / 5);
                    int px = (t.Position.x - rect.minX) * s, py = (rect.maxZ - t.Position.z) * s;
                    if (eastWest) PutBox(px, py + (s - bar) / 2, s, bar, Mul(col, 0.45f), 1f);
                    else PutBox(px + (s - bar) / 2, py, bar, s, Mul(col, 0.45f), 1f);
                    return;
                }
                if (IsSolid(t))
                {
                    FillRect(occ, 0, Mul(col, 0.78f), 1f);
                    return;
                }
                // furniture and other buildings: inset block, dark edge, light strip on the facing side
                int inset = Math.Max(1, s / 7);
                if (t.def.fillPercent < 0.3f && t.def.passability != Traversability.Impassable && occ.Area == 1) inset = Math.Max(1, s / 4);
                FillRect(occ, inset, col, 1f);
                OutlineRect(occ, inset, Mul(col, 0.55f), 1);
                if (t.def.rotatable)
                {
                    int x0 = (occ.minX - rect.minX) * s + inset, x1 = (occ.maxX + 1 - rect.minX) * s - inset;
                    int y0 = (rect.maxZ - occ.maxZ) * s + inset, y1 = (rect.maxZ + 1 - occ.minZ) * s - inset;
                    int k = Math.Max(1, s / 5);
                    Color32 hi = Mix(col, new Color32(255, 255, 255, 255), 0.6f);
                    switch (t.Rotation.AsInt)
                    {
                        case 0: PutBox(x0, y0, x1 - x0, k, hi, 1f); break;          // north = top
                        case 1: PutBox(x1 - k, y0, k, y1 - y0, hi, 1f); break;      // east = right
                        case 2: PutBox(x0, y1 - k, x1 - x0, k, hi, 1f); break;      // south = bottom
                        default: PutBox(x0, y0, k, y1 - y0, hi, 1f); break;         // west = left
                    }
                }
            }

            static bool WallAt(Map map, IntVec3 c)
            {
                if (!c.InBounds(map)) return false;
                Building b = c.GetEdifice(map);
                return b != null && !(b is Building_Door) && b.def.passability == Traversability.Impassable;
            }

            void DrawPlant(Plant plant)
            {
                int s = Scale;
                IntVec3 c = plant.Position;
                PlantProperties pp = plant.def.plant;
                if (pp == null) return;
                if (pp.IsTree)
                {
                    float g = Mathf.Clamp(plant.Growth, 0.3f, 1f);
                    Disc(c, 0.48f * g, new Color32(34, 92, 38, 255), new Color32(20, 60, 25, 255));
                }
                else if (pp.Sowable && plant.Map?.zoneManager.ZoneAt(c) is Zone_Growing)
                    Disc(c, 0.2f + 0.2f * plant.Growth, new Color32(110, 190, 60, 255), new Color32(70, 140, 40, 255));
                else if (pp.Harvestable && plant.def.plant.harvestedThingDef != null && plant.def.plant.harvestedThingDef.IsIngestible)
                    Disc(c, 0.22f, new Color32(160, 100, 200, 255), new Color32(110, 60, 150, 255));
                else
                {
                    // grass and bushes: tint the ground a little
                    int px = (c.x - rect.minX) * s, py = (rect.maxZ - c.z) * s;
                    PutBox(px, py, s, s, new Color32(90, 140, 60, 255), pp.IsTree ? 0.5f : 0.22f);
                }
            }

            void DrawPawn(Pawn p)
            {
                Color32 col, edge = new Color32(255, 255, 255, 255);
                if (p.Faction == Faction.OfPlayer && p.RaceProps.Humanlike) col = new Color32(60, 140, 255, 255);
                else if (p.HostileTo(Faction.OfPlayer)) col = new Color32(230, 40, 40, 255);
                else if (p.Faction == Faction.OfPlayer) col = new Color32(255, 160, 50, 255);
                else if (p.RaceProps.Animal) { col = new Color32(200, 160, 110, 255); edge = new Color32(90, 70, 50, 255); }
                else col = new Color32(220, 220, 220, 255);
                Disc(p.Position, 0.38f, col, edge);
            }

            // --- colours -------------------------------------------------------------------------------------------

            static readonly Dictionary<TerrainDef, Color32> terrainCache = new Dictionary<TerrainDef, Color32>();

            static Color32 TerrainColor(TerrainDef t)
            {
                if (t == null) return new Color32(0, 0, 0, 255);
                if (terrainCache.TryGetValue(t, out Color32 c)) return c;
                c = ComputeTerrainColor(t);
                terrainCache[t] = c;
                return c;
            }

            static Color32 ComputeTerrainColor(TerrainDef t)
            {
                string n = t.defName ?? "";
                bool Has(string k) => n.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0;
                if (t.IsWater || Has("Water"))
                    return Has("Deep") || Has("Ocean") ? new Color32(30, 60, 125, 255) : new Color32(70, 115, 175, 255);
                if (Has("Ice")) return new Color32(200, 225, 240, 255);
                if (Has("Lava")) return new Color32(220, 80, 20, 255);
                // built floors: colour of the material they cost
                if (t.costList != null)
                    foreach (ThingDefCountClass cost in t.costList)
                        if (cost.thingDef?.stuffProps != null)
                        {
                            Color32 m = ToC32(cost.thingDef.stuffProps.color);
                            return Has("Fine") ? Mix(m, new Color32(255, 255, 255, 255), 0.1f) : m;
                        }
                // natural stone: Granite_Rough, Marble_Smooth...
                int us = n.IndexOf('_');
                if (us > 0)
                {
                    ThingDef rock = DefDatabase<ThingDef>.GetNamedSilentFail(n.Substring(0, us));
                    if (rock?.graphicData != null)
                        return Mul(ToC32(rock.graphicData.color), Has("Smooth") ? 0.95f : 0.78f);
                }
                if (Has("Concrete")) return new Color32(165, 165, 160, 255);
                if (Has("Paved") || Has("Asphalt")) return new Color32(90, 90, 90, 255);
                if (Has("Wood")) return new Color32(150, 105, 60, 255);
                if (Has("Sand")) return new Color32(205, 185, 135, 255);
                if (Has("Gravel")) return new Color32(140, 132, 120, 255);
                if (Has("Mud")) return new Color32(90, 70, 50, 255);
                if (Has("Marsh")) return new Color32(85, 98, 62, 255);
                if (Has("Rich")) return new Color32(78, 58, 38, 255);
                if (Has("Soil") || Has("Dirt")) return new Color32(112, 86, 60, 255);
                if (Has("Moss") || Has("Lichen")) return new Color32(95, 115, 70, 255);
                if (Has("Snow")) return new Color32(235, 240, 245, 255);
                if (t.fertility > 0.5f) return new Color32(112, 86, 60, 255);
                return new Color32(130, 125, 115, 255);
            }

            static Color SafeColor(Thing t)
            {
                try { return t.DrawColor; }
                catch { return t.Stuff?.stuffProps?.color ?? Color.gray; }
            }

            static Color32 ToC32(Color c) =>
                new Color32((byte)Mathf.Clamp(c.r * 255f, 0, 255), (byte)Mathf.Clamp(c.g * 255f, 0, 255), (byte)Mathf.Clamp(c.b * 255f, 0, 255), 255);
            static Color32 Mul(Color32 c, float f) =>
                new Color32((byte)Mathf.Clamp(c.r * f, 0, 255), (byte)Mathf.Clamp(c.g * f, 0, 255), (byte)Mathf.Clamp(c.b * f, 0, 255), 255);
            static Color32 Mix(Color32 a, Color32 b, float t) =>
                new Color32((byte)(a.r + (b.r - a.r) * t), (byte)(a.g + (b.g - a.g) * t), (byte)(a.b + (b.b - a.b) * t), 255);

            // --- pixel helpers (image y grows downward; cell z grows upward) ---------------------------------------

            void Put(int x, int y, Color32 c, float alpha)
            {
                if (x < 0 || y < 0 || x >= Width || y >= Height) return;
                int i = (y * Width + x) * 3;
                if (alpha >= 1f) { Rgb[i] = c.r; Rgb[i + 1] = c.g; Rgb[i + 2] = c.b; return; }
                Rgb[i] = (byte)(Rgb[i] + (c.r - Rgb[i]) * alpha);
                Rgb[i + 1] = (byte)(Rgb[i + 1] + (c.g - Rgb[i + 1]) * alpha);
                Rgb[i + 2] = (byte)(Rgb[i + 2] + (c.b - Rgb[i + 2]) * alpha);
            }

            void PutBox(int x, int y, int w, int h, Color32 c, float alpha)
            {
                for (int yy = y; yy < y + h; yy++)
                    for (int xx = x; xx < x + w; xx++) Put(xx, yy, c, alpha);
            }

            void Fill(int cx, int cz, int cw, int ch, int inset, Color32 c) =>
                FillRect(new CellRect(cx, cz, cw, ch), inset, c, 1f);

            void FillRect(CellRect r, int inset, Color32 c, float alpha)
            {
                int x0 = (r.minX - rect.minX) * Scale + inset, x1 = (r.maxX + 1 - rect.minX) * Scale - inset;
                int y0 = (rect.maxZ - r.maxZ) * Scale + inset, y1 = (rect.maxZ + 1 - r.minZ) * Scale - inset;
                PutBox(x0, y0, x1 - x0, y1 - y0, c, alpha);
            }

            void OutlineRect(CellRect r, int inset, Color32 c, int thick)
            {
                int x0 = (r.minX - rect.minX) * Scale + inset, x1 = (r.maxX + 1 - rect.minX) * Scale - inset;
                int y0 = (rect.maxZ - r.maxZ) * Scale + inset, y1 = (rect.maxZ + 1 - r.minZ) * Scale - inset;
                PutBox(x0, y0, x1 - x0, thick, c, 1f);
                PutBox(x0, y1 - thick, x1 - x0, thick, c, 1f);
                PutBox(x0, y0, thick, y1 - y0, c, 1f);
                PutBox(x1 - thick, y0, thick, y1 - y0, c, 1f);
            }

            void Disc(IntVec3 c, float radiusCells, Color32 fill, Color32 edge)
            {
                float cx = (c.x - rect.minX + 0.5f) * Scale, cy = (rect.maxZ - c.z + 0.5f) * Scale;
                float r = Math.Max(1f, radiusCells * Scale), r2 = r * r, e2 = (r - Math.Max(1f, Scale / 10f)) * (r - Math.Max(1f, Scale / 10f));
                for (int y = (int)(cy - r); y <= (int)(cy + r); y++)
                    for (int x = (int)(cx - r); x <= (int)(cx + r); x++)
                    {
                        float dx = x + 0.5f - cx, dy = y + 0.5f - cy, d2 = dx * dx + dy * dy;
                        if (d2 <= r2) Put(x, y, d2 >= e2 ? edge : fill, 1f);
                    }
            }

            void VLine(int x, float alpha, Color32 c) { for (int y = 0; y < Height; y++) Put(x, y, c, alpha); }
            void HLine(int y, float alpha, Color32 c) { for (int x = 0; x < Width; x++) Put(x, y, c, alpha); }
        }

        /// <summary>Minimal PNG writer (RGB8, zlib via DeflateStream) so no engine image API is needed.</summary>
        static class Png
        {
            public static byte[] Encode(byte[] rgb, int w, int h)
            {
                var raw = new byte[(w * 3 + 1) * h];
                for (int y = 0; y < h; y++)
                {
                    raw[y * (w * 3 + 1)] = 0;
                    Buffer.BlockCopy(rgb, y * w * 3, raw, y * (w * 3 + 1) + 1, w * 3);
                }
                byte[] deflated;
                using (var ms = new MemoryStream())
                {
                    using (var ds = new DeflateStream(ms, System.IO.Compression.CompressionLevel.Fastest, true)) ds.Write(raw, 0, raw.Length);
                    deflated = ms.ToArray();
                }
                var z = new MemoryStream();
                z.WriteByte(0x78); z.WriteByte(0x01);
                z.Write(deflated, 0, deflated.Length);
                uint ad = Adler32(raw);
                z.WriteByte((byte)(ad >> 24)); z.WriteByte((byte)(ad >> 16)); z.WriteByte((byte)(ad >> 8)); z.WriteByte((byte)ad);

                var png = new MemoryStream();
                png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);
                var ihdr = new byte[13];
                WriteBE(ihdr, 0, (uint)w); WriteBE(ihdr, 4, (uint)h);
                ihdr[8] = 8; ihdr[9] = 2; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
                Chunk(png, "IHDR", ihdr);
                Chunk(png, "IDAT", z.ToArray());
                Chunk(png, "IEND", new byte[0]);
                return png.ToArray();
            }

            static void Chunk(Stream s, string type, byte[] data)
            {
                var len = new byte[4]; WriteBE(len, 0, (uint)data.Length); s.Write(len, 0, 4);
                byte[] t = System.Text.Encoding.ASCII.GetBytes(type);
                s.Write(t, 0, 4); s.Write(data, 0, data.Length);
                uint crc = Crc(t, 0xFFFFFFFFu); crc = Crc(data, crc) ^ 0xFFFFFFFFu;
                var cb = new byte[4]; WriteBE(cb, 0, crc); s.Write(cb, 0, 4);
            }

            static void WriteBE(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

            static uint[] table;
            static uint Crc(byte[] data, uint crc)
            {
                if (table == null)
                {
                    var tb = new uint[256];
                    for (uint n = 0; n < 256; n++)
                    {
                        uint c = n;
                        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                        tb[n] = c;
                    }
                    table = tb;
                }
                foreach (byte b in data) crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
                return crc;
            }

            static uint Adler32(byte[] data)
            {
                uint a = 1, b = 0;
                foreach (byte d in data) { a = (a + d) % 65521; b = (b + a) % 65521; }
                return (b << 16) | a;
            }
        }

        /// <summary>
        /// Camera position/zoom save and restore. CameraDriver keeps these in private fields whose names have
        /// been stable for years (rootPos, rootSize, desiredSize); reflection keeps this compiling if they change.
        /// </summary>
        class CameraState
        {
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            object rootPos, rootSize, desiredSize;

            public static CameraState Save(CameraDriver d)
            {
                var s = new CameraState();
                s.rootPos = typeof(CameraDriver).GetField("rootPos", F)?.GetValue(d);
                s.rootSize = typeof(CameraDriver).GetField("rootSize", F)?.GetValue(d);
                s.desiredSize = typeof(CameraDriver).GetField("desiredSize", F)?.GetValue(d);
                return s;
            }

            public void Restore(CameraDriver d)
            {
                if (rootPos is Vector3 pos && rootSize is float size) Apply(d, pos, size);
                if (desiredSize != null) typeof(CameraDriver).GetField("desiredSize", F)?.SetValue(d, desiredSize);
            }

            public static void Apply(CameraDriver d, Vector3 pos, float size)
            {
                MethodInfo set = typeof(CameraDriver).GetMethod("SetRootPosAndSize", F, null, new[] { typeof(Vector3), typeof(float) }, null);
                if (set != null) set.Invoke(d, new object[] { pos, size });
                else
                {
                    typeof(CameraDriver).GetField("rootPos", F)?.SetValue(d, pos);
                    typeof(CameraDriver).GetField("rootSize", F)?.SetValue(d, size);
                }
                typeof(CameraDriver).GetField("desiredSize", F)?.SetValue(d, size);
                typeof(CameraDriver).GetField("velocity", F)?.SetValue(d, Vector3.zero);
                // Push the new position to the Unity camera now (CameraDriver.Update applies it).
                typeof(CameraDriver).GetMethod("Update", F, null, Type.EmptyTypes, null)?.Invoke(d, null);
            }

            public static void SetSize(CameraDriver d, float size)
            {
                typeof(CameraDriver).GetField("rootSize", F)?.SetValue(d, size);
                typeof(CameraDriver).GetField("desiredSize", F)?.SetValue(d, size);
            }
        }

        /// <summary>RimWorld's screenshot mode (hides the UI), reached by reflection to stay version-tolerant.</summary>
        static class ScreenshotMode
        {
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            /// <returns>true if the state was changed (so the caller should change it back).</returns>
            public static bool SetActive(bool active)
            {
                object root = Find.UIRoot;
                object handler = root?.GetType().GetField("screenshotMode", F)?.GetValue(root);
                if (handler == null) return false;
                PropertyInfo prop = handler.GetType().GetProperty("Active", F);
                bool current = prop != null && (bool)prop.GetValue(handler, null);
                if (current == active) return false;
                MethodInfo toggle = handler.GetType().GetMethod("ToggleActive", F);
                if (toggle == null) return false;
                toggle.Invoke(handler, null);
                return true;
            }
        }
    }
}
