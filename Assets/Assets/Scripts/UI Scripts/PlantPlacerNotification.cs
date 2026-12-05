using TMPro;
using UnityEngine;

namespace WorldSim
{
    // Short on-screen message from PlantPlacer, hidden again after a few seconds.
    public class PlantPlacerNotification : MonoBehaviour
    {
        [SerializeField] GameObject panel;
        [SerializeField] TMP_Text messageText;
        [SerializeField, Min(0.5f)] float showSeconds = 3f;

        float hideTime;

        void Awake() => panel.SetActive(false);

        void Update()
        {
            if (panel.activeSelf && Time.unscaledTime > hideTime)
                panel.SetActive(false);
        }

        public void Show(string message)
        {
            messageText.text = message;
            hideTime = Time.unscaledTime + showSeconds;
            panel.SetActive(true);
        }
    }
}
