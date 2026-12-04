using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.Tilemaps;

namespace WorldSim
{
    // Draws one field of the WorldGrid onto a Tilemap as a white base tile, colored per cell like the height map:
    // each cell gets a 0-1 level (plant formula, or fieldName between minValue and maxValue) that blends between color stops.
    // The level is also split into tile indexes, which only decide where texture variants replace the base tile.
    // Optional: pigment lightness, biomass shading/opacity, water, ice and dead carbon overlays.
    // Multiple renderers are used by the manager object to draw the filters and game view.
    // Tiles should be RuleTiles (or unlocked Tiles) so each cell keeps its tint when neighbours refresh.
    public class DynamicTileRenderer : MonoBehaviour
    {
        [SerializeField] Tilemap tilemap;
        [SerializeField] string fieldName = "temperature";
        [SerializeField] TileBase baseTile;               // white tile colored per cell. Empty = plain white square

        [Header("Field scale (used when the plant formula is off)")]
        [SerializeField] float minValue = 0f;             // this value or less = level 0
        [SerializeField] float maxValue = 8f;             // this value or more = level 1

        [Header("Colors (blended along the 0-1 level, like the height map)")]
        [SerializeField] GridTextureRenderer.ColorStop[] colorStops =
        {
            new GridTextureRenderer.ColorStop { color = new Color(0.80f, 0.85f, 0.45f), point = 0.0f }, // seedling
            new GridTextureRenderer.ColorStop { color = new Color(0.35f, 0.65f, 0.25f), point = 0.5f }, // healthy
            new GridTextureRenderer.ColorStop { color = new Color(0.10f, 0.35f, 0.12f), point = 1.0f }, // dense
        };
        [SerializeField, Min(0)] int levelColorSteps = 32; // color bands along the level; fewer = fewer redraws. 0 = smooth

        public enum IndexMode { Range, List }

        [System.Serializable]
        public class TileVariant
        {
            public IndexMode drawOver = IndexMode.Range;
            [FormerlySerializedAs("baseIndex")]
            public int firstIndex;                       // Range: first tile index this variant draws over
            public int lastIndex;                        // Range: last tile index (below firstIndex = only firstIndex)
            public int[] indexList;                      // List: every tile index this variant draws over
            [Range(0f, 1f)] public float amount = 0.25f; // share of those cells that use this variant (0.25 = 1 in 4)
            [FormerlySerializedAs("variants")]
            public TileBase[] textures;                  // one is picked per cell. White textures show the colors truest

            public bool DrawsOver(int tileIndex)
            {
                if (drawOver == IndexMode.List)
                    return indexList != null && System.Array.IndexOf(indexList, tileIndex) >= 0;
                return tileIndex >= firstIndex && tileIndex <= Mathf.Max(firstIndex, lastIndex);
            }
        }

        [Header("Texture variants (replace the base tile on chosen tile indexes, first match wins)")]
        [SerializeField, Min(2)] int indexCount = 9;       // tile indexes the level is split into. Plant formula: 0 = no plant
        [SerializeField] TileVariant[] tileVariants;
        [SerializeField] int variantSeed = 1;              // change to reshuffle which cells get variants

        [Header("Pigment lightness (paler pigment = lighter tiles, darker pigment = darker tiles)")]
        [SerializeField] float pigmentNoShift = 0.2f;      // pigment that leaves colors unchanged (matches EnvParams PRef)
        [SerializeField] float pigmentFullShift = 0.94f;   // pigment that gets the full lightness shift (highest tier)
        [SerializeField, Range(0f, 1f)] float fullLightnessShift = 0.3f; // blend toward white at pigmentFullShift (0.3 = 30%). Lower pigment blends toward black

        public enum PlantCombine { WeightedSum, Multiply }
        [Header("Plant formula (level from suitability + biomass instead of fieldName)")]
        [SerializeField] bool usePlantFormula;
        [SerializeField] PlantCombine plantCombine = PlantCombine.WeightedSum; // WeightedSum: weighted average. Multiply: weighted geometric mean
        [SerializeField] string suitabilityField = "suitability";
        [SerializeField, Range(0f, 1f)] float suitabilityWeight = 0.5f;  // weights are relative: only their ratio matters
        [SerializeField, Range(0f, 1f)] float biomassWeight = 0.5f;
        [SerializeField, Range(0f, 1f)] float suitabilityMultiplier = 0.5f; // 0 = off. 1 = level scaled fully by suitability
        [SerializeField, Range(0.1f, 1f)] float biomassCurve = 0.4f;  // below 1 lifts small biomass (0.4: a 0.05 seedling reads as 0.3)
        [SerializeField, Range(0f, 1f)] float minPlantLevel = 0.35f;  // any living plant starts at this level

