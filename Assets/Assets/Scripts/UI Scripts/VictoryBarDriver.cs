using UnityEngine;
using UnityEngine.UI;
using TMPro;
using WorldSim;

// Full at the victory coverage goal. Color follows mean temperature.
public class VictoryBarDriver : MonoBehaviour
{
    [SerializeField] TMP_Text textBox;
    [SerializeField] Image fillImage;
    [SerializeField] Color redColor = new Color(0.85f, 0.2f, 0.2f);
    [SerializeField] Color yellowColor = new Color(0.95f, 0.8f, 0.2f);
    [SerializeField] Color greenColor = new Color(0.25f, 0.8f, 0.3f);

    WorldBootstrap bootstrap;
    float shownCoverage = -1f;

    void Awake()
    {
        bootstrap = FindFirstObjectByType<WorldBootstrap>();
        fillImage.type = Image.Type.Filled;
    }

    void LateUpdate()
    {
        if (bootstrap == null || bootstrap.EndGame == null) return;

        EndGameSystem endGame = bootstrap.EndGame;
        PlantStats stats = bootstrap.Model.Stats;
        FactorCurve tempCurve = bootstrap.Model.Growth.TemperatureFactor;

        if (stats.Coverage != shownCoverage)
        {
            shownCoverage = stats.Coverage;
            textBox.text = "Coverage: " + (shownCoverage * 100f).ToString("F1") + "%";
            fillImage.fillAmount = shownCoverage / endGame.VictoryCoverage;
        }

        // Green inside the victory range, red at the plant survival limits
        float temp = stats.MeanTemp;
        float t = temp < endGame.VictoryMinTemperature
            ? Mathf.InverseLerp(tempCurve.Lo, endGame.VictoryMinTemperature, temp)
            : Mathf.InverseLerp(tempCurve.Hi, endGame.VictoryMaxTemperature, temp);

        fillImage.color = t < 0.5f
            ? Color.Lerp(redColor, yellowColor, t * 2f)
            : Color.Lerp(yellowColor, greenColor, t * 2f - 1f);
    }
}
