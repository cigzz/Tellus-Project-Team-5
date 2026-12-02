using System;
using UnityEngine;

namespace WorldSim
{
    // Tuning for the water cycle. Shown in the WorldBootstrap Inspector under "Water cycle".
    // Starting values, not playtested calibration.
    [Serializable]
    public class WaterParams
    {
        [Header("Difficulty")]
        [Tooltip("Scales evaporation and drought strength. 0.5 = gentle, 1 = normal, 1.5+ = harsh.")]
        [Range(0f, 2f)] public float Difficulty = 1f;

        [Header("Air capacity (warm air holds more vapour)")]
        public float CapacityAt15C = 0.45f;   // humidity the air can hold at 15 deg C
        public float CapacityGrowth = 0.06f;  // per deg C (~doubles every 11.5 deg C)
        public float CapacityMin = 0.04f;
        public float CapacityMax = 1.0f;

        [Header("Evaporation")]
        public float EvapGrowth = 0.05f;      // evaporation speeds up this much per deg C above 15
        public float EvapMaxBoost = 4f;       // cap on that speed-up
        public float FrozenEvapFactor = 0.15f;// evaporation multiplier at or below 0 deg C (also how fast ice sublimates)

        [Header("Rain, snow and ice")]
        public float OverflowRain = 0.35f;    // share of vapour above capacity that falls each tick
        public float IceRate = 0.05f;         // share of water frozen (below 0) or ice melted (above 0) per tick, at 10 deg C past freezing
        [Tooltip("Glacier flow: share of the ice difference between two tiles moved per tick once the ice is thick. Keep <= 0.25.")]
        public float IceFlow = 0.05f;
        [Tooltip("Ice thickness at which flow reaches full IceFlow speed. Thinner ice flows proportionally slower.")]
        public float IceFlowFullAt = 1.5f;

        [Header("Runoff (water flows downhill)")]
        public float RunoffRate = 0.2f;       // keep <= 0.25 so 4 neighbours can't overshoot
        public float WaterDepthScale = 4f;    // height units one unit of water fills (pooled water levels out)
        public float SoilRetention = 0.3f;    // average water the soil holds against runoff

        [Header("Variety (breaks up uniform water)")]
        [Tooltip("How different soils are from tile to tile. 0 = every tile the same, 1 = some hold almost nothing, others double.")]
        [Range(0f, 1f)] public float SoilVariation = 0.8f;
        [Tooltip("Size of soil patches in tiles.")]
        public float SoilPatchSize = 12f;
        [Tooltip("How patchy rain is. 0 = the same everywhere, 1 = some areas get none while storms get double.")]
        [Range(0f, 1f)] public float RainPatchiness = 0.7f;
        [Tooltip("Size of storm systems in tiles.")]
        public float StormSize = 30f;
        [Tooltip("Tiles per tick that storm systems drift east.")]
        public float WindSpeed = 0.05f;
        [Tooltip("How uneven the starting water is (total stays the same).")]
        [Range(0f, 1f)] public float StartWaterVariation = 0.7f;

        [Header("Global effects")]
        [Tooltip("Planet-wide warming from water vapour: deg C per ln(mean humidity / reference).")]
        public float VapourGreenhouse = 3f;
        public float VapourReference = 0.10f;
        [Tooltip("deg C per unit of water evaporated (cooling) or condensed (warming) on a tile.")]
        public float LatentHeat = 6f;
        [Tooltip("How much a drought phase cuts rain planet-wide (0 = never, 0.6 = rain drops 60% at the worst).")]
        public float DroughtAmplitude = 0.35f;
        public int DroughtPeriodTicks = 1200;
    }

    // Planet-wide water numbers, refreshed every tick. Read by HUDs and the advisor via WaterSystem.Latest.
    public struct WaterStats
    {
        public float SurfaceWater, Vapour, Ice; // planet totals
        public float Total => SurfaceWater + Vapour + Ice;
        public float MeanHumidity;
        public float IceCoverage;       // share of tiles with meaningful ice
        public float WetCoverage;       // share of tiles with pooled water (above 1.0)
        public float DryCoverage;       // share of tiles that are nearly dry (below 0.1)
        public float VapourWarming;     // deg C currently added planet-wide by water vapour
        public float RainMultiplier;    // 1 = normal, below 1 = drought
    }