        [Header("Biomass shading (darker = more biomass)")]
        [SerializeField] bool shadeByBiomass;
        [SerializeField] string biomassField = "biomass";      // also used by the plant formula and biomass opacity
        [SerializeField, Range(0f, 1f)] float shadeWeight = 0.3f; // darkening at full biomass (0.3 = 30% darker), seedlings stay full color

        [Header("Biomass opacity (more opaque = more biomass)")]
        [SerializeField] bool fadeByBiomass;
        [SerializeField] float fadeStartBiomass = 0f;              // at or below this the tile is at its most see-through
        [SerializeField] float fadeFullBiomass = 1f;               // at or above this the tile is fully opaque
        [SerializeField, Range(0f, 1f)] float fadeWeight = 0.5f;   // opacity lost at fadeStartBiomass (0.5 = 50% see-through)

        [Header("Water (blue, deeper shade = more water)")]
        [SerializeField] bool showWater;
        [SerializeField] string waterField = "water";
        [SerializeField] float waterThreshold = 1f;            // at or above this the cell draws as water
        [SerializeField] float deepWaterValue = 3f;            // at or above this the cell is fully deepWaterColor
        [SerializeField] Color shallowWaterColor = new Color(0.55f, 0.75f, 1f);
        [SerializeField] Color deepWaterColor = new Color(0.05f, 0.15f, 0.5f);

        [Header("Water opacity (more opaque = more water)")]
        [SerializeField] bool fadeWater;
        [SerializeField] float waterFadeStartValue = 1f;               // at or below this the water is at waterMinOpacity
        [SerializeField] float waterFadeFullValue = 3f;                // at or above this the water is at waterMaxOpacity
        [SerializeField, Range(0f, 1f)] float waterMinOpacity = 0.3f;
        [SerializeField, Range(0f, 1f)] float waterMaxOpacity = 1f;

        [Header("Ice (white, drawn over water)")]
        [SerializeField] bool showIce;
        [SerializeField] string iceField = "ice";
        [SerializeField] float iceThreshold = 0.05f;           // at or above this the cell draws as ice

        [Header("Optional textures (empty = plain colored square)")]
        [SerializeField] TileBase oceanTile;
        [SerializeField] TileBase iceTile;
        [SerializeField, Min(0)] int colorSteps = 16;          // shading, opacity and water bands; fewer = fewer redraws. 0 = smooth

        [Header("Dead carbon (drawn under the other tiles)")]
        [SerializeField] bool showDeadCarbon;
        [SerializeField] Tilemap deadCarbonTilemap;        // second tilemap on the same Grid
        [SerializeField] TileBase deadCarbonTile;          // empty = plain colored square
        [SerializeField] string deadCarbonField = "deadCarbon";
        [SerializeField] Color deadCarbonColor = new Color(0.35f, 0.25f, 0.15f);
        [SerializeField] float deadCarbonShowAmount = 0.5f;   // tile appears at this amount
        [SerializeField] float deadCarbonFullAmount = 5f;     // at or above this the tile is at max opacity
        [SerializeField, Range(0f, 1f)] float deadCarbonMinOpacity = 0.15f;
        [SerializeField, Range(0f, 1f)] float deadCarbonMaxOpacity = 0.8f;

        const int EmptyIndex = -1;   // no plant: the cell is left empty so the ground shows
        const int OceanIndex = -2;
        const int IceIndex = -3;
        const int RepaintIndex = int.MinValue; // never a real index, so the cell is redrawn
        public string FieldName => fieldName;

        WorldGrid lastGrid;
        UnityEngine.Tilemaps.Tile plainTile; // white square when no texture is set (full name: a "Tile" namespace exists)
        int[] lastTileIndex;     // previously drawn tile index per cell
        Color32[] lastColor;     // previously drawn tint per cell
        Color32[] lastDeadColor; // previously drawn dead carbon tint per cell (all zero = empty)
        float[] cellRoll;        // fixed random 0-1 per cell so variants don't flicker
        float lightnessShift;    // current pigment lightness shift (-1 to 1), set by SetPigment
        Color[] levelColors;     // colorStops sampled at every level band and lightness shifted, rebuilt each Draw
        int[][] variantsForIndex; // per tile index: the variants that can draw over it, in priority order
        readonly List<int> foundVariants = new List<int>();
        readonly List<TileChangeData> changes = new List<TileChangeData>();
        readonly List<TileChangeData> deadChanges = new List<TileChangeData>();

