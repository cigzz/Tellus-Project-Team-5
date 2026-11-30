using UnityEngine;

namespace WorldSim
{
    // Shared terrain helpers used by the water and albedo systems.
    //
    // "heightNorm" is the heightmap remapped to 0 (lowest tile on the planet) .. 1 (highest tile),
    // so tuning values don't depend on the min/max heights chosen in WorldBootstrap.
    public static class TerrainFields
    {
        public const string HeightNorm = "heightNorm";

        // Builds "heightNorm" from "height" once and returns it. Safe to call from several systems.
        // A flat or missing heightmap gives 0.5 everywhere so nothing divides by zero.
        public static float[] GetNormalizedHeight(WorldGrid grid)
        {
            if (grid.HasField(HeightNorm)) return grid.GetField(HeightNorm);

            float[] height = grid.GetField("height");
            float[] norm = grid.GetField(HeightNorm);

            float min = float.MaxValue, max = float.MinValue;
            for (int i = 0; i < grid.CellCount; i++)
            {
                if (height[i] < min) min = height[i];
                if (height[i] > max) max = height[i];
            }

            float range = max - min;
            for (int i = 0; i < grid.CellCount; i++)
                norm[i] = range > 1e-5f ? (height[i] - min) / range : 0.5f;

            return norm;
        }

        // Air cools with altitude. Water and albedo use this "surface" temperature so peaks
        // freeze and snow over even though TemperatureSystem itself has no altitude term.
        public static float SurfaceTemperature(float airTemperature, float heightNorm, float lapse)
            => airTemperature - lapse * heightNorm;

        // 0 when x <= a, 1 when x >= b, linear in between.
        public static float Ramp(float x, float a, float b) => Mathf.Clamp01((x - a) / (b - a));

        // A fixed 0..1 noise field (two octaves of Perlin), built once and cached on the grid under `name`.
        // Used to break up uniformity: patchy soils for water, patchy rock/soil colour for albedo.
        //   patchSize = rough width of one blob in tiles. seed = any number; different seeds give unrelated patterns.
        // The map wraps left-right, so the noise is blended across the seam to avoid a visible line at x = 0.
        public static float[] GetNoise(WorldGrid grid, string name, float patchSize, int seed)
        {
            if (grid.HasField(name)) return grid.GetField(name);

            float[] field = grid.GetField(name);
            float f = 1f / Mathf.Max(patchSize, 1f);
            float ox = 17.3f + seed * 131.7f, oy = 41.9f + seed * 71.3f;
            float min = float.MaxValue, max = float.MinValue;

            for (int y = 0; y < grid.Height; y++)
                for (int x = 0; x < grid.Width; x++)
                {
                    float wrapBlend = (float)x / grid.Width;
                    float n = Mathf.Lerp(Octaves(x, y, f, ox, oy), Octaves(x - grid.Width, y, f, ox, oy), wrapBlend);
                    field[grid.Index(x, y)] = n;
                    if (n < min) min = n;
                    if (n > max) max = n;
                }

            // Stretch to the full 0..1 range so "variation" settings mean the same thing on any map.
            float range = Mathf.Max(max - min, 1e-5f);
            for (int i = 0; i < grid.CellCount; i++) field[i] = (field[i] - min) / range;
            return field;
        }

        static float Octaves(float x, float y, float f, float ox, float oy)
            => 0.7f * Mathf.PerlinNoise(x * f + ox, y * f + oy)
             + 0.3f * Mathf.PerlinNoise(x * f * 3f + oy, y * f * 3f + ox);
    }
}