    // Water cycle. Every tick:
    //   1. Global: mean humidity -> vapour greenhouse warming; drought cycle -> rain multiplier.
    //   2. Per tile: evaporation (+ transpiration), rain or snow, freeze / melt, latent heat.
    //   3. Runoff: free water flows to lower neighbours, so basins pool and slopes dry.
    //   4. Surface water seeps sideways a little (env.DW).
    //   5. Glacier flow: thick ice spreads toward thinner neighbours.
    //
    // Temperatures come straight from the "temperature" field. TemperatureSystem already makes high ground colder
    // and adds the vapour greenhouse, so this system does neither.
    //
    // Where the variety comes from (so the water map isn't a flat wash):
    //   - "soil": a fixed noise pattern. Sandy tiles (low soil) hold little and dry quickly; clay tiles (high soil)
    //     hold more and evaporate slower.
    //   - "storms": a second noise pattern that drifts east over time and scales rain, so wet and dry bands move across the map.
    //   - Starting water is scattered by the soil pattern (total unchanged), so the first minutes already look uneven.
    //   - Terrain: runoff fills basins and drains peaks.
    //
    // Water is conserved: surface water + humidity + ice stays constant. Only heat is added or removed.
    public class WaterSystem : ITickSystem
    {
        const string SoilField = "soil";
        const string StormField = "storms";
        const float MaxRunoffShare = 0.5f; // most of a tile's free water that can leave in one tick

        readonly PlantModel model;
        readonly WaterParams p;

        readonly int[] neighbours = new int[4];   // scratch for Runoff
        readonly float[] drops = new float[4];
        float[] iceDelta;                         // scratch for IceFlow, allocated on first use

        public WaterStats Stats { get; private set; }
        public static WaterStats Latest { get; private set; }

        public WaterSystem(PlantModel model, WaterParams parameters = null)
        {
            this.model = model;
            p = parameters ?? new WaterParams();
        }

        // Most vapour air at this temperature can hold.
        public float Capacity(float temperature)
            => Mathf.Clamp(p.CapacityAt15C * Mathf.Exp(p.CapacityGrowth * (temperature - 15f)), p.CapacityMin, p.CapacityMax);

