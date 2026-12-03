using UnityEngine;
using UnityEngine.Tilemaps;

namespace WorldSim
{
    // Draws one field of the WorldGrid onto a Tilemap, using each cell's value as the tile index.
    // Optional: plant formula (suitability + biomass), biomass shading, water and ice overlays.
    // mutiple will be used in the manager object to draw the filters and gameview
    public class GridTilemapRenderer : MonoBehaviour
    {
        [SerializeField] Tilemap tilemap;
        [SerializeField] string fieldName = "temperature";
        [SerializeField] TileBase[] tileSet;        // index 0 = empty. fieldName values are used as the tile index (0 = tileSet[0])

        public enum PlantCombine { WeightedSum, Multiply }
        [Header("Plant formula (picks the tile from suitability + biomass instead of fieldName)")]
        [SerializeField] bool usePlantFormula;
        [SerializeField] PlantCombine plantCombine = PlantCombine.WeightedSum; // WeightedSum: weighted average. Multiply: weighted geometric mean
        [SerializeField] string suitabilityField = "suitability";
        [SerializeField, Range(0f, 1f)] float suitabilityWeight = 0.5f;  // weights are relative: only their ratio matters
        [SerializeField, Range(0f, 1f)] float biomassWeight = 0.5f;
        [SerializeField, Range(0f, 1f)] float suitabilityMultiplier = 0.5f; // 0 = off. 1 = tile level scaled fully by suitability
        [SerializeField, Range(0.1f, 1f)] float biomassCurve = 0.4f;  // below 1 lifts small biomass (0.4: a 0.05 seedling reads as 0.3)
        [SerializeField, Range(0f, 1f)] float minPlantLevel = 0.35f;  // any living plant starts this far up the tileset

        [Header("Biomass shading (darker = more biomass)")]
        [SerializeField] bool shadeByBiomass;
        [SerializeField] string biomassField = "biomass";      // also used by the plant formula
        [SerializeField, Range(0f, 1f)] float shadeWeight = 0.3f; // darkening at full biomass (0.3 = 30% darker), seedlings stay full color

        [Header("Water (blue, deeper shade = more water)")]
        [SerializeField] bool showWater;
        [SerializeField] string waterField = "water";
        [SerializeField] float waterThreshold = 1f;            // at or above this the cell draws as water
        [SerializeField] float deepWaterValue = 3f;            // at or above this the cell is fully deepWaterColor
        [SerializeField] Color shallowWaterColor = new Color(0.55f, 0.75f, 1f);
        [SerializeField] Color deepWaterColor = new Color(0.05f, 0.15f, 0.5f);

        [Header("Ice (white, drawn over water)")]
        [SerializeField] bool showIce;
        [SerializeField] string iceField = "ice";
        [SerializeField] float iceThreshold = 0.05f;           // at or above this the cell draws as ice

        [Header("Optional textures (empty = plain colored square)")]
        [SerializeField] TileBase oceanTile;
        [SerializeField] TileBase iceTile;
        [SerializeField, Min(0)] int colorSteps = 16;          // shade bands; fewer = fewer redraws. 0 = smooth

        [System.Serializable]
        public class TileVariant
        {
            public int baseIndex;                          // which tileSet index gets variants
            public TileBase[] variants;                    // one is picked per cell
            [Range(0f, 1f)] public float amount = 0.25f;   // share of those cells that use a variant (0.25 = 1 in 4)
        }

        [Header("Tile variants (swap some cells of a base tile for a variant)")]
        [SerializeField] TileVariant[] tileVariants;
        [SerializeField] int variantSeed = 1;              // change to reshuffle which cells get variants

        [Header("Dead carbon (drawn under the other tiles where no plants grow)")]
        [SerializeField] bool showDeadCarbon;
        [SerializeField] Tilemap deadCarbonTilemap;        // second tilemap on the same Grid
        [SerializeField] TileBase deadCarbonTile;          // empty = plain colored square
        [SerializeField] string deadCarbonField = "deadCarbon";
        [SerializeField] Color deadCarbonColor = new Color(0.35f, 0.25f, 0.15f);
        [SerializeField] float deadCarbonShowAmount = 0.5f;   // tile appears at this amount
        [SerializeField] float deadCarbonFullAmount = 5f;     // at or above this the tile is at max opacity
        [SerializeField, Range(0f, 1f)] float deadCarbonMinOpacity = 0.15f;
        [SerializeField, Range(0f, 1f)] float deadCarbonMaxOpacity = 0.8f;

        const int OceanIndex = -2;
        const int IceIndex = -3;
        Color32[] lastColor;    // previously drawn tint per cell
        UnityEngine.Tilemaps.Tile plainTile;      // white square used for water/ice when no texture is set
        WorldGrid lastGrid;
        public string FieldName => fieldName;
        public TileBase[] TileSet => tileSet;
        int[] lastTileIndex; // previously drawn tile indices
        readonly System.Collections.Generic.List<TileChangeData> changes = new System.Collections.Generic.List<TileChangeData>();
        float[] cellRoll;        // fixed random 0-1 per cell so variants don't flicker
        Color32[] lastDeadColor; // previously drawn dead carbon tint per cell (all zero = empty)
        int[] tinted;            // pass number each cell was last re-tinted in
        int tintPass;
        readonly System.Collections.Generic.List<TileChangeData> deadChanges = new System.Collections.Generic.List<TileChangeData>();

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

