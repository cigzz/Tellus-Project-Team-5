using UnityEngine;
using UnityEngine.UI;

public class BrightnessController : MonoBehaviour
{
    public Image panel;
    public Scrollbar scrollbar;

    void Start()
    {
        //Load brightness
        float savedBrightness = PlayerPrefs.GetFloat("Brightness", 1f);
        scrollbar.value = savedBrightness;
        SetBrightness(savedBrightness);
        scrollbar.onValueChanged.AddListener(SetBrightness);
    }

    public void SetBrightness(float value)
    {
        //Save preference
        PlayerPrefs.SetFloat("Brightness", value);
        float clampedValue = Mathf.Clamp(value, 0.1f, 1f);
        Color panelColor = panel.color;
        panelColor.a = 1f - clampedValue;
        panel.color = panelColor;
    }
}
