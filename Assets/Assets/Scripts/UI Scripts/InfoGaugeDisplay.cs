using UnityEngine;
using UnityEngine.UI;
using WorldSim;

// Drives an InfoGauge ring from the planet stats or the TileInspector region.
public class InfoGaugeDisplay : MonoBehaviour
{
    public enum ValueSource { PlanetStats, InspectedRegion }
    public enum GaugeType { HighIsGood, LowIsGood, OptimalRange }
    public enum GrowthRange { None, Temperature, Water }
    public enum StatType { Coverage, MeanTemp, MeanSuitability, MeanWater, MeanCo2, Occupied }

    [Header("Source")]
    [SerializeField] ValueSource source = ValueSource.PlanetStats;
    [Tooltip("Used when Source is PlanetStats.")]
    [SerializeField] StatType stat = StatType.MeanWater;
    [Tooltip("Grid field averaged when Source is InspectedRegion.")]
    [SerializeField] string regionField = "water";
    [SerializeField] TileInspector tileInspector;

    [Header("Gauge")]
    [SerializeField] ImgsFillDynamic gaugeFill;
    [SerializeField] float minValue = 0f;  // empty gauge
    [SerializeField] float maxValue = 1f;  // full gauge
    [Tooltip("1 = about one second, 2 = about half a second.")]
    [SerializeField] float fillSpeed = 2f;

    [Header("Colors")]
    [Tooltip("Which side of the set points is green.")]
    [SerializeField] GaugeType gaugeType = GaugeType.HighIsGood;
    [SerializeField] Color lowExtremeColor = new Color(0.99f, 0.26f, 0.26f);
    [SerializeField] Color warningColor = new Color(1f, 0.96f, 0f);
    [SerializeField] Color optimalColor = new Color(0f, 1f, 0.09f);
    [SerializeField] Color highExtremeColor = new Color(0.99f, 0.26f, 0.26f);

    [Header("Set Points (raw values)")]
    [Tooltip("Copies the set points and min/max from the plant growth settings. None = use the values below.")]
    [SerializeField] GrowthRange growthRange = GrowthRange.None;
    [Tooltip("Low extreme color at or below this. Not used by LowIsGood.")]
    [SerializeField] float lowExtreme = 0.2f;
    [Tooltip("Bottom of the green range. Not used by LowIsGood.")]
    [SerializeField] float optimalLow = 0.4f;
    [Tooltip("Top of the green range. Not used by HighIsGood.")]
    [SerializeField] float optimalHigh = 0.6f;
    [Tooltip("High extreme color at or above this. Not used by HighIsGood.")]
    [SerializeField] float highExtreme = 0.8f;

    [Header("Center Icon")]
    [Tooltip("Image inside the ring. Hidden between the green range and the extremes, or when there is no value.")]
    [SerializeField] Image centerIcon;
    [SerializeField] Sprite optimalIcon;
    [Tooltip("Shown at or past an extreme set point that the gauge type uses.")]
    [SerializeField] Sprite warningIcon;

    WorldBootstrap bootstrap;
    bool hadValue;
    float shownValue = float.NaN;

    void Awake() => bootstrap = FindFirstObjectByType<WorldBootstrap>();

    void LateUpdate()
    {
        ApplyGrowthRange();

        bool hasValue = TryGetValue(out float value);
        if (hasValue == hadValue && value == shownValue) return; // nothing changed

        hadValue = hasValue;
        shownValue = value;

        UpdateCenterIcon(hasValue, value);

        if (gaugeFill == null) return;

        float fill = hasValue ? Mathf.InverseLerp(minValue, maxValue, value) : 0f;
        gaugeFill.SetValue(fill, false, fillSpeed);

        Color color = ColorFor(value);
        foreach (Image image in gaugeFill.ImgFacterTarget)
            image.color = color;
    }

    bool TryGetValue(out float value)
    {
        if (source == ValueSource.InspectedRegion)
        {
            value = 0f;
            return tileInspector != null && tileInspector.TryGetRegionAverage(regionField, out value);
        }

        PlantModel model = bootstrap != null ? bootstrap.Model : null;
        value = model != null ? Read(model.Stats) : 0f;
        return model != null;
    }

    float Read(PlantStats s) => stat switch
    {
        StatType.Coverage        => s.Coverage,
        StatType.MeanTemp        => s.MeanTemp,
        StatType.MeanSuitability => s.MeanSuitability,
        StatType.MeanWater       => s.MeanWater,
        StatType.MeanCo2         => s.MeanCo2,
        _                        => s.Occupied,
    };

    // Follows the growth curve so edits to the plant settings show up here too.
    void ApplyGrowthRange()
    {
        PlantModel model = bootstrap != null ? bootstrap.Model : null;
        if (growthRange == GrowthRange.None || model == null) return;

        FactorCurve curve = growthRange == GrowthRange.Temperature
            ? model.Growth.TemperatureFactor
            : model.Growth.WaterFactor;

        gaugeType = GaugeType.OptimalRange;
        lowExtreme = curve.Lo;
        optimalLow = curve.OptLo;
        optimalHigh = curve.OptHi;
        highExtreme = curve.Hi;
        minValue = curve.Lo;  // empty at the lower limit
        maxValue = curve.Hi;  // full at the upper limit
    }

    bool IsTooLow(float value) => gaugeType != GaugeType.LowIsGood && value < optimalLow;
    bool IsTooHigh(float value) => gaugeType != GaugeType.HighIsGood && value > optimalHigh;
    bool IsAtLowExtreme(float value) => gaugeType != GaugeType.LowIsGood && value <= lowExtreme;
    bool IsAtHighExtreme(float value) => gaugeType != GaugeType.HighIsGood && value >= highExtreme;

    Color ColorFor(float value)
    {
        if (IsTooLow(value))
            return BlendToOptimal(lowExtremeColor, Mathf.InverseLerp(lowExtreme, optimalLow, value));

        if (IsTooHigh(value))
            return BlendToOptimal(highExtremeColor, Mathf.InverseLerp(highExtreme, optimalHigh, value));

        return optimalColor;
    }

    void UpdateCenterIcon(bool hasValue, float value)
    {
        if (centerIcon == null) return;

        Sprite icon = null; // between the green range and an extreme
        if (IsAtLowExtreme(value) || IsAtHighExtreme(value))
            icon = warningIcon;
        else if (!IsTooLow(value) && !IsTooHigh(value))
            icon = optimalIcon;

        centerIcon.sprite = icon;
        centerIcon.enabled = hasValue && icon != null;
    }

    // t: 0 = extreme color, 1 = optimal color, fading through the warning color.
    Color BlendToOptimal(Color extremeColor, float t)
    {
        return t < 0.5f
            ? Color.Lerp(extremeColor, warningColor, t * 2f)
            : Color.Lerp(warningColor, optimalColor, (t - 0.5f) * 2f);
    }
}