        // Shows or hides this view. Hidden: stops drawing and hides its tilemap. Shown: repaints every cell.
        public void SetShown(bool shown)
        {
            enabled = shown;
            var tilemapRenderer = tilemap.GetComponent<TilemapRenderer>();
            if (tilemapRenderer != null) tilemapRenderer.enabled = shown;
            if (deadCarbonTilemap != null)
            {
                var deadRenderer = deadCarbonTilemap.GetComponent<TilemapRenderer>();
                if (deadRenderer != null) deadRenderer.enabled = shown;
            }
            if (!shown) return;

            if (lastTileIndex != null) System.Array.Fill(lastTileIndex, RepaintIndex); // forget what was drawn so every cell repaints
            // clear dead carbon tiles and cache together so every cell repaints
            if (deadCarbonTilemap != null && lastDeadColor != null)
            {
                deadCarbonTilemap.ClearAllTiles();
                System.Array.Clear(lastDeadColor, 0, lastDeadColor.Length);
            }
            if (lastGrid != null) Draw(lastGrid);
        }

        public void SetField(string newFieldName)
        {
            fieldName = newFieldName;

            // forget what was drawn so every cell repaints with the new field
            if (lastTileIndex != null) System.Array.Fill(lastTileIndex, RepaintIndex);

            if (lastGrid != null) Draw(lastGrid);
        }

        // Lightens or darkens all tile colors by how far pigment is from pigmentNoShift. Takes effect on the next Draw.
        public void SetPigment(float pigment)
        {
            float range = pigmentFullShift - pigmentNoShift;
            float t = range != 0f ? (pigment - pigmentNoShift) / range : 0f;
            lightnessShift = fullLightnessShift * Mathf.Clamp(t, -1f, 1f);
        }

        public void Draw(WorldGrid grid) // public method to update and draw the tilemap using world grid data
        {
            lastGrid = grid;
            if (!enabled) return; // hidden view: don't draw
            float[] values = usePlantFormula ? null : grid.GetField(fieldName); // plant formula sets the level without fieldName
            float[] suitability = usePlantFormula ? grid.GetField(suitabilityField) : null;
            float[] biomass = (usePlantFormula || shadeByBiomass || fadeByBiomass) ? grid.GetField(biomassField) : null;
            float[] ice = showIce ? grid.GetField(iceField) : null;
            // HasField: don't create "water" early as zeros, the plant model seeds it with a start value
            float[] water = showWater && grid.HasField(waterField) ? grid.GetField(waterField) : null;
            float[] dead = showDeadCarbon && deadCarbonTilemap != null && grid.HasField(deadCarbonField) ? grid.GetField(deadCarbonField) : null;

            if (lastColor == null || lastColor.Length != grid.CellCount)
                lastColor = new Color32[grid.CellCount];

            if (lastTileIndex == null || lastTileIndex.Length != grid.CellCount)
            {
                lastTileIndex = new int[grid.CellCount];
                System.Array.Fill(lastTileIndex, RepaintIndex);
            }

            if (cellRoll == null || cellRoll.Length != grid.CellCount)
            {
                var rng = new System.Random(variantSeed);
                cellRoll = new float[grid.CellCount];
                for (int i = 0; i < cellRoll.Length; i++)
                    cellRoll[i] = (float)rng.NextDouble();
            }

            // sorting order is set in the scene: height map < dead carbon < this tilemap
            if (dead != null && (lastDeadColor == null || lastDeadColor.Length != grid.CellCount))
                lastDeadColor = new Color32[grid.CellCount]; // all zero = empty, matching the empty tilemap

            PrepareLevelColors();
            PrepareVariantLookup();
            changes.Clear();
            deadChanges.Clear();

            for (int y = 0; y < grid.Height; y++) // loop through the grid
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    int i = grid.Index(x, y); // convert 2D grid to array index
                    int tileIndex;
                    int variant = -1;         // -1 = base tile
                    Color32 color;
                    if (ice != null && ice[i] >= iceThreshold)
                    {
                        tileIndex = IceIndex;
                        color = Color.white;
                    }
                    else if (water != null && water[i] >= waterThreshold)
                    {
                        tileIndex = OceanIndex;
                        Color waterTint = Color.Lerp(shallowWaterColor, deepWaterColor, Step(Mathf.InverseLerp(waterThreshold, deepWaterValue, water[i])));
                        if (fadeWater) waterTint.a = WaterOpacity(water[i]);
                        color = waterTint;
                    }
                    else
                    {
                        // one Pow per cell, shared by the plant formula and shading
                        float curved = (usePlantFormula || shadeByBiomass) ? CurvedBiomass(biomass[i]) : 0f;

                        if (usePlantFormula && curved <= 0f)
                        {
                            tileIndex = EmptyIndex;
                            color = default;
                        }
                        else
                        {
                            float level = usePlantFormula ? PlantLevel(suitability[i], curved)
                                                          : Mathf.InverseLerp(minValue, maxValue, values[i]);
                            tileIndex = usePlantFormula ? PlantTileIndex(level) : FieldTileIndex(level);
                            variant = FindVariant(tileIndex, i);

                            Color tint = LevelColor(level);
                            if (shadeByBiomass) tint *= Shade(curved);
                            if (fadeByBiomass) tint.a *= Opacity(biomass[i]);
                            color = tint;
                        }
                    }

                    if (dead != null) QueueDeadCarbon(x, y, i, dead[i]);

                    if (tileIndex == lastTileIndex[i] && color.Equals(lastColor[i])) continue; // if unchanged, skip it

                    TileBase tile = tileIndex == EmptyIndex ? null // null clears the cell
                                  : tileIndex == IceIndex ? (iceTile != null ? iceTile : PlainTile())
                                  : tileIndex == OceanIndex ? (oceanTile != null ? oceanTile : PlainTile())
                                  : variant >= 0 ? PickTexture(tileVariants[variant], i)
                                  : (baseTile != null ? baseTile : PlainTile());
                    changes.Add(new TileChangeData(new Vector3Int(x, y, 0), tile, color, Matrix4x4.identity)); // queue only the cells that changed
                    lastTileIndex[i] = tileIndex; // updates recorded tile index for the cell position
                    lastColor[i] = color;
                }
            }

