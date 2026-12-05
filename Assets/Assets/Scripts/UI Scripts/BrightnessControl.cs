using UnityEngine;
using UnityEngine.UI;

public class BrightnessController : MonoBehaviour
{
    public Image panel;
    public Scrollbar scrollbar;

    void Start()
    {
        //Load brightness
        scrollbar.value = 1f;
        SetBrightness(1f);
        scrollbar.onValueChanged.AddListener(SetBrightness);
    }

    public void SetBrightness(float value)
    {
        //Save preference
        float clampedValue = Mathf.Clamp(value, 0.1f, 1f);
        Color panelColor = panel.color;
        panelColor.a = 1f - clampedValue;
        panel.color = panelColor;
    }
}
