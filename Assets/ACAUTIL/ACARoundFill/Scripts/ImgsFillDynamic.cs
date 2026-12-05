using UnityEngine;
using UnityEngine.UI;

public class ImgsFillDynamic : MonoBehaviour
{
    public Image[] ImgFacterTarget;
    public FillRound FillRound;
    [Tooltip("Share of the circle a full gauge covers. 0.8 leaves a gap at the bottom.")]
    [Range(0.1f, 1f)] public float MaxFill = 1f;

    float beforeValue = 0f;
    float targetValue = 0f;
    float speed = 1f;
    float nowTime = -1f; // below 0 means not animating

    void Awake()
    {
        if (FillRound != null) FillRound.SetTrackLength(MaxFill);
    }

    public void SetValue(float _value, bool _isDirectly = false, float _duringSpeed = 1F)
    {
        targetValue = Mathf.Clamp01(_value);

        if (_isDirectly)
        {
            nowTime = -1f;
            beforeValue = targetValue;
            ApplyFill(targetValue);
            return;
        }

        nowTime = 0f;
        speed = _duringSpeed;
    }

    void Update()
    {
        if (nowTime < 0f) return;

        nowTime += Time.deltaTime * speed;
        beforeValue = Mathf.Lerp(beforeValue, targetValue, nowTime);
        ApplyFill(beforeValue);

        if (nowTime >= 1f) nowTime = -1f; // animation finished, stop updating
    }

    void ApplyFill(float value)
    {
        float fillAmount = value * MaxFill;

        foreach (Image image in ImgFacterTarget)
            image.fillAmount = fillAmount;

        if (FillRound != null) FillRound.SetFill(fillAmount);
    }
}
