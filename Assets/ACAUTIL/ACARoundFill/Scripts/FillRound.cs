using UnityEngine;
using UnityEngine.UI;

public class FillRound : MonoBehaviour
{
    public Image ImgFill, ImgStartDot, ImgEndDot;
    [Tooltip("Optional. Dark ring showing the full arc. Follows Start Angle and the fill cap.")]
    public Image ImgTrack;
    [Tooltip("Where the fill starts, in degrees clockwise from the top. 216 centers an 80% fill's gap at the bottom.")]
    public float StartAngle = 0f;

    float radius;

    void Awake()
    {
        radius = ImgStartDot.transform.localPosition.magnitude;

        AlignToStartAngle(ImgFill);
        if (ImgTrack != null) AlignToStartAngle(ImgTrack);
    }

    // Shows the track as long as a full gauge.
    public void SetTrackLength(float maxFill)
    {
        if (ImgTrack != null) ImgTrack.fillAmount = maxFill;
    }

    // Turns a radial ring so its top fill origin sits at the start angle.
    void AlignToStartAngle(Image ring)
    {
        ring.type = Image.Type.Filled;
        ring.fillMethod = Image.FillMethod.Radial360;
        ring.fillOrigin = (int)Image.Origin360.Top;
        ring.fillClockwise = true;
        ring.transform.localRotation = Quaternion.Euler(0f, 0f, -StartAngle);
    }

    public void SetFill(float _amount)
    {
        ImgFill.fillAmount = _amount;
        PlaceDot(ImgStartDot, StartAngle);
        PlaceDot(ImgEndDot, StartAngle + _amount * 360f);
    }

    // Puts a dot on the ring at an angle measured clockwise from the top.
    void PlaceDot(Image dot, float angle)
    {
        float radians = angle * Mathf.Deg2Rad;
        dot.transform.localPosition = new Vector3(Mathf.Sin(radians) * radius, Mathf.Cos(radians) * radius, 0f);
        dot.transform.localRotation = Quaternion.Euler(0f, 0f, -angle);
    }
}
