using System;
using UnityEngine;

namespace WorldSim
{
    // Tuning for surface albedo. Shown in the WorldBootstrap Inspector under "Albedo".
    [Serializable]
    public class AlbedoParams
    {
        [Header("Terrain (from the heightmap)")]
        [Tooltip("Albedo of the lowest ground on the planet (dark, damp lowland soil).")]
        public float LowlandAlbedo = 0.14f;
        [Tooltip("Albedo of the highest ground on the planet (bare, bright rock).")]
        public float HighlandAlbedo = 0.40f;
        [Tooltip("1 = linear with height. >1 keeps most land dark and brightens only the peaks. <1 brightens earlier.")]
        public float HeightCurve = 1.2f;

        [Header("Variety (breaks up uniform ground)")]
        [Tooltip("Albedo added or removed by patches of darker soil and brighter rock/sand. 0 = smooth height gradient only.")]
        [Range(0f, 0.2f)] public float TerrainVariation = 0.07f;
        [Tooltip("Size of those patches in tiles.")]
        public float PatchSize = 12f;

        [Header("Surface water darkens the ground")]
        public float WaterAlbedo = 0.06f;
        public float WetFrom = 0.4f;        // water amount where darkening starts
        public float WetFull = 1.5f;        // water amount where the tile reads as open water
        [Tooltip("Most of the ground albedo that pooled water can replace. 1 = flooded tiles look exactly like open water.")]
        [Range(0f, 1f)] public float MaxWaterCover = 0.8f;

        [Header("Ice and snow brighten it (global ice-albedo feedback)")]
        public float IceAlbedo = 0.55f;
        [Tooltip("Ice amount that fully covers an average tile. Bright, wind-scoured patches need more; sheltered dark ones less. Low values mean runaway ice ages.")]
        public float IceFull = 1.5f;
        [Tooltip("Share of the snow and ice albedo hidden where leaves fully cover the ground (dense canopy pokes through snow).")]
        [Range(0f, 1f)] public float CanopyHidesSnow = 0.5f;

        [Header("Limits")]
        public float MinAlbedo = 0.04f;     // the top limit is EnvParams.AMax
    }

    // Replaces the flat-A0 AlbedoSystem in PlantSystems.cs.
    //
    //   base   = lerp(Lowland, Highland, heightNorm ^ HeightCurve) + TerrainVariation * (2 * patch - 1)
    //   wet    = lerp(base, WaterAlbedo, MaxWaterCover * wetness)                  pooled water darkens basins
    //   plants = wet + Ka * (pigmentation - PRef) * cover                         cover = PlantTraits.GroundCover(B)
    //   final  = lerp(plants, IceAlbedo, snowCover * (1 - CanopyHidesSnow * cover))
    //
    // "patch" is a fixed noise pattern, so neighbouring tiles at the same height still differ, and snow settles
    // unevenly (less on the bright exposed patches, more in the darker sheltered ones).
    // cover saturates toward 1, so a bigger canopy reaches its full albedo effect (and hides snow) at a lower biomass.
    //
    // Call Initialize() BEFORE PlantModel.InitGrid so starting temperatures use the terrain albedo.
    public class TerrainAlbedoSystem : ITickSystem
    {
        public const string BaseAlbedoField = "baseAlbedo";
        const string PatchField = "albedoPatches";

        readonly PlantModel model;
        readonly AlbedoParams p;

        public TerrainAlbedoSystem(PlantModel model, AlbedoParams parameters = null)
        {
            this.model = model;
            p = parameters ?? new AlbedoParams();
        }

        // Builds the static terrain albedo and seeds the live "albedo" field with it.
        public static void Initialize(WorldGrid grid, AlbedoParams p, float maxAlbedo = 0.9f)
        {
            p ??= new AlbedoParams();
            float[] hNorm = TerrainFields.GetNormalizedHeight(grid);
            float[] patch = TerrainFields.GetNoise(grid, PatchField, p.PatchSize, 3);
            float[] baseAlbedo = grid.GetField(BaseAlbedoField);
            float[] albedo = grid.GetField("albedo");

            for (int i = 0; i < grid.CellCount; i++)
            {
                float t = Mathf.Pow(Mathf.Clamp01(hNorm[i]), Mathf.Max(p.HeightCurve, 0.01f));
                float a = Mathf.Lerp(p.LowlandAlbedo, p.HighlandAlbedo, t) + p.TerrainVariation * (2f * patch[i] - 1f);
                baseAlbedo[i] = albedo[i] = Mathf.Clamp(a, p.MinAlbedo, maxAlbedo);
            }
        }

        public void Tick(WorldGrid g, int tickNumber)
        {
            EnvParams e = model.Env;
            PlantTraits tr = model.Traits;

            if (!g.HasField(BaseAlbedoField)) Initialize(g, p, e.AMax);

            float[] baseAlbedo = g.GetField(BaseAlbedoField);
            float[] patch = TerrainFields.GetNoise(g, PatchField, p.PatchSize, 3);
            float[] B = g.GetField("biomass");
            float[] W = g.GetField("water");
            float[] ice = g.GetField("ice");
            float[] A = g.GetField("albedo");

            float plantGain = e.Ka * (tr.Pigmentation - e.PRef);
            float iceFull = Mathf.Max(p.IceFull, 1e-3f);

            for (int i = 0; i < g.CellCount; i++)
            {
                float cover = tr.GroundCover(B[i]);
                float wet = p.MaxWaterCover * TerrainFields.Ramp(W[i], p.WetFrom, p.WetFull);
                float snow = Mathf.Clamp01(ice[i] / (iceFull * (0.6f + 0.8f * patch[i]))) * (1f - p.CanopyHidesSnow * cover);

                float a = Mathf.Lerp(baseAlbedo[i], p.WaterAlbedo, wet) + plantGain * cover;
                A[i] = Mathf.Clamp(Mathf.Lerp(a, p.IceAlbedo, snow), p.MinAlbedo, e.AMax);
            }
        }
    }
}