        public void Tick(WorldGrid grid, int tickNumber)
        {
            EnvParams env = model.Env;
            PlantTraits traits = model.Traits;

            float[] temperature = grid.GetField("temperature");
            float[] water = grid.GetField("water");
            float[] humidity = grid.GetField("humidity");
            float[] biomass = grid.GetField("biomass");
            float[] ice = grid.GetField("ice");

            bool firstTick = !grid.HasField(SoilField);
            float[] soil = TerrainFields.GetNoise(grid, SoilField, p.SoilPatchSize, 1);
            float[] storms = TerrainFields.GetNoise(grid, StormField, p.StormSize, 2);
            if (firstTick) ScatterStartingWater(grid, water, soil);

            // ---- 1. global state
            float meanHumidity = 0f;
            for (int i = 0; i < grid.CellCount; i++) meanHumidity += humidity[i];
            meanHumidity /= grid.CellCount;

            // TemperatureSystem adds this to every tile's target temperature (read from WaterSystem.Latest).
            float vapourWarming = p.VapourGreenhouse * Mathf.Log(Mathf.Max(meanHumidity, 0.005f) / p.VapourReference);
            float rainMult = DroughtMultiplier(tickNumber);
            int stormShift = Mathf.FloorToInt(tickNumber * p.WindSpeed);

            // ---- 2. local exchange
            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    int i = grid.Index(x, y);
                    float soilHere = Centered(soil[i], p.SoilVariation);                  // 1 +- variation
                    float stormHere = Centered(storms[grid.Index(Wrap(x - stormShift, grid.Width), y)], p.RainPatchiness);

                    float temp = temperature[i];
                    float cap = Capacity(temp);
                    float h = humidity[i], w = water[i], ic = ice[i], b = biomass[i];
                    float deficit = Mathf.Clamp01(1f - h / cap); // dry air pulls water up, saturated air doesn't

                    // Evaporation: grows with warmth, slowed by clay soil and cut by up to 40% under full leaf cover.
                    // Transpiration: plants draw water up through their leaves, so it scales with leaf area.
                    // Ice sublimates at the same rate; below 0 deg C the boost already carries FrozenEvapFactor.
                    float boost = Mathf.Min(Mathf.Exp(p.EvapGrowth * (temp - 15f)), p.EvapMaxBoost);
                    if (temp <= 0f) boost *= p.FrozenEvapFactor;
                    float evapRate = env.Ke * p.Difficulty * boost * deficit / soilHere;
                    float evaporation = evapRate * (1f - 0.4f * traits.GroundCover(b)) * w;
                    float transpiration = env.Kt * traits.Transpiration * traits.LeafArea(b) * w * deficit;
                    float lift = Mathf.Min(evaporation + transpiration, w);
                    float sublimate = Mathf.Min(evapRate * ic, ic);

                    // Rain: drizzle that grows as air nears saturation + downpour of anything above capacity, scaled by storms and drought.
                    float drizzle = env.Kr * h * Mathf.Min(h / cap, 2f);
                    float overflow = p.OverflowRain * Mathf.Max(0f, h - cap);
                    float rain = Mathf.Min((drizzle + overflow) * rainMult * stormHere, h);

                    h += lift + sublimate - rain;
                    w -= lift;
                    ic -= sublimate;
                    if (temp < 0f) ic += rain; else w += rain; // snow below freezing

                    // Freeze or melt, faster the further from 0 deg C.
                    float change = p.IceRate * TerrainFields.Ramp(Mathf.Abs(temp), 0f, 10f);
                    if (temp < 0f) { float f = change * w; w -= f; ic += f; }
                    else { float m = change * ic; ic -= m; w += m; }

                    // Latent heat: evaporating cools the tile, condensing warms it.
                    temperature[i] += p.LatentHeat * (rain - lift - sublimate);

                    water[i] = Mathf.Max(w, 0f);
                    humidity[i] = Mathf.Max(h, 0f);
                    ice[i] = Mathf.Max(ic, 0f);
                }

            // ---- 3. runoff, 4. lateral seepage, 5. glacier flow
            Runoff(grid, water, soil);
            FieldOps.Diffuse(grid, "water", env.DW);
            IceFlow(grid, ice);

            Stats = CollectStats(grid, meanHumidity, vapourWarming, rainMult);
            Latest = Stats;
        }

        // 0..1 noise -> a multiplier centred on 1: 1 - variation .. 1 + variation (never quite 0).
        static float Centered(float noise01, float variation) => Mathf.Max(0.05f, 1f + variation * (2f * noise01 - 1f));

        static int Wrap(int x, int width) => ((x % width) + width) % width;

        // Re-spreads the starting water by the soil pattern without changing the planet's total.
        void ScatterStartingWater(WorldGrid grid, float[] water, float[] soil)
        {
            float before = 0f, after = 0f;
            for (int i = 0; i < grid.CellCount; i++)
            {
                before += water[i];
                water[i] *= Centered(soil[i], p.StartWaterVariation);
                after += water[i];
            }
            if (after <= 0f) return;
            float k = before / after;
            for (int i = 0; i < grid.CellCount; i++) water[i] *= k;
        }

        // Smooth planet-wide wet/dry cycle. 1 = normal rain.
        float DroughtMultiplier(int tick)
        {
            if (p.DroughtPeriodTicks <= 0 || p.DroughtAmplitude <= 0f) return 1f;
            float dryness = 0.5f * (1f + Mathf.Sin(2f * Mathf.PI * tick / p.DroughtPeriodTicks)); // 0 .. 1
            return 1f - Mathf.Clamp01(p.DroughtAmplitude * p.Difficulty) * dryness;
        }

