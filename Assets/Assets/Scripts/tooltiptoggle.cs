using UnityEngine;

public class TooltipToggleButton : MonoBehaviour
{
    public void Toggle() => TooltipSystem.ToggleTooltips();
    public void Set(bool on) => TooltipSystem.SetTooltipsEnabled(on);
}