            // one batched tilemap update instead of one SetTile call per cell
            // true = tint even if a tile asset has Lock Color
            if (changes.Count > 0)
                tilemap.SetTiles(changes.ToArray(), true);

            if (deadChanges.Count > 0)
                deadCarbonTilemap.SetTiles(deadChanges.ToArray(), true);
        }

        // Level 0-1 for a living plant, starting at minPlantLevel so a fresh seedling is already visible.
        // Not rounded, so colors blend smoothly between tile indexes.
        float PlantLevel(float suitability, float curvedBiomass)
        {
            float score = PlantScore(Mathf.Clamp01(suitability), curvedBiomass);
            float level = Mathf.Lerp(minPlantLevel, 1f, score);
            return level * Mathf.Lerp(1f, Mathf.Clamp01(suitability), suitabilityMultiplier); // poor land pulls the level down
        }

        // Plant formula: index 0 is no plant, so living plants use 1..indexCount-1
        int PlantTileIndex(float level) => Mathf.Clamp(1 + Mathf.RoundToInt(level * (indexCount - 2)), 1, indexCount - 1);

        // Field: the whole 0-1 level is split evenly across 0..indexCount-1
        int FieldTileIndex(float level) => Mathf.Clamp(Mathf.FloorToInt(level * (indexCount - 1)), 0, indexCount - 1);

        // Combines suitability and biomass into 0-1. Weights are normalized so the result never leaves 0-1.
        float PlantScore(float suitability, float biomass)
        {
            float total = suitabilityWeight + biomassWeight;
            if (total <= 0f) return biomass;
            float ws = suitabilityWeight / total;
            float wb = biomassWeight / total;
            if (plantCombine == PlantCombine.Multiply) // weighted geometric mean: low in either one pulls it down
                return Mathf.Pow(suitability, ws) * Mathf.Pow(biomass, wb);
            return ws * suitability + wb * biomass;      // weighted average
        }

        float CurvedBiomass(float biomass) => Mathf.Pow(Mathf.Clamp01(biomass), biomassCurve);

        Color Shade(float curvedBiomass) // more biomass = darker, capped at shadeWeight
        {
            float b = 1f - shadeWeight * Step(curvedBiomass);
            return new Color(b, b, b, 1f);
        }

        float Opacity(float biomass) // more biomass = more opaque, from (1 - fadeWeight) up to 1
        {
            float t = Step(Mathf.InverseLerp(fadeStartBiomass, fadeFullBiomass, biomass));
            return 1f - fadeWeight * (1f - t);
        }

        float WaterOpacity(float water) // more water = more opaque, from waterMinOpacity up to waterMaxOpacity
        {
            float t = Step(Mathf.InverseLerp(waterFadeStartValue, waterFadeFullValue, water));
            return Mathf.Lerp(waterMinOpacity, waterMaxOpacity, t);
        }

        // snaps a 0-1 blend to colorSteps bands so tiny value drift doesn't repaint the tile
        float Step(float t) => colorSteps > 0 ? Mathf.Round(t * colorSteps) / colorSteps : t;

        // Once per Draw: samples colorStops at every level band and applies the pigment lightness shift,
        // so each cell only looks up its color. Smooth (0 steps) uses 255 bands, finer than a Color32 can show.
        void PrepareLevelColors()
        {
            int bands = levelColorSteps > 0 ? levelColorSteps : 255;
            if (levelColors == null || levelColors.Length != bands + 1)
                levelColors = new Color[bands + 1];

            bool hasStops = colorStops != null && colorStops.Length > 0;
            for (int b = 0; b <= bands; b++)
            {
                Color c = hasStops ? GridTextureRenderer.EvaluateGradient(colorStops, (float)b / bands) : Color.white;
                levelColors[b] = ShiftLightness(c, lightnessShift);
            }
        }

        Color LevelColor(float level) => levelColors[Mathf.RoundToInt(Mathf.Clamp01(level) * (levelColors.Length - 1))];

        // Positive shift blends toward white, negative toward black. Hue and alpha are kept.
        static Color ShiftLightness(Color c, float shift)
        {
            Color target = shift > 0f ? Color.white : Color.black;
            Color shifted = Color.Lerp(c, target, Mathf.Abs(shift));
            shifted.a = c.a;
            return shifted;
        }

        // Index of the first variant that draws over tileIndex and was rolled for this cell, or -1 for the base tile.
        int FindVariant(int tileIndex, int cell)
        {
            foreach (int v in variantsForIndex[tileIndex])
            {
                TileVariant variant = tileVariants[v];
                if (cellRoll[cell] < variant.amount && PickTexture(variant, cell) != null) return v;
            }
            return -1;
        }

        // Once per Draw: lists which variants can draw over each tile index, so each cell
        // only checks those instead of every variant.
        void PrepareVariantLookup()
        {
            if (variantsForIndex == null || variantsForIndex.Length != indexCount)
                variantsForIndex = new int[indexCount][];

            for (int tileIndex = 0; tileIndex < indexCount; tileIndex++)
            {
                foundVariants.Clear();
                for (int v = 0; tileVariants != null && v < tileVariants.Length; v++)
                {
                    TileVariant variant = tileVariants[v];
                    bool hasTextures = variant != null && variant.textures != null && variant.textures.Length > 0;
                    if (hasTextures && variant.DrawsOver(tileIndex)) foundVariants.Add(v);
                }
                variantsForIndex[tileIndex] = foundVariants.ToArray();
            }
        }

        // The same texture is picked for a cell every time, so variants don't flicker.
        TileBase PickTexture(TileVariant variant, int cell)
        {
            int pick = Mathf.FloorToInt(cellRoll[cell] / variant.amount * variant.textures.Length);
            return variant.textures[Mathf.Min(pick, variant.textures.Length - 1)];
        }

        // Dead carbon shows once it reaches deadCarbonShowAmount, getting more opaque up to
        // deadCarbonMaxOpacity at deadCarbonFullAmount. Only cells whose opacity changed are queued.
        void QueueDeadCarbon(int x, int y, int i, float deadAmount)
        {
            float alpha = 0f;
            if (deadAmount >= deadCarbonShowAmount)
            {
                float t = Step(Mathf.InverseLerp(deadCarbonShowAmount, deadCarbonFullAmount, deadAmount));
                alpha = Mathf.Lerp(deadCarbonMinOpacity, deadCarbonMaxOpacity, t);
            }

            Color c = deadCarbonColor;
            c.a = alpha;
            Color32 color = alpha > 0f ? (Color32)c : default; // empty = all zero
            if (color.Equals(lastDeadColor[i])) return; // unchanged, skip it
            lastDeadColor[i] = color;

            TileBase tile = alpha > 0f ? (deadCarbonTile != null ? deadCarbonTile : PlainTile()) : null; // null clears the cell
            deadChanges.Add(new TileChangeData(new Vector3Int(x, y, 0), tile, color, Matrix4x4.identity));
        }

        TileBase PlainTile()
        {
            if (plainTile == null)
            {
                Texture2D tex = Texture2D.whiteTexture;
                float pixelsPerUnit = tex.width / tilemap.layoutGrid.cellSize.x; // sprite fills one cell
                plainTile = ScriptableObject.CreateInstance<UnityEngine.Tilemaps.Tile>();
                plainTile.flags = TileFlags.None; // unlocked color so the tint stays when a neighbouring RuleTile refreshes it
                plainTile.sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), pixelsPerUnit);
            }
            return plainTile;
        }
    }
}