            if (lastTileIndex != null)
            {
                for (int i = 0; i < lastTileIndex.Length; i++)
                    lastTileIndex[i] = -1;
            }
            if (lastGrid != null) Draw(lastGrid);
        }

        public void SetField(string newFieldName, TileBase[] newTileSet = null)
        {
            fieldName = newFieldName;
            if (newTileSet != null && newTileSet.Length > 0) tileSet = newTileSet; // empty = keep the current tileset

            // forget what was drawn so every cell repaints with the new field and tileset
            if (lastTileIndex != null)
            {
                for (int i = 0; i < lastTileIndex.Length; i++)
                    lastTileIndex[i] = -1;
            }

            if (lastGrid != null) Draw(lastGrid);
        }
        public void Draw(WorldGrid grid) // public method to update and draw the tilemap using world grid data
        {
            lastGrid = grid;
            if (!enabled) return; // hidden view: don't draw
            float[] values = grid.GetField(fieldName);
            float[] suitability = usePlantFormula ? grid.GetField(suitabilityField) : null;
            float[] biomass = (usePlantFormula || shadeByBiomass) ? grid.GetField(biomassField) : null;
            float[] ice = showIce ? grid.GetField(iceField) : null;
            // HasField: don't create "water" early as zeros, the plant model seeds it with a start value
            float[] water = showWater && grid.HasField(waterField) ? grid.GetField(waterField) : null;
            float[] dead = showDeadCarbon && deadCarbonTilemap != null && grid.HasField(deadCarbonField) ? grid.GetField(deadCarbonField) : null;
            float[] plants = dead != null && grid.HasField(biomassField) ? grid.GetField(biomassField) : null;

            if (lastColor == null || lastColor.Length != grid.CellCount)
                lastColor = new Color32[grid.CellCount];

            if (lastTileIndex == null)
            {
                lastTileIndex = new int[grid.CellCount];
                for (int i = 0; i < lastTileIndex.Length; i++)
                    lastTileIndex[i] = -1;
            }

            if (cellRoll == null || cellRoll.Length != grid.CellCount)
            {
                var rng = new System.Random(variantSeed);
                cellRoll = new float[grid.CellCount];
                for (int i = 0; i < cellRoll.Length; i++)
                    cellRoll[i] = (float)rng.NextDouble();
                tinted = new int[grid.CellCount];
            }

            if (dead != null && (lastDeadColor == null || lastDeadColor.Length != grid.CellCount))
            {
                lastDeadColor = new Color32[grid.CellCount]; // all zero = empty, matching the empty tilemap

                // one time: keep the dead carbon tilemap one step under this renderer's tilemap
                var mainRenderer = tilemap.GetComponent<TilemapRenderer>();
                var deadRenderer = deadCarbonTilemap.GetComponent<TilemapRenderer>();
                if (mainRenderer != null && deadRenderer != null)
                {
                    deadRenderer.sortingLayerID = mainRenderer.sortingLayerID;
                    deadRenderer.sortingOrder = mainRenderer.sortingOrder - 1;
                }
            }

            changes.Clear();
            deadChanges.Clear();

            for (int y = 0; y < grid.Height; y++) // loop through the grid
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    int i = grid.Index(x, y); // convert 2D grid to array index
                    int tileIndex;
                    Color32 color;
                    if (ice != null && ice[i] >= iceThreshold)
                    {
                        tileIndex = IceIndex;
                        color = Color.white;
                    }
                    else if (water != null && water[i] >= waterThreshold)
                    {
                        tileIndex = OceanIndex;
                        color = Color.Lerp(shallowWaterColor, deepWaterColor, Step(Mathf.InverseLerp(waterThreshold, deepWaterValue, water[i])));
                    }
                    else
                    {
                        tileIndex = usePlantFormula ? PlantTileIndex(suitability[i], biomass[i]) : ValueToTileIndex(values[i]);
                        color = shadeByBiomass ? Shade(biomass[i]) : Color.white;
                    }

                    if (dead != null) QueueDeadCarbon(x, y, i, tileIndex < 0, dead[i], plants); // tileIndex < 0 = water/ice on top

                    if (tileIndex == lastTileIndex[i] && color.Equals(lastColor[i])) continue; // if unchanged, skip it

                    TileBase tile = tileIndex == IceIndex ? (iceTile != null ? iceTile : PlainTile())
                                  : tileIndex == OceanIndex ? (oceanTile != null ? oceanTile : PlainTile())
                                  : PickTile(tileIndex, i);
                    changes.Add(new TileChangeData(new Vector3Int(x, y, 0), tile, color, Matrix4x4.identity)); // queue only the cells that changed
                    lastTileIndex[i] = tileIndex; // updates recorded tile index for the cell position
                    lastColor[i] = color;
                }
            }

            // one batched tilemap update instead of one SetTile call per cell
            if (changes.Count > 0)
            {
                tilemap.SetTiles(changes.ToArray(), true); // true = tint even though tiles have Lock Color
                Retint(tilemap, changes, lastColor, grid);
            }

            if (deadChanges.Count > 0)
            {
                deadCarbonTilemap.SetTiles(deadChanges.ToArray(), true); // true = tint even though tiles have Lock Color
                if (deadCarbonTile != null) Retint(deadCarbonTilemap, deadChanges, lastDeadColor, grid); // the plain square doesn't refresh neighbours
            }
        }

        int ValueToTileIndex(float value) // the field value is the tile index (plantGrowth 0-8 -> tileSet[0-8])
        {
            return Mathf.Clamp(Mathf.FloorToInt(value), 0, tileSet.Length - 1);
        }

        // 0 = no plant (tileSet[0]). Any living plant gets tileSet[1..last], starting at minPlantLevel
        // so a fresh seedling is already a solid, visible tile.
        int PlantTileIndex(float suitability, float biomass)
        {
            if (biomass <= 0f || tileSet.Length < 2) return 0;
            float score = PlantScore(Mathf.Clamp01(suitability), CurvedBiomass(biomass));
            float level = Mathf.Lerp(minPlantLevel, 1f, score);
            level *= Mathf.Lerp(1f, Mathf.Clamp01(suitability), suitabilityMultiplier); // poor land pulls the tile down
            return Mathf.Clamp(1 + Mathf.RoundToInt(level * (tileSet.Length - 2)), 1, tileSet.Length - 1);
        }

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

        Color Shade(float biomass) // more biomass = darker, capped at shadeWeight
        {
            float b = 1f - shadeWeight * Step(CurvedBiomass(biomass));
            return new Color(b, b, b, 1f);
        }

        // snaps a 0-1 blend to colorSteps bands so tiny value drift doesn't repaint the tile
        float Step(float t) => colorSteps > 0 ? Mathf.Round(t * colorSteps) / colorSteps : t;

        // Returns tileSet[tileIndex], or one of its variants for a fixed share of cells.
        // Only called for cells that changed, so this adds no work to unchanged cells.
        TileBase PickTile(int tileIndex, int cell)
        {
            if (tileVariants != null)
            {
                foreach (TileVariant v in tileVariants)
                {
                    if (v.baseIndex != tileIndex || v.variants == null || v.variants.Length == 0) continue;
                    if (cellRoll[cell] < v.amount)
                    {
                        int pick = Mathf.FloorToInt(cellRoll[cell] / v.amount * v.variants.Length);
                        TileBase chosen = v.variants[Mathf.Min(pick, v.variants.Length - 1)];
                        if (chosen != null) return chosen;
                    }
                }
            }
            return tileSet[tileIndex];
        }

        // Dead carbon shows where there are no plants and no water/ice on top, once it reaches deadCarbonShowAmount,
        // getting more opaque up to deadCarbonMaxOpacity at deadCarbonFullAmount. Only cells whose opacity changed are queued.
        void QueueDeadCarbon(int x, int y, int i, bool covered, float deadAmount, float[] plants)
        {
            float alpha = 0f;
            bool noPlant = plants == null || plants[i] <= 0f;
            if (!covered && noPlant && deadAmount >= deadCarbonShowAmount)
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

        // AutoTiles refresh their 8 neighbours when set, which resets their tint.
        // Re-tint the changed cells and their neighbours from the saved colors, each cell once.
        void Retint(Tilemap map, System.Collections.Generic.List<TileChangeData> changed, Color32[] colors, WorldGrid grid)
        {
            tintPass++;
            foreach (TileChangeData change in changed)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int x = change.position.x + dx, y = change.position.y + dy;
                        if (x < 0 || x >= grid.Width || y < 0 || y >= grid.Height) continue;
                        int i = grid.Index(x, y);
                        if (colors[i].a == 0 || tinted[i] == tintPass) continue; // empty, or already re-tinted
                        tinted[i] = tintPass;
                        var pos = new Vector3Int(x, y, 0);
                        map.SetTileFlags(pos, TileFlags.None);
                        map.SetColor(pos, colors[i]);
                    }
                }
            }
        }

        TileBase PlainTile()
        {
            if (plainTile == null)
            {
                Texture2D tex = Texture2D.whiteTexture;
                float pixelsPerUnit = tex.width / tilemap.layoutGrid.cellSize.x; // sprite fills one cell
                plainTile = ScriptableObject.CreateInstance<UnityEngine.Tilemaps.Tile>();
                plainTile.flags = TileFlags.None; // unlocked color: a neighbour refreshing can't reset the tint to white
                plainTile.sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), pixelsPerUnit);
            }
            return plainTile;
        }
    }
}