        // Each tile sends its free water (above what its soil holds) to lower neighbours, in proportion to the drop
        // in water-surface level (terrain height + water depth). Flows are collected first, then applied, so tile
        // order doesn't matter, and every amount removed from one tile is added to another.
        void Runoff(WorldGrid grid, float[] water, float[] soil)
        {
            if (p.RunoffRate <= 0f) return;

            float[] height = grid.GetField("height");
            float[] next = grid.GetNextField("water");
            Array.Copy(water, next, grid.CellCount);

            float depthScale = Mathf.Max(p.WaterDepthScale, 1e-3f);
            int[] nb = neighbours;
            float[] drop = drops;

            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    int i = grid.Index(x, y);
                    float w = water[i];
                    float free = w - p.SoilRetention * Centered(soil[i], p.SoilVariation);
                    if (free <= 1e-6f) continue;

                    float level = height[i] + w * depthScale;
                    nb[0] = grid.Left(x, y); nb[1] = grid.Right(x, y); nb[2] = grid.Up(x, y); nb[3] = grid.Down(x, y);

                    float total = 0f;
                    for (int k = 0; k < 4; k++)
                    {
                        // At the poles Up/Down return the tile itself: drop is 0, so nothing flows.
                        float d = level - (height[nb[k]] + water[nb[k]] * depthScale);
                        drop[k] = d > 0f ? p.RunoffRate * d / (2f * depthScale) : 0f;
                        total += drop[k];
                    }
                    if (total <= 0f) continue;

                    float scale = Mathf.Min(1f, free * MaxRunoffShare / total);
                    for (int k = 0; k < 4; k++)
                    {
                        if (drop[k] <= 0f) continue;
                        float m = drop[k] * scale;
                        next[i] -= m;
                        next[nb[k]] += m;
                    }
                }

            grid.SwapField("water");
        }

        // Glacier flow: ice moves from thicker to thinner neighbours. Speed scales with the shared thickness of
        // each pair, so thin frost barely moves while thick sheets spread outward toward warmer tiles and melt.
        // Each edge is handled once and the amount leaving one tile is added to the other, so water is conserved.
        void IceFlow(WorldGrid grid, float[] ice)
        {
            if (p.IceFlow <= 0f) return;
            if (iceDelta == null || iceDelta.Length != grid.CellCount) iceDelta = new float[grid.CellCount];
            Array.Clear(iceDelta, 0, iceDelta.Length);

            float rate = Mathf.Min(p.IceFlow, 0.25f);   // 4 neighbours: above 0.25 a tile could overshoot
            float fullAt = Mathf.Max(p.IceFlowFullAt, 1e-3f);

            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    int i = grid.Index(x, y);
                    Exchange(i, grid.Right(x, y));
                    int up = grid.Up(x, y);
                    if (up != i) Exchange(i, up);       // top row clamps to itself: no edge
                }

            for (int i = 0; i < grid.CellCount; i++) ice[i] = Mathf.Max(ice[i] + iceDelta[i], 0f);

            void Exchange(int a, int b)
            {
                float diff = ice[a] - ice[b];
                if (diff == 0f) return;
                float thickness = Mathf.Clamp01(0.5f * (ice[a] + ice[b]) / fullAt);
                float flow = rate * thickness * diff;
                iceDelta[a] -= flow;
                iceDelta[b] += flow;
            }
        }

        WaterStats CollectStats(WorldGrid grid, float meanHumidity, float vapourWarming, float rainMult)
        {
            float[] water = grid.GetField("water");
            float[] humidity = grid.GetField("humidity");
            float[] ice = grid.GetField("ice");

            var s = new WaterStats { MeanHumidity = meanHumidity, VapourWarming = vapourWarming, RainMultiplier = rainMult };
            int iced = 0, wet = 0, dry = 0;
            for (int i = 0; i < grid.CellCount; i++)
            {
                s.SurfaceWater += water[i];
                s.Vapour += humidity[i];
                s.Ice += ice[i];
                if (ice[i] > 0.05f) iced++;
                if (water[i] > 1f) wet++;
                else if (water[i] < 0.1f) dry++;
            }
            float inv = 1f / grid.CellCount;
            s.IceCoverage = iced * inv;
            s.WetCoverage = wet * inv;
            s.DryCoverage = dry * inv;
            return s;
        }
    }
}
